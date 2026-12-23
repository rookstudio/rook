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
}
