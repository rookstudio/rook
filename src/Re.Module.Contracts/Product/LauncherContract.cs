using System.Text.Json.Serialization;
using Re.Vocab.Core;

namespace Re.Product;

/// <summary>The versioned machine contract a GUI (or any other non-terminal surface) reads from
/// <see cref="ProductCommandResult.Payload"/>. Flat <c>fields</c> remain for plain text and existing
/// scripts; these records carry the same facts without asking a surface to parse labels. In
/// <c>--json</c> output the nested path is <c>data.payload</c>.</summary>
public static class LauncherContract
{
    /// <summary>Version of the typed payload shapes. Version 2 replaces the game-shaped
    /// instance view with neutral facts and folds readiness and instances into one game row.</summary>
    public const int Version = 2;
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

/// <summary>One installed online account provider a surface can offer for sign-in.</summary>
public sealed record LauncherAccountProvider(string Id, string DisplayName);

/// <summary>All accounts and the consumer-wide selection a picker shows, plus the installed
/// online providers it can offer for sign-in. <see cref="Providers"/> is null only for a surface
/// built before provider discovery existed.</summary>
public sealed record LauncherAccountList(
    IReadOnlyList<LauncherAccountView> Accounts,
    string? SelectedAccountId,
    IReadOnlyList<LauncherAccountProvider>? Providers = null);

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

    /// <summary>The daemon-reported version when a status snapshot is available.</summary>
    public string? Version { get; init; }

    /// <summary>The daemon-reported wire protocol version, as text.</summary>
    public string? Protocol { get; init; }

    /// <summary>Why the daemon does not match this launcher, or null when compatible.</summary>
    public string? Skew { get; init; }
}

/// <summary>The result of selecting an account for one consumer.</summary>
public sealed record LauncherAccountSelection(string AccountId, string Consumer);

/// <summary>One first-run step in a game's readiness report.</summary>
public sealed record LauncherStepView(string Label, bool Done, string? Command);

/// <summary>The stable identity kinds a game can select. A surface renders the kind and never
/// infers an account from a profile or the reverse.</summary>
public static class LauncherIdentityKinds
{
    /// <summary>A selected shared account.</summary>
    public const string Account = "account";

    /// <summary>A selected game-owned offline profile.</summary>
    public const string Profile = "profile";
}

/// <summary>The identity a game would act on by default, with a stable kind and no credential
/// material.</summary>
public sealed record LauncherIdentityView(string Kind, string Id, string DisplayName);

/// <summary>A game's identity in an external store. <see cref="Kind"/> is an open provider-owned
/// token, and the pair with <see cref="Value"/> is stable and opaque; a surface renders the kind
/// and never parses the value or infers a store from it.</summary>
public sealed record GameExternalIdentity(string Kind, string Value);

/// <summary>The stable tokens naming where a game card came from. Lower rank wins when two sources
/// describe the same game, so a compiled module outranks a recipe or a store entry.</summary>
public static class GameCardSources
{
    /// <summary>A compiled game module registered its own contribution.</summary>
    public const string Module = "module";

    /// <summary>A local recipe describes the game.</summary>
    public const string Recipe = "recipe";

    /// <summary>A local discovery scan found the game.</summary>
    public const string Local = "local";

    /// <summary>An external store reports the game.</summary>
    public const string Store = "store";

    /// <summary>Returns the precedence rank of <paramref name="source"/>: module, null and empty
    /// rank 0, recipe 1, local 2, store 3, and any other token 4.</summary>
    public static int Rank(string? source) => source?.Trim().ToLowerInvariant() switch
    {
        null or "" or Module => 0,
        Recipe => 1,
        Local => 2,
        Store => 3,
        _ => 4,
    };
}

/// <summary>An exact next command: the CLI route without the <c>rl</c> prefix and its arguments.
/// A surface can render or dispatch it without parsing a prose sentence; the legacy
/// <see cref="LauncherGameView.Next"/> string remains for compatibility.</summary>
public sealed record LauncherNextCommand(string Route, IReadOnlyList<string> Arguments)
{
    /// <summary>Renders the exact shell line a text surface shows, including the <c>rl</c>
    /// prefix. The route is the CLI path without that prefix.</summary>
    public string ToCommandLine()
    {
        var parts = new List<string> { "rl", Route.Trim() };
        parts.AddRange(Arguments.Where(argument => argument.Length != 0));
        return string.Join(' ', parts.Where(part => part.Length != 0));
    }
}

