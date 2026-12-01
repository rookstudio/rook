using Re.Vocab.Core;

namespace Re.Product;

/// <summary>The versioned machine contract a GUI (or any other non-terminal surface) reads from
/// <see cref="ProductCommandResult.Payload"/>. Flat <c>fields</c> remain for plain text and existing
/// scripts; these records carry the same facts without asking a surface to parse labels. In
/// <c>--json</c> output the nested path is <c>data.payload</c>.</summary>
public static class LauncherContract
{
    /// <summary>Version of the typed payload shapes. Bump only for an incompatible change.</summary>
    public const int Version = 1;
}

/// <summary>One account a surface can list or select, with no credential material.</summary>
public sealed record LauncherAccountView(
    string Id,
    string Provider,
    string Username,
    string? ProfileId,
    bool Offline,
    bool Selected,
    DateTimeOffset? ExpiresAt);

/// <summary>All accounts and the consumer-wide selection a picker shows.</summary>
public sealed record LauncherAccountList(
    IReadOnlyList<LauncherAccountView> Accounts,
    string? SelectedAccountId);

/// <summary>One game/consumer's selected account, or an explicit unbound state.</summary>
public sealed record LauncherAccountBindingView(string Consumer, string? AccountId);

/// <summary>The per-consumer bindings payload the accounts and workspace pages read.</summary>
public sealed record LauncherAccountBindingsView(IReadOnlyList<LauncherAccountBindingView> Bindings);

/// <summary>The daemon status payload; flat fields remain for CLI compatibility.</summary>
public sealed record LauncherDaemonStatusView(
    bool Listening,
    string SocketPath,
    int? Pid,
    bool PidAlive)
{
    /// <summary>The same state as <see cref="Listening"/>, named for a script that asks whether
    /// the daemon is running rather than whether a socket is listening.</summary>
    public bool Running => Listening;
}

/// <summary>The result of selecting an account for one consumer.</summary>
public sealed record LauncherAccountSelection(string AccountId, string Consumer);

/// <summary>One first-run step in a game's readiness report.</summary>
public sealed record LauncherStepView(string Label, bool Done, string? Command);

/// <summary>One installed game's readiness, with a runnable next command when it is not ready.</summary>
public sealed record LauncherGameView(
    string Id,
    string DisplayName,
    bool Ready,
    string Summary,
    string? Next,
    IReadOnlyList<LauncherStepView> Steps)
{
    /// <summary>The game's own local image, when its module has one. A surface that cannot draw it
    /// ignores this; a GUI can use the path without asking the module for another read.</summary>
    public ImageRef? Image { get; init; }
}

/// <summary>Every installed game's readiness, the home screen's first read.</summary>
public sealed record LauncherGameList(IReadOnlyList<LauncherGameView> Games);

/// <summary>One doctor finding with stable tokens instead of display prose.</summary>
public sealed record LauncherDoctorDiagnosticView(
    string Area,
    string Probe,
    string Code,
    string Severity,
    string? Remediation,
    string RepairDisposition);

/// <summary>The complete product doctor result as a GUI reads it. The flat fields remain the
/// terminal and compatibility surface; <c>healthy</c>, <c>truncated</c> and <c>diagnostics</c> stay
/// at the data root as well so older clients keep working during the payload transition.</summary>
public sealed record LauncherDoctorView(
    bool Healthy,
    bool Truncated,
    IReadOnlyList<LauncherDoctorDiagnosticView> Diagnostics);

/// <summary>An exact loader pin on an instance, with both the stable uid and a display name.</summary>
public sealed record LauncherLoaderView(string Uid, string Name, string Version);

/// <summary>The Java policy an instance carries, as data a settings form can edit.</summary>
public sealed record LauncherJavaView(string Mode, string? Target, int? RequiredMajor);

/// <summary>The window shape an instance launches with.</summary>
public sealed record LauncherWindowView(int Width, int Height, bool Fullscreen);

/// <summary>The optional server an instance joins after launch.</summary>
public sealed record LauncherServerView(string? Address, ushort? Port);

/// <summary>The full launch preference set, without credentials or machine-specific paths.</summary>
public sealed record LauncherLaunchView(
    int MinimumMemoryMiB,
    int MaximumMemoryMiB,
    LauncherWindowView Window,
    LauncherServerView Server,
    IReadOnlyList<string> ExtraJvmArguments,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    string? PreLaunchCommand,
    string? PostExitCommand);

/// <summary>One instance as a GUI list row or detail panel reads it.</summary>
public sealed record LauncherInstanceView(
    string Id,
    string Name,
    string GameId,
    string GameVersion,
    LauncherLoaderView? Loader,
    bool Selected,
    bool Installed,
    bool PendingInstall,
    string? AccountId,
    LauncherJavaView Java,
    LauncherLaunchView Launch);

