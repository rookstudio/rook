using System.Diagnostics;
using System.Text.Json;

namespace Re.Eco.Horizon;

/// <summary>The launcher side of Horizon: instances, releases, accounts, installed mods and the
/// read-once session handoff a direct Play needs. Installation, preparation, sign-in and content
/// changes stay with Horizon's own launcher.</summary>
public interface IHorizonLauncher
{
    /// <summary>The launcher executable this adapter uses.</summary>
    string Executable { get; }

    /// <summary>Reads the complete status a person needs before starting Horizon.</summary>
    Task<HorizonStatus> StatusAsync(CancellationToken ct);

    /// <summary>Reads every instance the launcher knows about.</summary>
    Task<IReadOnlyList<HorizonInstance>> InstancesAsync(CancellationToken ct);

    /// <summary>Reads installed releases, or every published release when asked.</summary>
    Task<HorizonVersions> VersionsAsync(bool includeAvailable, CancellationToken ct);

    /// <summary>Reads the signed-in accounts without obtaining any token.</summary>
    Task<HorizonAccounts> AccountsAsync(CancellationToken ct);

    /// <summary>Reads the browser-installed content of one instance.</summary>
    Task<IReadOnlyList<HorizonMod>> ModsAsync(string instanceId, CancellationToken ct);

    /// <summary>Renews one signed-in account for a game launch and returns the read-once session
    /// file Horizon writes for it. No token crosses this boundary.</summary>
    Task<string> SessionFileAsync(string accountUuid, CancellationToken ct);
}

/// <summary>A launcher invocation could not be found or did not answer as its JSON contract says.</summary>
public class HorizonLauncherException : InvalidOperationException
{
    /// <summary>Creates a launcher failure with one actionable message.</summary>
    public HorizonLauncherException(string message) : base(message)
    {
    }

    /// <summary>Creates a launcher failure with an inner cause.</summary>
    public HorizonLauncherException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>No <c>horizon-launcher</c> executable was found.</summary>
public sealed class HorizonLauncherNotFoundException : HorizonLauncherException
{
    /// <summary>Creates the not-found failure with the paths that were searched.</summary>
    public HorizonLauncherNotFoundException(string message) : base(message)
    {
    }
}

/// <summary>No Horizon instance has the requested id or name.</summary>
public sealed class HorizonInstanceNotFoundException : InvalidOperationException
{
    /// <summary>Creates the missing-instance failure.</summary>
    public HorizonInstanceNotFoundException(string idOrName)
        : base($"No Horizon instance '{idOrName}'. Run: rl horizon instances")
    {
    }
}

/// <summary>Several Horizon instances share the requested display name.</summary>
public sealed class HorizonInstanceAmbiguousException : InvalidOperationException
{
    /// <summary>Creates the ambiguity failure, naming every candidate id so the caller can choose.</summary>
    public HorizonInstanceAmbiguousException(string name, IReadOnlyList<string> ids)
        : base($"Horizon instance name '{name}' is ambiguous; use one of: {string.Join(", ", ids)}")
    {
    }
}

/// <summary>Reads Horizon's own CLI, whose JSON shapes are the launcher's public terminal
/// contract. The only non-read invocation is the account session handoff used by direct Play;
/// installation, preparation, sign-in and content commands are never exposed here.</summary>
public sealed class HorizonLauncherClient : IHorizonLauncher
{
    private const int MaxOutputBytes = 8 * 1024 * 1024;
    private readonly IHorizonCommandRunner _runner;
    private readonly TimeSpan _timeout;
    private string? _executable;

    /// <summary>Creates a reader over the launcher found on PATH or named by
    /// <c>HORIZON_LAUNCHER_BIN</c>.</summary>
    public HorizonLauncherClient() : this(null, null, new ProcessHorizonCommandRunner())
    {
    }

    /// <summary>Creates a reader over one explicit launcher executable; null discovers it.</summary>
    public HorizonLauncherClient(string? executable, TimeSpan? timeout = null)
        : this(executable, timeout, new ProcessHorizonCommandRunner())
    {
    }

    internal HorizonLauncherClient(
        string? executable,
        TimeSpan? timeout,
        IHorizonCommandRunner runner)
    {
        _executable = string.IsNullOrWhiteSpace(executable) ? null : executable.Trim();
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        _runner = runner;
    }

    /// <inheritdoc />
    public string Executable => _executable ??= Locate()
        ?? throw new HorizonLauncherNotFoundException(
            "Horizon's launcher was not found. Install it from https://playhorizon.dev/ and put "
            + "`horizon-launcher` on PATH, or set HORIZON_LAUNCHER_BIN to its executable.");

