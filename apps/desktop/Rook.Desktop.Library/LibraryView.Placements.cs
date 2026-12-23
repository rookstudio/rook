using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Re.Product;

namespace Rook.Desktop.Library;

public partial class LibraryView
{
    /// <summary>Sidebar placements owned by the library, with the shell's default keys, order and visibility.</summary>
    public static IReadOnlyList<SurfaceMount> Mounts { get; } =
    [
        new("LibraryLink", SurfaceSlots.Sidebar) { Title = "Library", Order = 200 },
        new("FavoriteLink", SurfaceSlots.Sidebar) { Title = "Favorites", Order = 220, HiddenByDefault = true },
        new("RecentLink", SurfaceSlots.Sidebar) { Title = "Recently played", Order = 240, HiddenByDefault = true },
        new("PinnedGroup", SurfaceSlots.Group) { Title = "Pinned", Order = 500 },
        new("CollectionGroup", SurfaceSlots.Group) { Title = "Collections", Order = 600 },
    ];

    /// <summary>Shell navigation context supplied by the host before placements are built.</summary>
    public ILibraryNavigation? Navigation { get; set; }

    /// <inheritdoc />
    public Control? CreatePlacement(SurfaceMount mount)
    {
        if (mount.Slot is not (SurfaceSlots.Sidebar or SurfaceSlots.Group))
            return null;
        return Resources[mount.Id] is IDataTemplate template ? template.Build(Navigation) : null;
    }

    private void ToggleSection(object? sender, RoutedEventArgs e) =>
        Model.ToggleSection(sender is Button { Tag: "pins" });

    private void ConfigurePinsClick(object? sender, RoutedEventArgs e) => ConfigurePins((Control)sender!);

    private void ChooseCollection(object? sender, RoutedEventArgs e) => CollectionsMenu((Control)sender!);

    private void PinnedGames(object? sender, RoutedEventArgs e) => PinnedMenu((Control)sender!);

    private void NewCollection(object? sender, RoutedEventArgs e) => ShowCollectionEditor((Control)sender!);

    private void CollectionMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control { DataContext: LibraryCollection collection } target)
        {
            ShowCollectionMenu(target, collection.Name, e.TryGetPosition(target, out _));
            e.Handled = true;
        }
    }

    private void PinMenu(object? sender, ContextRequestedEventArgs e) => GameMenu(sender, e);
}
