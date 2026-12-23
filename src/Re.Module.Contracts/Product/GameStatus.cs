using Re.Abi;

using Re.Vocab.Core;

namespace Re.Product;

/// <summary>The one status contribution a game module makes. It replaces the split readiness and
/// launcher-game surfaces: a game returns its setup steps, install evidence and instance list from
/// a single read, so the terminal status and the GUI overview cannot disagree or inspect it twice.
/// An extension module that has no game page simply does not contribute one.
/// <para>A game contribution may also implement <see cref="IContentGame"/> and/or
/// <see cref="ISaveGame"/>. Those are optional capabilities on the same object, not separate
/// registrations: the platform discovers them by type, so a game keeps one identity and one
/// lifecycle, and a game with no content or save model simply does not implement them.</para></summary>
public interface IGameStatus
{
    /// <summary>Stable ecosystem identity, for example <c>eco:example</c>. It is the same id in
    /// every surface and does not change when the command root changes.</summary>
    string Id { get; }

    /// <summary>Human name shown in the platform status and the game picker.</summary>
    string DisplayName { get; }

    /// <summary>Reads local durable state only; never fetches metadata or bytes.</summary>
    Task<GameStatus> InspectAsync(CancellationToken ct = default);
}

/// <summary>A live source of game contributions, re-queried for every platform read. A provider is
/// what makes a card dynamic: an external library that changes while the launcher runs (a Steam app
/// installed or removed, a local recipe imported or deleted) is visible on the next read without a
/// module reload or a rebuilt service graph.</summary>
public interface IGameStatusProvider
{
    /// <summary>Returns the contributions this source currently owns. The platform calls this on
    /// every read, so implementations must return cheap local state and must not cache a snapshot
    /// across a change they can observe themselves.</summary>
    Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default);
}

/// <summary>The platform's live set of game contributions. The composition root seeds one static
/// contribution per game module and every dynamic provider; a surface reads it through
/// <see cref="ListAsync"/> instead of a list captured at module-registration time.</summary>
public interface IGameStatusRegistry
{
    /// <summary>A monotonic counter bumped by every successful registration change. A caller that
    /// caches a derivation can compare revisions, but rendering must still call
    /// <see cref="ListAsync"/> because a provider's own contents can change without a mutation.</summary>
    long Revision { get; }

    /// <summary>Raised after a registration change, outside the registry lock. A provider's
    /// internal content change does not raise it.</summary>
    event EventHandler? Changed;

    /// <summary>Registers one static contribution. A duplicate id keeps the first registration and
    /// does not change the revision.</summary>
    void Add(IGameStatus game);

    /// <summary>Registers one static contribution and returns its lifecycle handle. A plugin can
    /// attach the handle to its activation so disabling the plugin hides the card without
    /// unregistering the module. The default keeps older registries source-compatible: it adds the
    /// game and returns a no-op handle.</summary>
    IPluginAttachment Register(IGameStatus game)
    {
        Add(game);
        return NullPluginAttachment.Instance;
    }

    /// <summary>Registers a dynamic source. The same provider instance registered twice keeps one;
    /// the first registration wins.</summary>
    void AddProvider(IGameStatusProvider provider);

    /// <summary>Removes a static contribution by its ordinal id. Returns false when no static
    /// contribution owns that id; a provider-supplied card changes when its provider stops
    /// returning it.</summary>
    bool Remove(string gameId);

    /// <summary>Removes a provider by reference identity. Returns false when it was not registered.</summary>
    bool RemoveProvider(IGameStatusProvider provider);

    /// <summary>The read-time snapshot every surface uses. Providers are re-queried on every call,
    /// so an external change is visible without rebuilding the module graph. Static contributions
    /// come first in registration order, then provider results in provider order; ordinal id
    /// dedupe keeps the first registration when two sources describe the same game.</summary>
    Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default);

    /// <summary>Composition conflicts observed by the most recent <see cref="ListAsync"/> or by a
    /// duplicate static registration: two sources claimed one game id and the first won. Empty
    /// when no collision has been seen. This is diagnostic evidence, never a second registry.</summary>
    IReadOnlyList<GameStatusConflict> ListConflicts() => [];

    /// <summary>The ids claimed by static module contributions. A dynamic provider checks this
    /// before an effect so a pack cannot act under an id a compiled module already owns.</summary>
    IReadOnlyCollection<string> StaticIds => [];
}

/// <summary>One game id claimed twice. <see cref="Winner"/> and <see cref="Loser"/> name the
/// retained and dropped sources so a doctor or status surface can name both without parsing logs.
/// </summary>
public sealed record GameStatusConflict(string Id, string Winner, string Loser);

/// <summary>Portable lettering hints for a game's display name. A surface can ignore any hint.</summary>
public static class GameLettering
{
    /// <summary>Heavy upright letters with a raised edge.</summary>
    public const string Block = "block";

    /// <summary>Spaced serif letters against an ink seal.</summary>
    public const string Ink = "ink";

    /// <summary>Slanted letters with a contrasting trail.</summary>
    public const string Speed = "speed";
}

/// <summary>Optional game-owned identity, independent of the card image. Surfaces choose their own
/// layout and keep the display name for search, accessibility and missing artwork.</summary>
public sealed record GameBranding
{
    /// <summary>A local, uncropped wordmark, preferably on a transparent background.</summary>
    public ImageRef? Logo { get; init; }

