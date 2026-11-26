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
    IReadOnlyList<LauncherStepView> Steps);

/// <summary>Every installed game's readiness, the home screen's first read.</summary>
public sealed record LauncherGameList(IReadOnlyList<LauncherGameView> Games);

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

/// <summary>One Minecraft release from the catalog, with support and recommendation flags.</summary>
public sealed record LauncherVersionView(
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>The vanilla releases a version picker offers.</summary>
public sealed record LauncherVersionList(IReadOnlyList<LauncherVersionView> Versions);

/// <summary>One loader build compatible with a Minecraft version.</summary>
public sealed record LauncherLoaderVersionView(
    string Loader,
    string Uid,
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    string MinecraftCompatibility,
    bool Recommended,
    bool Supported);

/// <summary>The loader builds a loader-version picker offers.</summary>
public sealed record LauncherLoaderVersionList(
    string Loader,
    string? Minecraft,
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
    string MinecraftVersion,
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
    /// <summary>Whether this module contributes an instance model. A readiness-only module still
    /// has commands, but an empty instance list means "not modeled", not "no instances".</summary>
    public bool TracksInstances { get; init; }
}

/// <summary>The whole first-screen snapshot, read from one command so a GUI never combines
/// half-updated state from several calls.</summary>
public sealed record LauncherOverview(
    IReadOnlyList<LauncherAccountView> Accounts,
    string? SelectedAccountId,
    IReadOnlyList<LauncherGameState> Games);