    /// <inheritdoc />
    public async Task<HorizonStatus> StatusAsync(CancellationToken ct)
    {
        var path = Executable;
        var version = await VersionAsync(ct).ConfigureAwait(false);
        var instances = await InstancesAsync(ct).ConfigureAwait(false);
        var versions = await VersionsAsync(includeAvailable: false, ct).ConfigureAwait(false);
        var accounts = await AccountsAsync(ct).ConfigureAwait(false);
        return new HorizonStatus(path, version, instances, versions, accounts);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HorizonInstance>> InstancesAsync(CancellationToken ct)
    {
        var root = await JsonAsync(["instance", "list"], ct).ConfigureAwait(false);
        if (root.ValueKind != JsonValueKind.Array)
            throw Broken("instance list", "an array");

        return root.EnumerateArray().Select(ParseInstance).ToArray();
    }

    /// <inheritdoc />
    public async Task<HorizonVersions> VersionsAsync(
        bool includeAvailable,
        CancellationToken ct)
    {
        var root = await JsonAsync(
            includeAvailable ? ["versions"] : ["versions", "--installed"], ct).ConfigureAwait(false);

        if (includeAvailable)
        {
            if (root.ValueKind != JsonValueKind.Array)
                throw Broken("versions", "an array");
            var entries = root.EnumerateArray().Select(ParseRelease).ToArray();
            return new HorizonVersions(entries, Selected: null);
        }

        if (root.ValueKind != JsonValueKind.Object)
            throw Broken("versions --installed", "an object");

        var installed = root.TryGetProperty("installed", out var list)
            && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
                .Select(item => item.GetString())
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => new HorizonVersion(tag!, null, null, true, true, false))
                .ToArray()
            : [];
        var selected = OptionalString(root, "selected");
        return new HorizonVersions(installed, selected);
    }

    /// <inheritdoc />
    public async Task<HorizonAccounts> AccountsAsync(CancellationToken ct)
    {
        var root = await JsonAsync(["account", "list"], ct).ConfigureAwait(false);
        if (root.ValueKind != JsonValueKind.Object)
            throw Broken("account list", "an object");

        var accounts = root.TryGetProperty("accounts", out var list)
            && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(ParseAccount).ToArray()
            : [];
        return new HorizonAccounts(
            accounts,
            OptionalBool(root, "sign_in_configured") ?? false,
            OptionalBool(root, "owner") ?? false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HorizonMod>> ModsAsync(
        string instanceId,
        CancellationToken ct)
    {
        var root = await JsonAsync(
            ["mods", "list", "--instance", instanceId], ct).ConfigureAwait(false);
        if (root.ValueKind != JsonValueKind.Array)
            throw Broken("mods list", "an array");

        return root.EnumerateArray().Select(ParseMod).ToArray();
    }

    /// <inheritdoc />
    public async Task<string> SessionFileAsync(string accountUuid, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accountUuid))
            throw new ArgumentException("A Horizon account UUID is required.", nameof(accountUuid));

        // Renewal can wait on Microsoft's service and the keyring; keep it longer than a read.
        var result = await _runner.RunAsync(
            Executable,
            ["account", "session", accountUuid.Trim(), "--json"],
            TimeSpan.FromSeconds(90),
            ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw Failure($"account session {accountUuid}", result);
        if (result.StandardOutput.Length > MaxOutputBytes)
            throw new HorizonLauncherException(
                "Horizon's `account session` answer was unbounded; refusing to parse it.");

        try
        {
            using var document = JsonDocument.Parse(result.StandardOutput);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("session_file", out var file)
                && file.GetString() is { Length: > 0 } path)
            {
                var full = Path.GetFullPath(path);
                if (!File.Exists(full))
                {
                    throw new HorizonLauncherException(
                        "Horizon prepared a session file but it is not readable at the path it "
                        + "reported. Sign in again: horizon-launcher account sign-in");
                }
                return full;
            }

            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("authentication", out var authentication))
            {
                var detail = authentication.ValueKind == JsonValueKind.Object
                    && authentication.TryGetProperty("message", out var message)
                    && message.GetString() is { Length: > 0 } said
                        ? said
                        : "the launcher could not renew this account";
                throw new HorizonLauncherException(
                    $"Horizon could not prepare the launch session: {detail}. "
                    + "Sign in again: horizon-launcher account sign-in");
            }
        }
        catch (JsonException exception)
        {
            throw new HorizonLauncherException(
                "Horizon's `account session` did not return the JSON this adapter expects: "
                + exception.Message,
                exception);
        }

        throw new HorizonLauncherException(
            "Horizon's `account session` returned neither a session file nor an authentication "
            + "refusal; the launcher contract changed and this adapter must be updated.");
    }

