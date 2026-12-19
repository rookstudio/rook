using Re.Accounts;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Rook.Desktop.App.Integration.Tests.FixtureModule;

/// <summary>Integration-test provider module. Its login flow publishes a credential prompt and
/// waits for answers or cooperative cancellation through the real host operation coordinator.</summary>
public sealed class PromptProviderModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "desktop-fixture-provider";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddGame(new FixtureGame());
        builder.AddAccountProvider(new PromptProvider());
    }
}

internal sealed class FixtureGame : IGameStatus, IContentUpdate
{
    public const string GameIdValue = "eco:fixture";
    public const string InstanceIdValue = "default";

    public string Id => GameIdValue;

    public string GameId => GameIdValue;

    public string DisplayName => "Fixture Game";

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(
            GameIdValue,
            DisplayName,
            Ready: true,
            Summary: "Fixture game ready",
            Steps: [new ReadinessStep("Ready", true, null)],
            Next: null)
        {
            Capabilities = new GameCapabilities
            {
                ManagesInstall = true,
                HasMods = true,
                ContributesInstances = true,
            },
            InstallState = LauncherGameInstallState.Installed,
            InstallDetail = "fixture",
            SelectedInstanceId = InstanceIdValue,
            Instances =
            [
                new LauncherInstanceView(
                    InstanceIdValue,
                    "Fixture Default",
                    GameIdValue,
                    "1.0",
                    Selected: true,
                    Installed: true,
                    PendingInstall: false,
                    AccountId: null),
            ],
        });

    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        Task.FromResult(new ContentUpdateCheck(
            GameIdValue,
            instanceId ?? InstanceIdValue,
            CurrentVersion: "1.0",
            AvailableVersion: "2.0",
            Available: true,
            Summary: "update available",
            Changes: ["fixture-mod"]));

    public async Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        progress?.Report(new ContentUpdateProgress("download", 0.5, 1, 2));
        var syncDirectory = Environment.GetEnvironmentVariable("ROOK_DESKTOP_FIXTURE_SYNC_DIR");
        if (!string.IsNullOrWhiteSpace(syncDirectory))
        {
            Directory.CreateDirectory(syncDirectory);
            await WaitForGateAsync(Path.Combine(syncDirectory, "release-apply"), ct).ConfigureAwait(false);
        }
        progress?.Report(new ContentUpdateProgress("apply", 1.0, 2, 2));
        if (!string.IsNullOrWhiteSpace(syncDirectory))
            await WaitForGateAsync(Path.Combine(syncDirectory, "release-finish"), ct).ConfigureAwait(false);
        return new ContentUpdateResult(
            request.GameId,
            request.InstanceId ?? InstanceIdValue,
            Updated: true,
            FromVersion: "1.0",
            ToVersion: "2.0",
            Applied: 1,
            Summary: "updated",
            Changes: ["fixture-mod"]);
    }

    private static async Task WaitForGateAsync(string gatePath, CancellationToken ct)
    {
        if (File.Exists(gatePath))
            return;
        var directory = Path.GetDirectoryName(gatePath)
            ?? throw new InvalidOperationException("Fixture gate path has no directory.");
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FileSystemWatcher(directory, Path.GetFileName(gatePath))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
        };
        void Check(object? sender, FileSystemEventArgs args)
        {
            if (File.Exists(gatePath))
                signal.TrySetResult();
        }
        void CheckRenamed(object? sender, RenamedEventArgs args)
        {
            if (File.Exists(gatePath))
                signal.TrySetResult();
        }
        watcher.Created += Check;
        watcher.Changed += Check;
        watcher.Renamed += CheckRenamed;
        watcher.EnableRaisingEvents = true;
        using var registration = ct.Register(() => signal.TrySetCanceled(ct));
        if (File.Exists(gatePath))
            return;
        await signal.Task.ConfigureAwait(false);
    }
}

internal sealed class PromptProvider : IAccountProvider
{
    public string Id => "desktop-fixture-provider";

    public string DisplayName => "Desktop Fixture Provider";

    public IReadOnlyCollection<string> Capabilities { get; } = ["game-session"];

    public async Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await request.PresentChallenge(
            new AccountChallenge(
                AccountChallengeKind.ApiKey,
                Label: "Fixture sign-in",
                Hint: "Answer the username and secret prompts."),
            ct).ConfigureAwait(false);
        var credentials = request.AskCredentials is null
            ? null
            : await request.AskCredentials(
                new AccountCredentialRequest(
                    Id,
                    DefaultUsername: "fixture-user",
                    RequiresUsername: true,
                    RequiresPassword: true,
                    Message: "fixture credentials"),
                ct).ConfigureAwait(false);
        if (credentials is null)
            throw new AccountProviderException("cancelled", "The sign-in was cancelled.");
        var token = request.AskSecret is null
            ? null
            : await request.AskSecret("Fixture confirmation secret", null, ct).ConfigureAwait(false);
        // No credential is returned: the fixture exercises typed prompts and operation flow without
        // requiring an OS credential vault in the isolated integration profile.
        _ = token;
        return new AccountLoginResult(
            new AccountDraft(
                "fixture-" + credentials.Username.ToLowerInvariant(),
                credentials.Username,
                ProfileId: "desktop-fixture-profile",
                Profiles: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["default"] = credentials.Username,
                }));
    }

    public Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default) =>
        Task.FromResult(new AccountLoginResult(
            new AccountDraft(account.Provider + ":" + account.Id, account.Username, account.ProfileId),
            new AccountCredential { AccessToken = "rotated-fixture-token" }));
}
