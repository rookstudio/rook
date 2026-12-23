using System.Collections.Generic;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Composition;

/// <summary>Trusted desktop companions compiled into the shell through a sibling build import.
/// The roster is empty when the trusted module checkout is absent or does not target Linux.</summary>
public static partial class BundledDesktopSurfaces
{
    /// <summary>Creates one instance of every trusted bundled desktop surface.</summary>
    public static IReadOnlyList<IDesktopSurface> Create()
    {
        var surfaces = new List<IDesktopSurface>();
        RegisterBundled(surfaces);
        return surfaces;
    }

    static partial void RegisterBundled(List<IDesktopSurface> surfaces);
}