/// <summary>One local workspace target as a GUI or terminal surface reads it.</summary>
public sealed record LauncherGameTargetView(
    string GameId,
    string GameName,
    string Id,
    string Name,
    string Kind,
    string Isolation,
    string? Version,
    int ContentCount,
    bool Active,
    bool Installed,
    string? Detail)
{
    /// <summary>The stable capability tokens the target declares.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>Game-owned display facts keyed by a stable token.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Whether the game exposes an explicit activation rule.</summary>
    public bool CanSelect { get; init; }

    /// <summary>Whether the game exposes a creation rule for this target family.</summary>
    public bool CanCreate { get; init; }

    /// <summary>Whether the game exposes a deletion rule for this target.</summary>
    public bool CanDelete { get; init; }

    /// <summary>Whether the platform may apply a newer revision without a person.</summary>
    public bool AllowsAutoApply { get; init; }

    /// <summary>Whether the game must be closed before the target changes.</summary>
    public bool RequiresClosedGame { get; init; }

    /// <summary>The live play state of the target, when the game publishes it. Null means unknown,
    /// not stopped.</summary>
    public LauncherInstanceActivity? Activity { get; init; }
}

/// <summary>One installed game as a GUI or terminal surface reads it: readiness, install evidence,
/// selection and every instance. This is the wire projection of <see cref="GameStatus"/>; the
/// contribution model is not serialized directly, so a surface never depends on a game's internal
/// naming.</summary>
public sealed record LauncherGameView(
    string Id,
    string DisplayName,
    bool Ready,
    string Summary,
    string? Next,
    IReadOnlyList<LauncherStepView> Steps,
    IReadOnlyList<LauncherInstanceView> Instances,
    string? SelectedInstanceId,
    string? SelectedAccountId)
{
    /// <summary>The canonical platform targets for this game, including profiles and global
    /// targets that have no instance row.</summary>
    public IReadOnlyList<LauncherGameTargetView> Targets { get; init; } = [];

    /// <summary>What this game actually fills. Defaults to none so a surface never invents an
    /// instance or account affordance.</summary>
    public GameCapabilities Capabilities { get; init; } = new();

    /// <summary>A stable install state, or <see cref="LauncherGameInstallState.Unknown"/>.</summary>
    public string InstallState { get; init; } = LauncherGameInstallState.Unknown;

    /// <summary>Human-readable evidence for <see cref="InstallState"/>.</summary>
    public string? InstallDetail { get; init; }

    /// <summary>Structured local evidence for the install state.</summary>
    public LauncherGameInstallEvidence? InstallEvidence { get; init; }

    /// <summary>The redacted inspection failure when reading this game failed; null for a normal
    /// read. The row's summary still carries the human-readable form.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InspectionError { get; init; }

    /// <summary>The game's own local image, when its module has one.</summary>
    public ImageRef? Image { get; init; }

    /// <summary>The subject this game would act on by default, when it has one that is not an
    /// instance. Server-oriented games publish their selected server here.</summary>
    public GameSubjectRef? SelectedSubject { get; init; }

    /// <summary>The typed account or offline-profile identity this game would act on. The legacy
    /// <see cref="SelectedAccountId"/> remains for account-only consumers.</summary>
    public LauncherIdentityView? SelectedIdentity { get; init; }

    /// <summary>The exact next command, when the game can name one. The legacy
    /// <see cref="Next"/> string remains for text surfaces and older scripts.</summary>
    public LauncherNextCommand? NextCommand { get; init; }

    /// <summary>Game-owned display facts that are not instances.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The platform's play-time block for this game, or null when it has no history.</summary>
    public LauncherPlayGameStatsView? Stats { get; init; }

    /// <summary>The external store that currently owns the install, such as <c>example-store</c>,
    /// or null when the launcher owns it or no store claims it.</summary>
    public string? OwningStore { get; init; }

    /// <summary>Where the card came from, one of <see cref="GameCardSources"/>, or null when
    /// unknown.</summary>
    public string? Source { get; init; }

    /// <summary>The card's game kind token, when the contributor distinguishes kinds.</summary>
    public string? Kind { get; init; }

    /// <summary>The game's external-store identity, when it has one that is not an account or an
    /// instance.</summary>
    public GameExternalIdentity? ExternalIdentity { get; init; }
}

/// <summary>Every installed game's readiness, the home screen's first read.</summary>
public sealed record LauncherGameList(IReadOnlyList<LauncherGameView> Games);

/// <summary>Every platform target across installed games, optionally filtered to one game.</summary>
public sealed record LauncherGameTargetList(IReadOnlyList<LauncherGameTargetView> Targets);

/// <summary>One local, platform-owned checkpoint of a target's game-owned bytes.</summary>
public sealed record LauncherGameTargetCheckpointView(
    string Id,
    string GameId,
    string GameName,
    string TargetId,
    string TargetName,
    DateTimeOffset CreatedAt,
    string Reason,
    int Files,
    long Bytes,
    IReadOnlyList<string> Warnings);

