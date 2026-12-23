using Re.Product;

namespace Rook.Desktop.Core.Navigation;

/// <summary>Classifies module-supplied surfaces for the shell. Version 1 surfaces without a
/// catalog are ordinary navigable screens; the first version 1 surface with a catalog drives the
/// existing Library and Play screens. Unsupported versions and blank ids are skipped without
/// throwing so old preferences and removed modules always have a safe fallback.</summary>
public static class SurfaceRouting
{
    /// <summary>The only module surface contract version this desktop can render.</summary>
    public const int SupportedVersion = 1;

    /// <summary>Returns version 1 ordinary surfaces in host order with duplicate ids skipped.</summary>
    public static IReadOnlyList<ModuleSurface> Screens(IReadOnlyList<ModuleSurface>? surfaces)
    {
        if (surfaces is null || surfaces.Count == 0)
            return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var screens = new List<ModuleSurface>();
        foreach (var surface in surfaces)
        {
            if (!IsScreen(surface) || !seen.Add(surface!.Id))
                continue;
            screens.Add(surface);
        }
        return screens;
    }

    /// <summary>Finds the first supported version 1 ordinary surface with this id.</summary>
    public static ModuleSurface? FindScreen(IReadOnlyList<ModuleSurface>? surfaces, string? surfaceId)
    {
        if (surfaces is null || string.IsNullOrWhiteSpace(surfaceId))
            return null;
        foreach (var surface in surfaces)
        {
            if (IsScreen(surface) && string.Equals(surface!.Id, surfaceId, StringComparison.Ordinal))
                return surface;
        }
        return null;
    }

    /// <summary>Returns the first version 1 surface carrying a catalog. A present empty catalog is
    /// still authoritative; absence means no module-supplied catalog.</summary>
    public static ModuleSurface? Catalog(IReadOnlyList<ModuleSurface>? surfaces)
    {
        if (surfaces is null)
            return null;
        foreach (var surface in surfaces)
        {
            if (IsCatalog(surface))
                return surface;
        }
        return null;
    }

    /// <summary>Finds any surface entry with this id regardless of version or role, used only to
    /// distinguish a removed surface from an unsupported or catalog-only surface.</summary>
    public static ModuleSurface? FindAny(IReadOnlyList<ModuleSurface>? surfaces, string? surfaceId)
    {
        if (surfaces is null || string.IsNullOrWhiteSpace(surfaceId))
            return null;
        foreach (var surface in surfaces)
        {
            if (surface is not null && string.Equals(surface.Id, surfaceId, StringComparison.Ordinal))
                return surface;
        }
        return null;
    }

    /// <summary>Whether this entry is a supported version 1 surface with a usable id.</summary>
    public static bool IsSupported(ModuleSurface? surface) =>
        surface is not null
        && !string.IsNullOrWhiteSpace(surface.Id)
        && surface.Version == SupportedVersion;

    /// <summary>Whether this entry is a supported ordinary navigable screen.</summary>
    public static bool IsScreen(ModuleSurface? surface) =>
        IsSupported(surface) && surface!.Catalog is null;

    /// <summary>Whether this entry supplies the Library/Play catalog.</summary>
    public static bool IsCatalog(ModuleSurface? surface) =>
        IsSupported(surface) && surface!.Catalog is not null;
}
