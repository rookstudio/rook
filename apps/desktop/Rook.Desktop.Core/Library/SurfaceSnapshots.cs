using Re.Product;
using Re.Vocab.Core;

namespace Rook.Desktop.Core.Library;

// Transport rehydrates collection-valued records. Reference changes here are a signal
// to replace a mounted screen, so compare the ordered payload, not the list objects.
internal static class SurfaceSnapshots
{
    internal static IReadOnlyList<ModuleSurface> Reuse(IReadOnlyList<ModuleSurface> previous, IReadOnlyList<ModuleSurface> next)
    {
        if (ReferenceEquals(previous, next) || previous.Count == 0) return next;
        ModuleSurface[]? merged = null;
        var unchanged = previous.Count == next.Count;
        for (var i = 0; i < next.Count; i++)
        {
            var item = next[i];
            var old = i < previous.Count && previous[i].Id == item.Id ? previous[i]
                : previous.FirstOrDefault(s => s.Id == item.Id);
            if (old is null || !SameSurface(old, item))
            {
                unchanged = false;
                continue;
            }
            if (unchanged && !ReferenceEquals(old, previous[i])) unchanged = false;
            if (ReferenceEquals(item, old)) continue;
            merged ??= next.ToArray();
            merged[i] = old;
        }
        return unchanged ? previous : merged ?? next;
    }

    private static bool SameSurface(ModuleSurface a, ModuleSurface b) => ReferenceEquals(a, b)
        || a.Version == b.Version && a.Title == b.Title && Same(a.Mounts, b.Mounts)
        && Same(a.Sections, b.Sections, static (x, y) => x.Id == y.Id && x.Title == y.Title
            && Same(x.Items, y.Items, SameItem)) && SameCatalog(a.Catalog, b.Catalog);

    private static bool SameItem(SurfaceItem a, SurfaceItem b) => ReferenceEquals(a, b)
        || a.Id == b.Id && a.Title == b.Title && a.Subtitle == b.Subtitle && a.GameId == b.GameId
        && a.TargetId == b.TargetId && a.RelatedItemId == b.RelatedItemId && a.Package == b.Package
        && (ReferenceEquals(a.Form, b.Form) || a.Form is { } x && b.Form is { } y
            && x.Revision == y.Revision && x.Submit == y.Submit && Same(x.Effects, y.Effects)
            && Same(x.Fields, y.Fields, SameField));

    private static bool SameField(SettingField x, SettingField y) => x.Name == y.Name && x.Label == y.Label
        && x.Type == y.Type && x.Default == y.Default && x.ReadOnly == y.ReadOnly && Same(x.Choices, y.Choices);

    private static bool SameCatalog(SurfaceCatalog? a, SurfaceCatalog? b) => ReferenceEquals(a, b)
        || a is not null && b is not null
        && Same(a.Games, b.Games, static (x, y) => x.Id == y.Id && x.GameId == y.GameId && x.Title == y.Title
            && x.Hidden == y.Hidden && x.Favorite == y.Favorite && x.Image == y.Image && x.Branding == y.Branding
            && Same(x.Aliases, y.Aliases))
        && Same(a.Collections, b.Collections, static (x, y) => x.Name == y.Name && Same(x.Members, y.Members));

    private static bool Same<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b, Func<T, T, bool>? equals = null)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!(equals?.Invoke(a[i], b[i]) ?? EqualityComparer<T>.Default.Equals(a[i], b[i]))) return false;
        return true;
    }
}
