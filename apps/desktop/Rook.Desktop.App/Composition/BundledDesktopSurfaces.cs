using System.Collections.Generic;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Composition;

/// <summary>Trusted desktop companions compiled into the shell through sibling build imports.
/// The roster is empty when a trusted sibling checkout is absent or has no matching companion.</summary>
public static partial class BundledDesktopSurfaces
{
    /// <summary>Creates one instance of every trusted bundled desktop surface.</summary>
    public static IReadOnlyList<IDesktopSurface> Create()
    {
        var surfaces = new List<IDesktopSurface>();
        RegisterProton(surfaces);
        RegisterSharing(surfaces);
        RegisterNetplay(surfaces);
        RegisterGames(surfaces);
        return surfaces;
    }

    static partial void RegisterProton(List<IDesktopSurface> surfaces);

    static partial void RegisterSharing(List<IDesktopSurface> surfaces);

    static partial void RegisterNetplay(List<IDesktopSurface> surfaces);

    static partial void RegisterGames(List<IDesktopSurface> surfaces);
}