    private async Task<string> VersionAsync(CancellationToken ct)
    {
        var result = await _runner.RunAsync(Executable, ["--version"], _timeout, ct)
            .ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw Failure("--version", result);
        var text = result.StandardOutput.Trim();
        return string.IsNullOrWhiteSpace(text) ? "unknown" : text;
    }

    private async Task<JsonElement> JsonAsync(
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        var command = string.Join(' ', arguments);
        var result = await _runner.RunAsync(
            Executable, [.. arguments, "--json"], _timeout, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw Failure(command, result);
        if (result.StandardOutput.Length > MaxOutputBytes)
            throw new HorizonLauncherException(
                $"Horizon's `{command}` produced more than {MaxOutputBytes} bytes of JSON; refusing "
                + "to parse an unbounded answer.");

        try
        {
            using var document = JsonDocument.Parse(result.StandardOutput);
            return document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new HorizonLauncherException(
                $"Horizon's `{command}` did not return the JSON this adapter expects: "
                + exception.Message,
                exception);
        }
    }

    private static HorizonLauncherException Failure(
        string command,
        HorizonCommandResult result)
    {
        var detail = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput
            : result.StandardError;
        detail = detail.Trim();
        if (detail.Length > 2000)
            detail = detail[..2000] + "…";
        return new HorizonLauncherException(
            $"Horizon's `{command}` failed with exit {result.ExitCode}"
            + (detail.Length == 0 ? "." : $": {detail}"));
    }

    private static HorizonLauncherException Broken(string command, string expected) =>
        new($"Horizon's `{command}` returned a shape other than {expected}; the launcher contract "
            + "changed and this adapter must be updated.");

    private static HorizonInstance ParseInstance(JsonElement item)
    {
        var id = RequiredString(item, "id", "instance");
        var name = OptionalString(item, "name") ?? id;
        var kind = OptionalString(item, "kind") ?? "unknown";
        var home = OptionalString(item, "home") ?? string.Empty;
        var version = OptionalString(item, "version");
        var label = OptionalString(item, "version_label");
        var java = item.TryGetProperty("java", out var value)
            && value.ValueKind == JsonValueKind.Object
            ? ParseJava(value)
            : null;
        return new HorizonInstance(
            id,
            name,
            kind,
            home,
            ParseIcon(item),
            OptionalString(item, "group"),
            OptionalBool(item, "selected") ?? false,
            version,
            label,
            java,
            OptionalLong(item, "played_secs") ?? 0,
            OptionalLong(item, "last_played_ms"));
    }

    private static HorizonJava? ParseJava(JsonElement value)
    {
        var minecraft = OptionalString(value, "minecraft");
        if (string.IsNullOrWhiteSpace(minecraft))
            return null;

        string? loaderKind = null;
        string? loaderVersion = null;
        if (value.TryGetProperty("loader", out var loader)
            && loader.ValueKind == JsonValueKind.Object)
        {
            loaderKind = OptionalString(loader, "kind");
            loaderVersion = OptionalString(loader, "version");
        }

        return new HorizonJava(
            minecraft,
            OptionalString(value, "home"),
            OptionalUInt(value, "memory_mb"),
            OptionalString(value, "jvm_args") ?? string.Empty,
            Window(value),
            loaderKind,
            loaderVersion);
    }

    private static string? Window(JsonElement value)
    {
        if (!value.TryGetProperty("window", out var window))
            return null;
        if (window.ValueKind == JsonValueKind.String)
            return window.GetString();
        if (window.ValueKind == JsonValueKind.Array)
        {
            var sides = window.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Number)
                .Select(item => item.GetUInt32())
                .ToArray();
            return sides.Length == 2 ? $"{sides[0]}x{sides[1]}" : null;
        }
        return null;
    }

    private static HorizonVersion ParseRelease(JsonElement item) => new(
        RequiredString(item, "tag", "release"),
        OptionalString(item, "name"),
        OptionalString(item, "date"),
        OptionalBool(item, "installed") ?? false,
        OptionalBool(item, "available_here") ?? false,
        OptionalBool(item, "prerelease") ?? false);

    private static HorizonAccount ParseAccount(JsonElement item)
    {
        string state = "unknown";
        string? message = null;
        if (item.TryGetProperty("authentication", out var auth)
            && auth.ValueKind == JsonValueKind.Object)
        {
            state = OptionalString(auth, "state")
                ?? OptionalString(auth, "label")
                ?? state;
            message = OptionalString(auth, "message");
        }

        return new HorizonAccount(
            OptionalString(item, "name") ?? "unknown",
            OptionalString(item, "uuid") ?? string.Empty,
            OptionalBool(item, "selected") ?? false,
            state,
            message);
    }