    /// <summary>Local wide artwork without lettering, when distinct from the cover.</summary>
    public ImageRef? Backdrop { get; init; }

    /// <summary>Optional <see cref="GameLettering"/> hint when no logo can be drawn.</summary>
    public string? Lettering { get; init; }
}

/// <summary>One game as both the setup surface and the home screen read it. Flat fields are the
/// plain-text truth; <see cref="Instances"/> and the install state are the same facts the GUI
/// renders. A game that genuinely has no instance model returns an empty list and says so through
/// <see cref="Capabilities"/>.</summary>
public sealed record GameStatus(
    string Id,
    string DisplayName,
    bool Ready,
    string Summary,
    IReadOnlyList<ReadinessStep> Steps,
    string? Next = null)
{
    /// <summary>Every instance the game owns, in stable display order. The platform never infers
    /// an instance from a path or a process; the game returns exactly what it owns.</summary>
    public IReadOnlyList<LauncherInstanceView> Instances { get; init; } = [];

    /// <summary>The canonical local workspace targets, including profiles and global targets a
    /// game has no platform instances for. A game that omits this list is projected from
    /// <see cref="Instances"/> by the platform for compatibility.</summary>
    public IReadOnlyList<GameTarget> Targets { get; init; } = [];

    /// <summary>The instance the game would launch by default, or null when none is selected.</summary>
    public string? SelectedInstanceId { get; init; }

    /// <summary>The account binding the game would launch with, when it participates in the shared
    /// account broker; null means the game does not use the shared account selection.</summary>
    public string? SelectedAccountId { get; init; }

    /// <summary>What this game actually contributes to a surface. Defaults to none so a game that
    /// forgets to declare capabilities never gets fake instance or account affordances.</summary>
    public GameCapabilities Capabilities { get; init; } = new();

    /// <summary>A stable install state, or <see cref="LauncherGameInstallState.Unknown"/>.</summary>
    public string InstallState { get; init; } = LauncherGameInstallState.Unknown;

    /// <summary>Short evidence for the install state, safe to show.</summary>
    public string? InstallDetail { get; init; }

    /// <summary>Structured local evidence for the state, or null when the module has none.</summary>
    public LauncherGameInstallEvidence? InstallEvidence { get; init; }

    /// <summary>The game's own local image, when it has one.</summary>
    public ImageRef? Image { get; init; }

    /// <summary>Optional title and scene artwork for surfaces with more than one image slot.</summary>
    public GameBranding? Branding { get; init; }

    /// <summary>The subject this game would act on by default, when it has one that is not an
    /// instance. A server-oriented game names its selected server here; an instance-oriented game
    /// keeps using <see cref="SelectedInstanceId"/>.</summary>
    public GameSubjectRef? SelectedSubject { get; init; }

    /// <summary>The typed account or offline-profile identity this game would act on. The legacy
    /// <see cref="SelectedAccountId"/> remains for account-only consumers.</summary>
    public LauncherIdentityView? SelectedIdentity { get; init; }

    /// <summary>The exact next command, when the game can name one. The legacy <see cref="Next"/>
    /// string remains for text surfaces and older scripts.</summary>
    public LauncherNextCommand? NextCommand { get; init; }

    /// <summary>Game-owned display facts that are not instances: account, engine, server status,
    /// branch, or anything else the game considers stable. A surface renders known keys and ignores
    /// the rest; it never parses them to make a launch decision.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The external store that currently owns the install, such as <c>steam</c>, or null
    /// when the launcher owns it or no store claims it.</summary>
    public string? OwningStore { get; init; }

    /// <summary>Where the contribution came from, one of <see cref="GameCardSources"/>, or null
    /// when unknown.</summary>
    public string? Source { get; init; }

    /// <summary>The contribution's game kind token, when the game distinguishes kinds.</summary>
    public string? Kind { get; init; }

    /// <summary>The game's external-store identity, when it has one that is not an account or an
    /// instance.</summary>
    public GameExternalIdentity? ExternalIdentity { get; init; }
}

/// <summary>A neutral subject reference a game publishes without pretending it is an instance.</summary>
public sealed record GameSubjectRef(string Kind, string Id, string? DisplayName = null);

/// <summary>One first-run step. <see cref="Command"/> is null for an informational step.</summary>
public sealed record ReadinessStep(string Label, bool Done, string? Command);

/// <summary>The no-op attachment an older registry returns when it cannot expose a lifecycle
/// handle. It keeps the game registered for the whole module generation.</summary>
public sealed class NullPluginAttachment : IPluginAttachment
{
    /// <summary>The shared no-op handle.</summary>
    public static readonly NullPluginAttachment Instance = new();

    private NullPluginAttachment()
    {
    }

    /// <summary>Always false: the contribution never hides.</summary>
    public bool IsSuspended => false;

    /// <summary>No-op.</summary>
    public void Suspend()
    {
    }

    /// <summary>No-op.</summary>
    public void Resume()
    {
    }

    /// <summary>No-op: a generation-owned registration is not removed here.</summary>
    public void Dispose()
    {
    }
}
