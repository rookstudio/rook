using Re.Accounts;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests.Support;

internal static class WorkspaceTestData
{
    public static readonly DateTimeOffset At = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    public static Page<T> Page<T>(
        IReadOnlyList<T> items,
        string? cursor,
        StateStamp stamp) =>
        new(items, cursor, stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch);

    public static GameCard Card(
        string gameId,
        string? displayName = null,
        bool ready = true,
        string installState = LauncherGameInstallState.Installed,
        string generation = "gen-1",
        long revision = 0,
        string epoch = "epoch-1",
        GameCapabilities? capabilities = null,
        string? selectedIdentityId = null,
        IReadOnlyList<GameReadinessStep>? steps = null,
        IReadOnlyList<LauncherInstanceView>? instances = null,
        ApiDiagnostic? unavailableReason = null,
        NextAction? nextAction = null) =>
        new(
            GameId: gameId,
            DisplayName: displayName ?? "Game " + gameId,
            Ready: ready,
            Summary: "ready",
            InstallState: installState,
            InstallDetail: null,
            InstallEvidence: null,
            Capabilities: capabilities,
            Image: null,
            SelectedInstanceId: instances?.FirstOrDefault(instance => instance.Selected)?.Id,
            SelectedAccountId: null,
            SelectedIdentity: selectedIdentityId is null
                ? null
                : new LauncherIdentityView("local", selectedIdentityId, "Player"),
            SelectedSubject: null,
            Steps: steps ?? [new GameReadinessStep("Setup", true)],
            Instances: instances ?? [],
            Facts: new Dictionary<string, string>(StringComparer.Ordinal) { ["source"] = "test" },
            Stats: null,
            OwningStore: null,
            Source: null,
            Kind: null,
            ExternalIdentity: null,
            NextAction: nextAction,
            UnavailableReason: unavailableReason)
        {
            CatalogGeneration = generation,
            StateRevision = revision,
            DaemonEpoch = epoch,
        };

    public static OverviewSnapshot Snapshot(
        IReadOnlyList<GameCard> games,
        string generation = "gen-1",
        long revision = 0,
        string epoch = "epoch-1",
        IReadOnlyList<AccountSummary>? accounts = null,
        string? selectedAccountId = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null,
        IReadOnlyList<ModuleSurface>? surfaces = null) =>
        new(
            games,
            accounts,
            selectedAccountId,
            generation,
            revision,
            At,
            diagnostics ?? [])
        {
            DaemonEpoch = epoch,
            Surfaces = surfaces ?? [],
        };

    public static OverviewSnapshot SnapshotAt(
        IReadOnlyList<GameCard> games,
        StateStamp stamp,
        IReadOnlyList<AccountSummary>? accounts = null,
        string? selectedAccountId = null,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null,
        IReadOnlyList<ModuleSurface>? surfaces = null) =>
        Snapshot(
            games.Select(card => card with
            {
                CatalogGeneration = stamp.CatalogGeneration,
                StateRevision = stamp.Revision,
                DaemonEpoch = stamp.DaemonEpoch,
            }).ToArray(),
            stamp.CatalogGeneration,
            stamp.Revision,
            stamp.DaemonEpoch,
            accounts,
            selectedAccountId,
            diagnostics,
            surfaces);

    public static AccountSummary Account(
        string id,
        bool selected = false,
        string healthState = AccountHealthStates.Fresh,
        bool offline = false) =>
        new(
            Id: id,
            Provider: "provider",
            Username: "user-" + id,
            ProfileId: "profile-" + id,
            Profiles: new Dictionary<string, string>(StringComparer.Ordinal),
            Offline: offline,
            Selected: selected,
            ExpiresAt: At.AddHours(1),
            Health: new AccountHealth(healthState, At.AddHours(1), CanRefresh: true));

    public static GameTarget Target(
        string gameId,
        string id,
        bool active = false,
        GameTargetKind kind = GameTargetKind.Instance,
        string version = "1.0",
        string? detail = null) =>
        new(
            GameId: gameId,
            GameName: "Game " + gameId,
            Id: id,
            Name: id + " target",
            Kind: kind,
            Isolation: GameTargetIsolation.Isolated,
            Version: version,
            ContentCount: 1,
            Active: active)
        {
            Detail = detail,
            Capabilities = [GameTargetCapabilities.Launch],
            Rules = new GameTargetRules(CanSelect: true, CanCreate: true, CanDelete: true),
        };

    public static GameTargetCheckpoint Checkpoint(
        string gameId,
        string targetId,
        string id,
        string reason = "before change") =>
        new(
            Id: id,
            GameId: gameId,
            GameName: "Game " + gameId,
            TargetId: targetId,
            TargetName: targetId + " target",
            CreatedAt: At,
            Reason: reason,
            Files: 3,
            Bytes: 1024,
            Warnings: []);

    public static ContentProfile Profile(
        string gameId,
        string instanceId,
        bool active = true,
        IReadOnlyList<ContentEntry>? entries = null) =>
        new(
            GameId: gameId,
            InstanceId: instanceId,
            DisplayName: "Profile " + instanceId,
            GameVersion: "1.0",
            Entries: entries ?? [new ContentEntry("mod-a", "Mod A", ContentKinds.Mod, "1.0", "local")],
            Policy: new ContentPolicy())
        {
            IsActive = active,
        };

    public static ContentDeploymentState Deployment(
        string instanceId,
        string? revision = "rev-1",
        IReadOnlyList<string>? warnings = null) =>
        new(
            InstanceId: instanceId,
            Revision: revision,
            Method: ContentDeploymentMethods.Auto,
            Files: [],
            Conflicts: [],
            Warnings: warnings ?? []);

    public static ContentUpdateStatus UpdateStatus(
        string gameId,
        string? instanceId = null,
        bool available = false,
        bool due = false) =>
        new(
            GameId: gameId,
            InstanceId: instanceId,
            Mode: "notify",
            CurrentVersion: "1.0",
            AvailableVersion: available ? "1.1" : "1.0",
            Available: available,
            Due: due,
            Summary: "update status");

    public static LaunchPlanView LaunchPlan(
        bool canApply = true,
        string planId = "launch-plan-1",
        string planHash = "launch-hash-1",
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            planId,
            planHash,
            canApply,
            [new Effect(EffectKind.Process, "game:eco:test/target:main"), new Effect(EffectKind.Read, "game:eco:test")],
            [EffectKind.Process],
            diagnostics ?? [],
            "test.plugin",
            "instance",
            "main",
            "Allow launch",
            null);

    public static ApiException ApiError(string code, string message = "refused") =>
        new(new ApiError(code, message));
}
