using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Respect.Avalonia.UI;
using Rook.Desktop.Sdk;
using static Rook.Desktop.Sdk.DesktopMenu;

namespace Rook.Desktop.Library;

public partial class LibraryView
{

    private void SortMenu(object? sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        void Add(string label, string sort, GlyphKind icon) => menu.Items.Add(Item(label,
            () => Model.SetSort(sort, Model.Sort == sort ? Model.Descending : sort != "name"), icon, Model.Sort == sort));
        menu.Items.Add(Label("SORT BY"));
        Add("Recent", "recent", GlyphKind.Clock);
        Add("Name", "name", GlyphKind.Library);
        Add("Play time", "time", GlyphKind.Timer);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Ascending", () => Model.SetSort(Model.Sort, false), GlyphKind.Sort, Model.Ascending));
        menu.Items.Add(Item("Descending", () => Model.SetSort(Model.Sort, true), GlyphKind.Sort, Model.Descending));
        Show(menu, (Control)sender!);
    }

    private void ViewMenu(object? sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Label("SPACING"));
        menu.Items.Add(Item("Compact spacing", Model.ToggleDensity, GlyphKind.List, Model.Dense));
        menu.Items.Add(Label("COVERS"));
        var captions = Item("Captions below covers", Model.ToggleCaptions, GlyphKind.Portrait, Model.CaptionsBelow);
        ToolTip.SetTip(captions, "Applies to grid and poster views.");
        menu.Items.Add(captions);
        var highlight = Item("Highlight recent games", Model.ToggleHighlight, GlyphKind.Shelf, Model.HighlightRecent);
        ToolTip.SetTip(highlight, "Groups the grid when sorted by most recent, without filters.");
        menu.Items.Add(highlight);
        Show(menu, (Control)sender!);
    }

    private void FiltersMenu(object? sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        void Add(string title, string filter, GlyphKind icon) => menu.Items.Add(Item(title,
            () => Model.SetFilter(filter), icon, Model.Filter == filter));
        var sources = Model.Sources.ToArray();
        if (sources.Length > 0)
        {
            var items = menu.Items;
            if (sources.Length > 3)
            {
                var group = Group(
                    Presentation.SourceLabel(Model.SourceFilter) ?? "All sources", GlyphKind.Store);
                menu.Items.Add(group);
                items = group.Items;
            }
            else
                menu.Items.Add(Label("SOURCE"));
            items.Add(Item("All sources", () => Model.SetSource(null), GlyphKind.Store, Model.SourceFilter is null));
            foreach (var source in sources)
            {
                var label = Presentation.SourceLabel(source) ?? source;
                var item = Item(label, () => Model.SetSource(source), selected:
                    string.Equals(Model.SourceFilter, source, StringComparison.OrdinalIgnoreCase));
                item.Icon = new Border
                {
                    Classes = { "sourceMark" },
                    Child = new TextBlock
                    {
                        Text = System.Globalization.StringInfo.GetNextTextElement(label).ToUpperInvariant(),
                        FontWeight = FontWeight.Bold,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    },
                };
                items.Add(item);
            }
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Label("STATUS"));
        Add("Any status", "all", GlyphKind.Filter);
        Add("Ready", "ready", GlyphKind.Check);
        Add("Setup needed", "setup", GlyphKind.Settings);
        Add("Module updates", "updates", GlyphKind.Download);
        Add("Module only", "modules", GlyphKind.Modules);
        if (Model.Filtered)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Clear filters", Model.ClearRefinements, GlyphKind.Close));
        }
        Show(menu, (Control)sender!);
    }

    private static MenuItem Folder(int index, string name, Action run, bool selected)
    {
        var item = Item(name, run, GlyphKind.Folder, selected);
        ((Glyph)item.Icon!).Classes.Add((index % 3) switch { 0 => "apricot", 1 => "iris", _ => "mint" });
        return item;
    }

    /// <summary>Opens the collection picker anchored to a header control.</summary>
    public void CollectionsMenu(Control target)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Label("COLLECTIONS"));
        var index = 0;
        foreach (var collection in Model.Collections)
            menu.Items.Add(Folder(index++, $"{collection.Name}   ·   {collection.Count}",
                () => Model.SelectScopeCommand.Execute(collection.Scope), collection.Selected));
        if (Model.Collections.Count > 0)
            menu.Items.Add(new Separator());
        menu.Items.Add(Item("New collection", () => ShowCollectionEditor(target), GlyphKind.Plus));
        if (Model.InCollection)
            menu.Items.Add(RemoveCollection(Model.Title));
        Show(menu, target);
    }

    private static MenuItem Shortcut(LibraryRowViewModel game, Action run)
    {
        var item = Item(game.DisplayName, run);
        item.Classes.Add("art");
        item.Icon = new GameArtwork { DataContext = game, CornerRadius = 7 };
        return item;
    }

    internal void PinnedMenu(Control target)
    {
        var menu = new ContextMenu();
        if (Model.HasPins)
        {
            menu.Items.Add(Label("PINNED GAMES"));
            foreach (var game in Model.Pins)
                menu.Items.Add(Shortcut(game, () => game.OpenCommand.Execute(null)));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Item("Configure pins", () => ConfigurePins(target), GlyphKind.Pin));
        Show(menu, target);
    }

    internal void ConfigurePins(Control target)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Label($"PINNED  ·  {Model.Pins.Count}"));
        foreach (var game in Model.Shortcuts)
            menu.Items.Add(Item(game.DisplayName, () => ChangePin(game), GlyphKind.Pin, game.IsPinned));
        if (menu.Items.Count == 1)
            menu.Items.Add(new MenuItem { Header = "No games to pin", IsEnabled = false });
        Show(menu, target);
    }

    /// <summary>Opens the collection context menu for a sidebar collection.</summary>
    public void ShowCollectionMenu(Control target, string name, bool pointer)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Label(name));
        menu.Items.Add(Item("Open collection", () => Model.SelectScopeCommand.Execute("collection:" + name), GlyphKind.Folder));
        menu.Items.Add(new Separator());
        menu.Items.Add(RemoveCollection(name));
        Show(menu, target, pointer);
    }

    private MenuItem RemoveCollection(string name)
    {
        var remove = Group("Remove collection", GlyphKind.Trash);
        remove.Classes.Add("danger");
        remove.Items.Add(Label(name));
        remove.Items.Add(Item("Remove, keep games", () => Model.DeleteCollection(name), GlyphKind.Trash));
        return remove;
    }

    internal void ShowCollectionEditor(Control anchor, LibraryRowViewModel? game = null)
    {
        var model = Model;
        model.CollectionName = string.Empty;
        var name = new TextBox { PlaceholderText = "Collection name", MaxLength = 48 };
        AutomationProperties.SetName(name, "Collection name");
        var warning = new TextBlock { Text = "This name is already in use.", IsVisible = false, Classes = { "caption" } };
        var create = new Button { Content = game is null ? "Create" : "Create and add", Classes = { "primary" }, IsEnabled = false };
        var editor = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Content = new StackPanel
            {
                Spacing = 12, Width = 260,
                Children =
                {
                    new TextBlock { Text = "New collection", FontWeight = FontWeight.SemiBold, FontSize = 16 },
                    new TextBlock
                    {
                        Text = game is null ? "Drag games here from your library." : $"First game: {game.DisplayName}",
                        Classes = { "caption" }, TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                    name, warning, create,
                },
            },
        };
        void Submit()
        {
            if (!model.CreateCollectionCommand.CanExecute(null))
                return;
            var title = model.CollectionName.Trim();
            editor.Hide();
            model.CreateCollectionCommand.Execute(null);
            if (game is not null)
                model.ToggleCollection(title, game.Key);
        }
        name.TextChanged += (_, _) =>
        {
            model.CollectionName = name.Text ?? string.Empty;
            warning.IsVisible = model.DuplicateName;
            create.IsEnabled = model.CreateCollectionCommand.CanExecute(null);
        };
        name.KeyDown += (_, key) =>
        {
            if (key.Key == Key.Enter)
            {
                key.Handled = true;
                Submit();
            }
        };
        create.Click += (_, _) => Submit();
        editor.Opened += (_, _) => name.Focus();
        editor.ShowAt(anchor);
    }

    internal void GameMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control target)
        {
            ShowGameMenu(target, e.TryGetPosition(target, out _));
            e.Handled = true;
        }
    }

    /// <summary>Opens the game context menu for a button in the shelf or pinned sidebar.</summary>
    public void ShowGameMenu(Control target, bool pointer)
    {
        if (target.DataContext is not LibraryRowViewModel row)
            return;
        var menu = new ContextMenu { Classes = { "game" } };
        var preview = new MenuItem
        {
            Header = row, HeaderTemplate = (IDataTemplate)Resources["GamePreview"]!, Classes = { "preview" },
            Command = row.OpenCommand,
        };
        AutomationProperties.SetName(preview, row.CanOpen ? $"Open {row.DisplayName}" : row.DisplayName);
        menu.Items.Add(preview);
        if ((!row.CanOpen || row.HasUpdate) && TopLevel.GetTopLevel(target)?.DataContext is ILibraryNavigation shell)
            menu.Items.Add(Item("Manage modules", () => shell.ManageModulesCommand.Execute(null), GlyphKind.Modules));
        var favorite = Item(row.IsFavorite ? "Remove from favorites" : "Add to favorites",
            () => ChangeFavorite(row), row.IsFavorite ? GlyphKind.StarFilled : GlyphKind.Star);
        favorite.Classes.Set("emphasis", row.IsFavorite);
        menu.Items.Add(favorite);
        if (row.CanOpen)
            menu.Items.Add(Item(row.IsPinned ? "Unpin from sidebar" : "Pin to sidebar", () => ChangePin(row),
                row.IsPinned ? GlyphKind.Unpin : GlyphKind.Pin));
        if (row.CanOpen
            && (row.Card?.GameId ?? row.NavigationId) is { Length: > 0 } gameId
            && TopLevel.GetTopLevel(target) is IGameMenuHost menuHost)
        {
            foreach (var entry in menuHost.GameMenuEntries(gameId))
                menu.Items.Add(Item(entry.Label, entry.Open, entry.Icon));
        }
        menu.Items.Add(new Separator());
        var items = menu.Items;
        if (Model.Collections.Count > 4)
        {
            var group = Group("Collections", GlyphKind.Folder);
            menu.Items.Add(group);
            items = group.Items;
        }
        else if (Model.Collections.Count > 0)
            menu.Items.Add(Label("COLLECTIONS"));
        var index = 0;
        foreach (var collection in Model.Collections)
            items.Add(Folder(index++, collection.Name, () => ChangeCollection(row, collection.Name),
                Model.Contains(collection.Name, row.Key)));
        menu.Items.Add(Item("New collection", () => ShowCollectionEditor(target, row), GlyphKind.Plus));
        var highlight = target is Button
            ? target.GetVisualAncestors().OfType<Panel>().FirstOrDefault(p => p.Classes.Contains("tile") || p.Classes.Contains("row"))
            : null;
        Show(menu, target, pointer, highlight);
    }
}