    private static HorizonMod ParseMod(JsonElement item)
    {
        var title = OptionalString(item, "title")
            ?? OptionalString(item, "name")
            ?? OptionalString(item, "slug")
            ?? "unknown";
        var slug = OptionalString(item, "slug")
            ?? OptionalString(item, "project")
            ?? title;
        return new HorizonMod(
            title,
            OptionalString(item, "number")
                ?? OptionalString(item, "version")
                ?? "unknown",
            Text(item, "source") ?? "unknown",
            slug,
            OptionalString(item, "file") ?? string.Empty,
            OptionalString(item, "checksum"),
            Text(item, "kind"));
    }

    private static string? ParseIcon(JsonElement item)
    {
        if (!item.TryGetProperty("icon", out var icon))
            return null;
        if (icon.ValueKind == JsonValueKind.String)
            return icon.GetString();
        if (icon.ValueKind == JsonValueKind.Object)
        {
            return icon.EnumerateObject()
                .Select(property => property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()
                    : property.Value.ToString())
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        }
        return null;
    }

    private static string RequiredString(JsonElement item, string name, string subject)
    {
        var value = OptionalString(item, name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new HorizonLauncherException(
                $"Horizon's {subject} JSON has no '{name}'; the launcher contract changed and this "
                + "adapter must be updated.")
            : value;
    }

    private static string? OptionalString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? Text(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static bool? OptionalBool(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static long? OptionalLong(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), out var number) => number,
            _ => null,
        };
    }

    private static uint? OptionalUInt(JsonElement item, string name)
    {
        var value = OptionalLong(item, name);
        return value is >= 0 and <= uint.MaxValue ? (uint)value.Value : null;
    }

    private static string? Locate()
    {
        var explicitPath = Environment.GetEnvironmentVariable("HORIZON_LAUNCHER_BIN");
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath.Trim();

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var names = OperatingSystem.IsWindows()
            ? new[] { "horizon-launcher.exe", "horizon-launcher.cmd" }
            : new[] { "horizon-launcher" };
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        foreach (var name in names)
        {
            var candidate = Path.Combine(directory.Trim(), name);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    /// <summary>Resolves an id, a unique display name, or the selected instance when no name is
    /// supplied. An ambiguous display name is refused rather than resolved by list order.</summary>
    public static async Task<HorizonInstance> ResolveAsync(
        IHorizonLauncher launcher,
        string? idOrName,
        CancellationToken ct)
    {
        var instances = await launcher.InstancesAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return instances.FirstOrDefault(instance => instance.Selected)
                ?? throw new HorizonLauncherException(
                    "Horizon reports no selected instance; pass an instance id or name.");
        }

        var byId = instances.FirstOrDefault(instance => string.Equals(
            instance.Id, idOrName, StringComparison.OrdinalIgnoreCase));
        if (byId is not null)
            return byId;

        var byName = instances.Where(instance => string.Equals(
            instance.Name, idOrName, StringComparison.OrdinalIgnoreCase)).ToArray();
        return byName.Length switch
        {
            0 => throw new HorizonInstanceNotFoundException(idOrName),
            1 => byName[0],
            _ => throw new HorizonInstanceAmbiguousException(
                idOrName, byName.Select(instance => instance.Id).ToArray()),
        };
    }
}

/// <summary>The result of one read-only launcher command.</summary>
internal sealed record HorizonCommandResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>Runs one read-only launcher command; separated so JSON parsing is testable without a
/// child process.</summary>
internal interface IHorizonCommandRunner
{
    Task<HorizonCommandResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken ct);
}

/// <summary>The production runner: bounded output, no shell, read-only commands with launcher
/// self-update disabled so a status read cannot replace the binary underneath itself.</summary>
internal sealed class ProcessHorizonCommandRunner : IHorizonCommandRunner
{
    public async Task<HorizonCommandResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["HORIZON_LAUNCHER_NO_SELF_UPDATE"] = "1";

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
                throw new HorizonLauncherException($"Could not start '{executable}'.");
        }
        catch (Exception exception) when (exception is not HorizonLauncherException)
        {
            throw new HorizonLauncherException(
                $"Could not start Horizon's launcher '{executable}': {exception.Message}",
                exception);
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource.CancelAfter(timeout);
        var output = process.StandardOutput.ReadToEndAsync(timeoutSource.Token);
        var error = process.StandardError.ReadToEndAsync(timeoutSource.Token);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
            var stdout = await output.ConfigureAwait(false);
            var stderr = await error.ConfigureAwait(false);
            return new HorizonCommandResult(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Kill(process);
            throw new HorizonLauncherException(
                $"Horizon's launcher did not answer within {timeout.TotalSeconds:0} seconds.");
        }
        catch
        {
            Kill(process);
            throw;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process exited between the check and the kill.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Best effort on a process already tearing down.
        }
    }
}
