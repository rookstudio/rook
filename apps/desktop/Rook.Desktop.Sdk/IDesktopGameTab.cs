using Avalonia.Controls;
using Re.Product;

namespace Rook.Desktop.Sdk;

/// <summary>Optional presentation for an existing game-tab mount. The shell supplies the
/// selected target, not the game's launch default. Return null to use the standard item view.</summary>
public interface IDesktopGameTab : IDesktopSurface
{
    /// <summary>Optional read-only exchange to start when this tab becomes available
    /// for the selected target. Only the first matching request consumes the result.
    /// The host never plans or grants effects for speculative reads.</summary>
    string? InitialReadAction => null;

    /// <summary>Create a target-scoped view. Only call effectful exchanges in response to an
    /// explicit user action: bundled tabs can apply ordinary writes and network requests directly.
    /// A change of instance invalidates the exchange callback.</summary>
    Control? CreateGameTab(DesktopSurfaceContext context, SurfaceMount mount, string gameId, string targetId);
}
