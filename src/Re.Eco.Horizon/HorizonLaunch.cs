using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Horizon;

/// <summary>Starts Horizon's game binary directly under the platform's process boundary. A selected
/// Microsoft account in <c>rl</c> supplies a read-once session itself; otherwise Horizon's launcher
/// is asked only for the session handoff it owns. Neither path starts an inner
/// <c>horizon-launcher play</c>.</summary>
internal sealed class HorizonLaunch(
    IHorizonLauncher launcher,
    IHorizonGames? games = null,
    IHorizonSessionSource? sessions = null) : ILaunchable
{
    private readonly IHorizonGames _games = games ?? new HorizonGameLocator();

    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        var resolved = await ResolveAsync(subject, ct).ConfigureAwait(false);
        return new LaunchDescription(
            Executable: resolved.Game.Executable,
            Arguments: ["--resources", resolved.Game.ResourcesDirectory],
            WorkingArea: resolved.Game.Home,
            Areas: new Dictionary<string, string>(StringComparer.Ordinal),
            Secrets: new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            Ownership: ProcessOwnership.Platform,
            Caveat: HorizonPlugin.LaunchCaveat);
    }

    public async Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(starter);

        // The approved description is the exact process a person consented to. Re-resolve only to
        // prove the subject and its installed files still exist; never rebuild the executable.
        var resolved = await ResolveAsync(subject, ct).ConfigureAwait(false);
        var expected = new[] { "--resources", resolved.Game.ResourcesDirectory };
        if (!string.Equals(approved.Executable, resolved.Game.Executable, StringComparison.Ordinal)
            || !approved.Arguments.SequenceEqual(expected, StringComparer.Ordinal))
        {
            throw new HorizonLauncherException(
                "Horizon's installed game changed after the preview. Run the Play again so the "
                + "new process is described and approved.");
        }

        if (!Directory.Exists(resolved.Game.Home))
        {
            throw new HorizonGameException(
                $"Horizon instance '{resolved.Instance.Id}' has no game folder at "
                + $"'{resolved.Game.Home}'. Start it once in Horizon's launcher to create it.");
        }

        var platformSession = sessions is null
            ? null
            : await sessions.GetAsync(ct).ConfigureAwait(false);
        var session = platformSession is not null
            ? WriteSession(platformSession)
            : resolved.HorizonAccountUuid is { } accountUuid
                ? await launcher.SessionFileAsync(accountUuid, ct).ConfigureAwait(false)
                : throw new HorizonLauncherException(
                    "No Microsoft session is available for this Horizon Play. Sign in with a "
                    + "Microsoft account that owns Minecraft: Java Edition in rl, or with "
                    + "horizon-launcher account sign-in.");
        try
        {
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["HORIZON_HOME"] = resolved.Game.Home,
                ["HORIZON_SESSION_FILE"] = session,
            };
            // A platform-minted session does not depend on the launcher for renewal. A launcher-
            // minted one does, so the game may ask the same launcher to renew it while it runs.
            if (platformSession is null)
                environment["HORIZON_LAUNCHER_EXE"] = launcher.Executable;
            if (Environment.GetEnvironmentVariable("PIPEWIRE_PROPS") is null)
            {
                environment["PIPEWIRE_PROPS"] =
                    "{ application.name = \"Horizon\" media.role = \"Game\" }";
            }

            var spec = new ProcessSpec(
                approved.Executable,
                approved.Arguments,
                approved.WorkingArea,
                approved.Areas,
                environment,
                approved.Secrets,
                WaitForExit: true,
                new Dictionary<string, string>(StringComparer.Ordinal),
                ProcessOwnership.Platform);

            return await starter.StartAsync(spec, ct).ConfigureAwait(false);
        }
        finally
        {
            // A session file is read-once. Whether the game consumed it or never started, it must
            // not outlive this launch.
            TryDelete(session);
        }
    }

    private async Task<ResolvedHorizon> ResolveAsync(EntityRef subject, CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HorizonPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Horizon instance.", nameof(subject));

        var instance = await HorizonLauncherClient.ResolveAsync(launcher, subject.Id, ct)
            .ConfigureAwait(false);
        if (instance.Java is not null)
        {
            throw new HorizonGameException(
                $"'{instance.Name}' is a Minecraft: Java Edition instance, not a Horizon build. "
                + "Launch it with --kind eco:minecraft/instance.");
        }
        if (instance.Kind is "port" or "pack")
        {
            throw new HorizonGameException(
                $"'{instance.Name}' is a ported modpack ({instance.Kind}); its mod projection is "
                + "owned by Horizon's launcher and direct Play currently supports 'default' and "
                + "'own' Horizon instances.");
        }
        if (string.IsNullOrWhiteSpace(instance.Home))
        {
            throw new HorizonLauncherException(
                $"Horizon instance '{instance.Id}' has no game folder in the launcher's answer.");
        }

        var tag = instance.Version?.Trim();
        if (string.IsNullOrEmpty(tag))
        {
            var versions = await launcher.VersionsAsync(includeAvailable: false, ct)
                .ConfigureAwait(false);
            tag = versions.Selected?.Trim();
        }
        if (string.IsNullOrEmpty(tag))
        {
            throw new HorizonGameException(
                "No Horizon version is selected. Install one with: horizon-launcher install latest");
        }

        var platformSession = sessions is not null
            && await sessions.CanProvideAsync(ct).ConfigureAwait(false);
        string? horizonAccount = null;
        if (!platformSession)
        {
            var accounts = await launcher.AccountsAsync(ct).ConfigureAwait(false);
            if (!accounts.Owner)
            {
                throw new HorizonLauncherException(
                    "Horizon needs a Microsoft account that owns Minecraft: Java Edition. Sign in "
                    + "with rl (`rl account add microsoft`) or Horizon (`horizon-launcher account "
                    + "sign-in`).");
            }
            horizonAccount = (accounts.Accounts.FirstOrDefault(item => item.Selected)
                ?? throw new HorizonLauncherException(
                    "Horizon has no selected Microsoft account. Choose one: horizon-launcher "
                    + "account select <name>")).Uuid;
        }

        return new ResolvedHorizon(
            instance,
            _games.Locate(instance, tag),
            horizonAccount);
    }

    private static string WriteSession(HorizonSession session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Uuid);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.AccessToken);

        var directory = Path.Combine(Path.GetTempPath(), "rl-horizon-sessions");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{Guid.NewGuid():n}.json");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["name"] = session.Name,
            ["uuid"] = session.Uuid,
            ["access_token"] = session.AccessToken,
            ["user_type"] = "msa",
        };
        if (!string.IsNullOrWhiteSpace(session.Xuid))
            fields["xuid"] = session.Xuid;

        using (var stream = new FileStream(path, options))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(JsonSerializer.Serialize(fields));
        }
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The game consumed it; a read-once file that is already gone is the successful case.
        }
        catch (UnauthorizedAccessException)
        {
            // Cleanup must never turn into a second failure after the game has already started.
        }
    }

    private sealed record ResolvedHorizon(
        HorizonInstance Instance,
        HorizonGameInstallation Game,
        string? HorizonAccountUuid);
}