/// <summary>All instances plus the selected id, or an empty list when none exist.</summary>
public sealed record LauncherInstanceList(
    IReadOnlyList<LauncherInstanceView> Instances,
    string? SelectedInstanceId);

/// <summary>One game release from the catalog, with support and recommendation flags.</summary>
public sealed record LauncherVersionView(
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>The vanilla releases a version picker offers.</summary>
public sealed record LauncherVersionList(IReadOnlyList<LauncherVersionView> Versions);

/// <summary>One loader build compatible with a game version.</summary>
public sealed record LauncherLoaderVersionView(
    string Loader,
    string Uid,
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    string Compatibility,
    bool Recommended,
    bool Supported);

/// <summary>The loader builds a loader-version picker offers.</summary>
public sealed record LauncherLoaderVersionList(
    string Loader,
    string? GameVersion,
    IReadOnlyList<LauncherLoaderVersionView> Versions);

/// <summary>The typed outcome of one supervised launch, with no credential material.</summary>
public sealed record LauncherLaunchResult(
    string OperationId,
    string Status,
    string InstanceId,
    string AccountId,
    bool Approved,
    bool Started,
    bool Successful,
    string Consent,
    string? Refusal,
    int? ExitCode,
    string? Error,
    string? Diagnostics,
    string? Caveat,
    IReadOnlyList<string> Recovered);

/// <summary>The guided play result, including which stage was reached even when a later consent or
/// launch step did not complete.</summary>
public sealed record LauncherPlayView(
    string AccountId,
    string Username,
    string Provider,
    string InstanceId,
    string GameVersion,
    LauncherLoaderView? Loader)
{
    /// <summary><c>not-needed</c>, <c>already-installed</c>, <c>installed</c> or <c>failed</c>.</summary>
    public string Install { get; init; } = "not-needed";

    /// <summary><c>not-started</c>, <c>started</c> or <c>failed</c>.</summary>
    public string Launch { get; init; } = "not-started";

    /// <summary>The launch operation detail once a launch was attempted.</summary>
    public LauncherLaunchResult? LaunchResult { get; init; }

    /// <summary>The exact command that continues a stopped guided run, when one is known.</summary>
    public string? Next { get; init; }
}

/// <summary>One compatible mod a search returned. Discovery metadata only: the add operation
/// resolves and proves the exact artifact again.</summary>
public sealed record LauncherModHit(
    string Provider,
    string ProjectId,
    string Title,
    string? Summary);

/// <summary>Mods matching one query for one instance.</summary>
public sealed record LauncherModSearchResult(
    string InstanceId,
    string Query,
    IReadOnlyList<LauncherModHit> Mods);

/// <summary>One requested mod root and the version materialized for it, if any.</summary>
public sealed record LauncherModView(
    string Provider,
    string ProjectId,
    bool Enabled,
    string? Version);

/// <summary>The requested mod roots of one instance.</summary>
public sealed record LauncherModList(
    string InstanceId,
    IReadOnlyList<LauncherModView> Mods);

/// <summary>A background operation a surface can watch by id.</summary>
public sealed record LauncherOperationView(string OperationId, string Status);

/// <summary>One outside source an install or launch would reach.</summary>
public sealed record LauncherSourceView(string Kind, string Prefix, string Purpose);

/// <summary>One proposed install stage, including its consent and refusal codes.</summary>
public sealed record LauncherPlanStageView(
    int Stage,
    int Steps,
    long PayloadBytes,
    bool Irreversible,
    string Consent,
    IReadOnlyList<string> RefusalCodes);

/// <summary>A dry-run plan a GUI shows before asking for download consent.</summary>
public sealed record LauncherInstallPlanView(
    string InstanceId,
    int StageCount,
    long PayloadBytes,
    long NetworkBytes,
    IReadOnlyList<LauncherSourceView> Sources,
    IReadOnlyList<LauncherPlanStageView> Stages);

/// <summary>One failed install step with its stable code.</summary>
public sealed record LauncherFailureView(string Step, string Code);

/// <summary>One interrupted step classified before new effects began.</summary>
public sealed record LauncherRecoveryView(
    string Step,
    string Case,
    IReadOnlyList<string> Targets);

/// <summary>The typed install or repair outcome.</summary>
public sealed record LauncherInstallResult(
    string OperationId,
    string Status,
    string InstanceId,
    string Outcome,
    int Applied,
    int Skipped,
    bool Succeeded,
    IReadOnlyList<LauncherFailureView> Failed,
    IReadOnlyList<int> DeclinedStages,
    IReadOnlyList<LauncherRecoveryView> Recovered,
    IReadOnlyList<string> UnconsentedSources);

/// <summary>A game's contribution to the single home-screen snapshot: readiness plus its durable
/// instances. The platform neither names the game nor knows how to list its instances.</summary>
public interface ILauncherGame
{
    /// <summary>Stable ecosystem identity, shared with <see cref="LauncherGameView.Id"/>.</summary>
    string Id { get; }

    /// <summary>Human name shown in the picker.</summary>
    string DisplayName { get; }

    /// <summary>Reads local durable state only; never fetches metadata or bytes.</summary>
    Task<LauncherGameState> InspectGameAsync(CancellationToken ct = default);
}

/// <summary>The stable install-state vocabulary a surface can branch on without parsing a status
/// sentence. A launcher-managed game uses <see cref="Installed"/> only after its own seal; an
/// external store may report an asynchronous request or a pending update.</summary>
public static class LauncherGameInstallState
{
    /// <summary>The module did not inspect install state.</summary>
    public const string Unknown = "unknown";

    /// <summary>The external store is absent or cannot answer.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>No installed content exists.</summary>
    public const string NotInstalled = "not-installed";

    /// <summary>The external store accepted an install request and queued it.</summary>
    public const string Queued = "queued";

    /// <summary>Content is being downloaded, staged or committed.</summary>
    public const string Installing = "installing";

    /// <summary>Content is installed but an update is required or pending.</summary>
    public const string UpdatePending = "update-pending";

    /// <summary>Content is complete and playable.</summary>
    public const string Installed = "installed";

    /// <summary>The store reports missing or corrupt files; repair is required.</summary>
    public const string FilesCorrupt = "files-corrupt";
}

/// <summary>Read-only evidence behind an install state. A surface can show the build and source
/// without inventing progress or treating a local manifest as proof of ownership.</summary>
public sealed record LauncherGameInstallEvidence(
    string Source,
    string? BuildId,
    DateTimeOffset? UpdatedAt);

/// <summary>What a game module actually contributes to the launcher surface. Capabilities replace
/// guessing from empty lists: a readiness-only or external-store game says so explicitly, and the
/// GUI renders only sections the module can fill.</summary>
public sealed record LauncherGameCapabilities
{
    /// <summary>Whether the module contributes the platform instance model. False means its
    /// instance-like objects are game-owned and are reached through its commands.</summary>
    public bool ContributesInstances { get; init; }

    /// <summary>Whether the module consumes the shared account broker and its consumer binding.</summary>
    public bool UsesAccounts { get; init; }

    /// <summary>Whether the game has a mod surface, local or external.</summary>
    public bool HasMods { get; init; }

    /// <summary>Whether the launcher owns install, repair and update; false means an external
    /// client does.</summary>
    public bool ManagesInstall { get; init; }

    /// <summary>Whether the launcher supervises the game process; false means it hands the launch
    /// to an external client and cannot report the game's exit.</summary>
    public bool ManagesLaunch { get; init; }

    /// <summary>The external client that owns install and launch, such as <c>steam</c>, or null.</summary>
    public string? ExternalStore { get; init; }
}

/// <summary>One game as the GUI home screen reads it: readiness, selection and every instance.</summary>
public sealed record LauncherGameState(
    string Id,
    string DisplayName,
    bool Ready,
    string Summary,
    string? Next,
    IReadOnlyList<LauncherStepView> Steps,
    string? SelectedAccountId,
    string? SelectedInstanceId,
    IReadOnlyList<LauncherInstanceView> Instances)
{
    /// <summary>The sections this module actually fills. Defaults to none so a game that forgets to
    /// declare capabilities is rendered conservatively rather than with fake instance or account
    /// affordances.</summary>
    public LauncherGameCapabilities Capabilities { get; init; } = new();

    /// <summary>A stable install state, or <see cref="LauncherGameInstallState.Unknown"/> when the
    /// module does not model it.</summary>
    public string InstallState { get; init; } = LauncherGameInstallState.Unknown;

    /// <summary>Human-readable evidence for <see cref="InstallState"/>, without paths or secrets
    /// that a surface should not show.</summary>
    public string? InstallDetail { get; init; }

    /// <summary>Structured local evidence for the state, or null when the module has none.</summary>
    public LauncherGameInstallEvidence? InstallEvidence { get; init; }

    /// <summary>The game's own local image, when the module has one. The source is a local path
    /// and may be absent; a surface must degrade to its normal text or generated art.</summary>
    public ImageRef? Image { get; init; }
}

/// <summary>The whole first-screen snapshot, read from one command so a GUI never combines
/// half-updated state from several calls.</summary>
public sealed record LauncherOverview(
    IReadOnlyList<LauncherAccountView> Accounts,
    string? SelectedAccountId,
    IReadOnlyList<LauncherGameState> Games);
