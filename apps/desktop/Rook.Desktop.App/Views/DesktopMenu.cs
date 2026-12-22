using System.Windows.Input;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

internal static class DesktopMenu
{
    internal static void Show(ContextMenu menu, Control target, bool pointer = false, Control? highlight = null)
    {
        var origin = highlight ?? target;
        menu.Placement = pointer ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedRight;
        menu.VerticalOffset = pointer ? 0 : 6;
        menu.Classes.Set("motion", TopLevel.GetTopLevel(target)?.Classes.Contains("motion") == true);
        if (TopLevel.GetTopLevel(target) is MainWindow window)
            window.TrackMenu(menu, target);
        origin.Classes.Add("menuOpen");
        var restore = false;
        menu.AddHandler(InputElement.KeyDownEvent, (_, key) => restore = key.Key == Key.Escape, RoutingStrategies.Tunnel);
        menu.Closed += (_, _) =>
        {
            origin.Classes.Remove("menuOpen");
            if (!restore) return;
            var focus = target is Panel ? target.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyEnabled) : target;
            focus?.Focus(NavigationMethod.Directional);
        };
        menu.Open(target);
    }

    internal static MenuItem Group(string title, GlyphKind icon) =>
        new() { Header = title, Icon = new Glyph { Kind = icon } };

    internal static MenuItem Item(string title, ICommand command, GlyphKind? icon, string? shortcut = null)
    {
        var item = icon is { } glyph ? Group(title, glyph) : new MenuItem { Header = title };
        item.Command = command;
        if (shortcut != null)
        {
            var keys = new TextBlock { Text = shortcut, Classes = { "keycap" } };
            DockPanel.SetDock(keys, Dock.Right);
            item.Header = new DockPanel { Children = { keys, new TextBlock { Text = title } } };
            AutomationProperties.SetName(item, title);
        }
        return item;
    }

    internal static MenuItem Item(string title, Action run, GlyphKind? kind = null, bool? selected = null)
    {
        var item = Item(title, new RelayCommand(run), kind);
        if (selected is not { } check) return item;
        item.ToggleType = MenuItemToggleType.CheckBox;
        item.IsChecked = check;
        // Command checks and submenu chevrons share the trailing slot, never the icon gutter.
        item.TemplateApplied += static (_, args) =>
        {
            if (args.NameScope.Find<ContentControl>("PART_ToggleIconPresenter") is { } mark)
            {
                Grid.SetColumn(mark, 4);
                mark.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
                mark.Margin = default;
            }
        };
        return item;
    }

    internal static MenuItem Label(string text) => new()
    {
        IsEnabled = false, Classes = { "section" },
        Header = new TextBlock { Text = text, Classes = { "kicker" } },
    };
}