/// <summary>Checkpoints for one target or the whole platform.</summary>
public sealed record LauncherGameTargetCheckpointList(
    IReadOnlyList<LauncherGameTargetCheckpointView> Checkpoints);

/// <summary>One doctor finding with stable tokens instead of display prose.</summary>
public sealed record LauncherDoctorDiagnosticView(
    string Area,
    string Probe,
    string Code,
    string Severity,
    string? Remediation,
    string RepairDisposition)
{
    /// <summary>Human-readable evidence for the finding.</summary>
    public string? Message { get; init; }

    /// <summary>Structured, non-secret evidence for a detail view.</summary>
    public IReadOnlyDictionary<string, string>? Details { get; init; }
}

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

/// <summary>The live play state of one instance. <see cref="Running"/> is true only after the
/// platform attached a real process; a launch that is still starting is not another client.</summary>
public sealed record LauncherInstanceActivity(
    bool Running,
    string? SessionId,
    DateTimeOffset? StartedAt,
    long PlayedSeconds,
    DateTimeOffset? LastPlayedAt);

/// <summary>The neutral instance metadata a detail form edits, without game-specific facts.</summary>
public sealed record LauncherInstanceMetadata(
    string? Description,
    int Order,
    IReadOnlyDictionary<string, string> Environment);

/// <summary>One instance as a GUI list row or detail panel reads it. The record is deliberately
/// game-neutral: loader, Java, memory and window are facts a particular game publishes through
/// <see cref="Facts"/>, not fields every game must pretend to have. <see cref="Activity"/> and
/// <see cref="Metadata"/> carry the fields every game shares, so a surface does not parse a fact
/// string to decide whether a client is running.</summary>
public sealed record LauncherInstanceView(
    string Id,
    string Name,
    string GameId,
    string? GameVersion,
    bool Selected,
    bool Installed,
    bool PendingInstall,
    string? AccountId)
{
    /// <summary>Game-owned display facts, keyed by a stable token such as <c>loader</c>,
    /// <c>java</c>, <c>memory</c> or <c>branch</c>. A surface renders the values it knows and
    /// ignores the rest; it never parses them to make a launch decision.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The instance's own local image, when the game has one.</summary>
    public ImageRef? Image { get; init; }

    /// <summary>The live play state, when the game publishes it. Null means unknown, not stopped.</summary>
    public LauncherInstanceActivity? Activity { get; init; }

    /// <summary>The shared editable metadata, when the game owns it.</summary>
    public LauncherInstanceMetadata? Metadata { get; init; }
}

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
/// guessing from empty lists: an external-store or command-only game says so explicitly, and the
/// GUI renders only sections the module can fill.</summary>
public sealed record GameCapabilities
{
    /// <summary>Whether the module contributes the platform instance model. False means its
    /// instance-like objects are game-owned and are reached through its commands.</summary>
    public bool ContributesInstances { get; init; }

    /// <summary>Optional presentation for this game's targets, including before first creation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GameWorkspaceLayout? Workspace { get; init; }

    /// <summary>Whether the module consumes the shared account broker and its consumer binding.</summary>
    public bool UsesAccounts { get; init; }

    /// <summary>Whether the game has a mod surface, local or external.</summary>
    public bool HasMods { get; init; }

    /// <summary>Whether the launcher owns install, repair and update; false means an external
    /// client does.</summary>
    public bool ManagesInstall { get; init; }

    /// <summary>Whether the module exposes any launch path, supervised or hand-off. False means a
    /// surface must not offer a play action.</summary>
    public bool CanLaunch { get; init; }

    /// <summary>Whether the launcher waits for and records the launched process's pid and exit
    /// code. False for a hand-off launch the launcher cannot observe.</summary>
    public bool SupervisesProcess { get; init; }

    /// <summary>The external stores that may own an install of this game, such as
    /// <c>example-store</c>. Empty when no store owns installs.</summary>
    public IReadOnlyList<string> ExternalStores { get; init; } = [];

    /// <summary>Whether the game refuses to run on a version other than the server's. The
    /// overview shows this without a network call; the launch path asks the game's
    /// <c>IGameUpdateGate</c> before it starts the process.</summary>
    public bool RequiresCurrentVersion { get; init; }
}

/// <summary>The whole first-screen snapshot, read from one command so a GUI never combines
/// half-updated state from several calls.</summary>
public sealed record LauncherOverview(
    IReadOnlyList<LauncherAccountView> Accounts,
    string? SelectedAccountId,
    IReadOnlyList<LauncherGameView> Games)
{
    /// <summary>Why the account picker could not be read, or null when accounts were read.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccountsError { get; init; }
}
