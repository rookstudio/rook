using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Respect.Avalonia.UI;

namespace Rook.Desktop.Sdk;

/// <summary>Shared context-menu construction for library, shell and game surfaces.</summary>
public static class DesktopMenu
{
    private static readonly ConditionalWeakTable<TopLevel, MenuTracker> Trackers = new();

    /// <summary>Opens a menu anchored to a target and marks it while open. Repeated left clicks on the
    /// trigger close their open menu instead of reopening it.</summary>
    public static void Show(ContextMenu menu, Control target, bool pointer = false, Control? highlight = null,
        PlacementMode placement = PlacementMode.BottomEdgeAlignedRight) =>
        TryShow(menu, target, pointer, highlight, placement);

    /// <summary>Tries to open a menu anchored to a target and marks it while open. Returns false when a
    /// repeated left click closed the trigger's open menu.</summary>
    public static bool TryShow(ContextMenu menu, Control target, bool pointer = false, Control? highlight = null,
        PlacementMode placement = PlacementMode.BottomEdgeAlignedRight)
    {
        var topLevel = TopLevel.GetTopLevel(target);
        var tracker = topLevel == null ? null : Trackers.GetValue(topLevel, static root => new MenuTracker(root));
        if (tracker != null && !tracker.TryOpen(target, pointer))
            return false;
        var origin = highlight ?? target;
        menu.Placement = pointer ? PlacementMode.Pointer : placement;
        menu.VerticalOffset = pointer ? 0 : placement == PlacementMode.TopEdgeAlignedLeft ? -10 : 6;
        menu.Classes.Set("motion", topLevel?.Classes.Contains("motion") == true);
        if (topLevel is IMenuHost host)
            host.TrackMenu(menu, target);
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
        if (menu.IsOpen) tracker?.Track(menu, target);
        return true;
    }

    /// <summary>Creates a menu group heading with a glyph.</summary>
    public static MenuItem Group(string title, GlyphKind icon) =>
        new() { Header = title, Icon = new Glyph { Kind = icon } };

    /// <summary>Creates a menu item bound to an existing command.</summary>
    public static MenuItem Item(string title, ICommand command, GlyphKind? icon, string? shortcut = null)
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

    /// <summary>Creates a menu item that runs an action, optionally as a checkable toggle.</summary>
    public static MenuItem Item(string title, Action run, GlyphKind? kind = null, bool? selected = null)
    {
        var item = Item(title, new ActionCommand(run), kind);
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

    /// <summary>Creates a disabled section caption.</summary>
    public static MenuItem Label(string text) => new()
    {
        IsEnabled = false, Classes = { "section" },
        Header = new TextBlock { Text = text, Classes = { "kicker" } },
    };

    private sealed class MenuTracker
    {
        private readonly TopLevel _root;
        private Control? _pressedTarget;
        private ContextMenu? _menu;
        private Control? _target;

        public MenuTracker(TopLevel root)
        {
            _root = root;
            root.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        }

        public bool TryOpen(Control target, bool pointer)
        {
            var toggle = !pointer && ReferenceEquals(_pressedTarget ?? _target, target);
            _pressedTarget = null;
            if (_menu is { IsOpen: true } previous)
                previous.Close();
            return !toggle;
        }

        public void Track(ContextMenu menu, Control target)
        {
            // Tunnel handlers run in reverse registration order. Subscribe after Open so the
            // press is observed before the toolkit dismisses this menu on the same window.
            _root.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            _menu = menu;
            _target = target;
            menu.Closed += OnMenuClosed;
        }

        private void OnMenuClosed(object? sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu menu) return;
            menu.Closed -= OnMenuClosed;
            if (!ReferenceEquals(_menu, menu)) return;
            _root.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
            _menu = null;
            _target = null;
        }

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            // Light-dismiss passes the same press through its overlay, so Source need not be
            // the button. Compare the actual trigger in TryOpen, before the release bubbles.
            _pressedTarget = e.GetCurrentPoint(null).Properties.IsLeftButtonPressed ? _target : null;
        }

        private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            _pressedTarget = null;
        }
    }

    private sealed class ActionCommand(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }
}
