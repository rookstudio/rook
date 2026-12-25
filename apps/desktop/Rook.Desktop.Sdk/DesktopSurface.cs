using Avalonia.Controls;
using Re.Product;

namespace Rook.Desktop.Sdk;

/// <summary>A trusted presentation of an existing module route, not another navigation entry.</summary>
public interface IDesktopSurface
{
    /// <summary>Qualified id of the surface this presentation owns.</summary>
    string SurfaceId { get; }

    /// <summary>Return false to use the data view, for example with an older provider.</summary>
    bool CanRender(ModuleSurface surface) => true;

    /// <summary>Create the content for this snapshot. The host disposes disposable views on removal.</summary>
    Control CreateView(DesktopSurfaceContext context);
}

/// <summary>One snapshot and host actions scoped to it. RequestInstall and RequestRemove take
/// only an item id and open host review for that exact live item; the presentation cannot supply
/// a recipe or grant consent. RequestRemove is null when the host does not provide removal.</summary>
public sealed record DesktopSurfaceContext(
    ModuleSurface Surface,
    Action<string> RequestInstall,
    Action Refresh,
    Action Back,
    bool CanGoBack)
{
    /// <summary>Opens host review for removing one installed, removable item.</summary>
    public Action<string>? RequestRemove { get; init; }

    /// <summary>Opens the generic surface form or read-only details for one live item id,
    /// scoped to the surface snapshot this context belongs to.</summary>
    public Action<string>? RequestForm { get; init; }

    /// <summary>Runs one declared surface exchange scoped to this live surface snapshot. The host
    /// plans the request, requires reviewed consent for any declared effect before calling the
    /// provider, and returns the short-lived direct result. User cancellation throws
    /// <see cref="OperationCanceledException"/>; refusals throw a typed API exception whose safe
    /// code and message may be shown to the user. Null when the host exposes no exchange API.</summary>
    public Func<SurfaceExchangeRequest, CancellationToken, Task<SurfaceExchangeResult>>? ExchangeAsync { get; init; }

    /// <summary>Opens the game workspace for one live item in this snapshot that carries a
    /// canonical game id. Null when the host provides no navigation.</summary>
    public Action<string>? OpenGame { get; init; }

    /// <summary>Opens the game workspace for one live item and selects the supplied local target
    /// in desktop session state when it exists; navigation never persists target selection. Null
    /// target behaves like <see cref="OpenGame"/>.</summary>
    public Action<string, string?>? OpenGameAtTarget { get; init; }

    /// <summary>Opens the installed modules surface through normal navigation.</summary>
    public Action? OpenModules { get; init; }

    /// <summary>Opens the Library surface through normal navigation.</summary>
    public Action? OpenLibrary { get; init; }

    /// <summary>Trusted optional profile exchange bound to the live sharing surface, or null when
    /// unavailable or disabled. Never supplied to separately installed third-party views.</summary>
    public IDesktopProfileExchange? Profiles { get; init; }

    /// <summary>Host-owned review overlay for trusted module-authored previews and consent content
    /// that must stay below host consent/prompt dialogs. Null for third-party views.</summary>
    public IDesktopReviewHost? ReviewHost { get; init; }

    /// <summary>Awaitable refresh of the active route's data, when the host provides one.
    /// Unlike <see cref="Refresh"/> it can be awaited so module activity stays tracked while the
    /// route snapshot reloads, including when the host replaces the native view afterwards.</summary>
    public Func<Task>? RefreshAsync { get; init; }
}

/// <summary>Optional sidebar badge and activity published by a native surface view or its data
/// context. The host mirrors <see cref="Badge"/> and <see cref="IsBusy"/> onto that surface's
/// existing navigation links only while the surface is the active route with a live native view,
/// and releases the source when the route becomes inactive, the view detaches or the view is
/// replaced. Raise <see cref="Changed"/> whenever either value changes.</summary>
public interface IDesktopNavigationStatus
{
    /// <summary>Short badge text or Avalonia content, or null when no badge should be shown.</summary>
    object? Badge { get; }

    /// <summary>Whether activity is in flight for this surface.</summary>
    bool IsBusy { get; }

    /// <summary>Raised when <see cref="Badge"/> or <see cref="IsBusy"/> changes.</summary>
    event EventHandler? Changed;
}

/// <summary>One owned profile offered to a trusted companion for an explicit host-side attach.
/// Id is opaque and stable only for the live sharing state.</summary>
public sealed record DesktopProfileOption(string Id, string Name);

/// <summary>Trusted profile exchange owned by the Sharing desktop companion. It previews and
/// requires explicit consent before any import, and exports only an explicitly selected owned
/// profile when the user asks to attach it.</summary>
public interface IDesktopProfileExchange
{
    /// <summary>Owned profiles available for one game id.</summary>
    IReadOnlyList<DesktopProfileOption> Profiles(string gameId);

    /// <summary>Previews one incoming portable profile code and requires explicit user consent
    /// before any write or import. Returns false when the user declines or cancels; nothing is
    /// written before true.</summary>
    Task<bool> ReceiveAsync(string code, string gameId, CancellationToken ct);

    /// <summary>Exports one selected owned profile to a portable profile code.</summary>
    Task<string> ExportAsync(string profileId, CancellationToken ct);
}

/// <summary>Trusted build-time hook implemented by the bundled Sharing desktop companion. The
/// host binds it to the live sharing surface snapshot even when that screen is not mounted.</summary>
public interface IDesktopProfileExchangeFactory
{
    /// <summary>Creates the profile exchange over the supplied live sharing surface context.</summary>
    IDesktopProfileExchange CreateProfileExchange(DesktopSurfaceContext context);
}

/// <summary>Host-owned overlay hosting module-authored review content such as a pending profile
/// import. The overlay sits above the active route and below host consent/prompt dialogs; the
/// caller retains ownership of the control and decides its own confirmation result.</summary>
public interface IDesktopReviewHost
{
    /// <summary>Shows <paramref name="content"/> until <paramref name="decision"/> completes or
    /// <paramref name="ct"/> cancels. Returns the decision, or false on cancellation. Must be
    /// invoked on the UI thread.</summary>
    Task<bool> ShowReviewAsync(Control content, Task<bool> decision, CancellationToken ct = default);
}
