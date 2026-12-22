using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Input;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Controller-first library view. All input methods use the same selection and launch actions.</summary>
public partial class PlayView : UserControl
{
    private PlayScreenViewModel? _model;
    private PlayScreenViewModel Model => _model!;
    private ShellWindowViewModel Shell => (ShellWindowViewModel)DataContext!;
    private GameArtwork? _scene;
    private bool _rebuilding;
    private double _pitch;
    private Point? _press;
    private double _start;
    private bool _dragging;
    internal event Action? CouchRequested;
    internal event Action? RailRequested;

    /// <summary>Loads the stage and connects the virtualized strip.</summary>
    public PlayView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_model is not null)
            {
                _model.ShelfChanged -= Rebuild;
                _model.SelectionChanged -= ShowSelection;
            }
            _model = (DataContext as ShellWindowViewModel)?.Play;
            Stage.DataContext = _model;
            if (_model is null) return;
            _model.ShelfChanged += Rebuild;
            _model.SelectionChanged += ShowSelection;
            Rebuild();
            if (Model.Tiles.Length != 0) ShowSelection();
        };
        SizeChanged += (_, _) => Resize();
        Strip.SelectionChanged += (_, _) =>
        {
            if (!_rebuilding && Strip.SelectedIndex >= 0 && Strip.SelectedIndex != Model.Index)
                Model.Choose(Strip.SelectedIndex);
        };
        Query.TextChanged += (_, _) =>
        {
            if (Model.Searching) Model.Search(Query.Text ?? string.Empty);
        };
        Strip.AddHandler(PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel);
        Strip.AddHandler(PointerPressedEvent, BeginSwipe, RoutingStrategies.Tunnel);
        Strip.AddHandler(PointerMovedEvent, Swipe, RoutingStrategies.Tunnel);
        Strip.AddHandler(PointerReleasedEvent, EndSwipe, RoutingStrategies.Tunnel);
        Strip.PointerCaptureLost += (_, _) => _press = null;
        Strip.ContextRequested += (_, e) => { ShowActions(); e.Handled = true; };
    }

    internal void SetCouch(bool couch)
    {
        ExitCouch.IsVisible = couch;
        Resize();
        FocusSelection();
    }

    private void Resize()
    {
        var (w, h) = (Bounds.Width, Bounds.Height);
        if (w <= 0 || h <= 0) return;
        var tv = ExitCouch.IsVisible;
        var inset = Math.Round(Math.Clamp(w * (tv ? .056 : .051), 22, 120));
        var tile = Math.Round(tv ? Math.Clamp(Math.Min(w * .106, h * .156), 86, 240) : Math.Clamp(Math.Min(w * .101, h * .142), 74, 194));
        var gap = Math.Round(Math.Clamp(w * .0125, 14, 28) / 2);
        var action = Math.Round(tv ? Math.Clamp(h * .08, 58, 110) : Math.Clamp(h * .0735, 52, 90));
        var hints = Math.Clamp(w * .0112, 12, 22);
        _pitch = tile + 2 * gap;
        Resources["TileSize"] = tile;
        Resources["TileGap"] = new Thickness(gap, 0);
        Resources["TileRadius"] = new CornerRadius(tile * .16);
        Resources["RingRadius"] = new CornerRadius(tile * .16 + 5);
        Resources["TabSize"] = Math.Clamp(w * .0142, 15, 26);
        Resources["TopSize"] = Math.Clamp(h * .052, 38, 64);
        Resources["ActionSize"] = action;
        Resources["HintSize"] = hints;
        Resources["CapSize"] = Math.Round(hints * 1.55);
        TopBar.Margin = new Thickness(inset, Math.Clamp(h * .036, 15, 60), inset, 0);
        Tabs.Spacing = Math.Clamp(w * .026, 18, 58);
        Strip.Height = tile * 1.32 + 24;
        Strip.Padding = new Thickness(inset - gap, 0);
        HeroBox.Margin = new Thickness(inset, 0, inset, Math.Clamp(h * .056, 16, 95));
        Facts.ColumnSpacing = Math.Clamp(w * .0135, 12, 30);
        Facts.Margin = new Thickness(0, Math.Clamp(h * .0265, 16, 42), 0, Math.Clamp(h * .038, 21, 62));
        Facts.SetValue(TextBlock.FontSizeProperty, Math.Clamp(w * .0137, 14, 25));
        Actions.Spacing = action * .23;
        Launch.Width = action * 3.95;
        Launch.FontSize = action * .34;
        Options.FontSize = action * .28;
        Hints.Margin = new Thickness(inset, 0);
        Hints.Height = Math.Clamp(h * .06, 36, 90);
        GameHints.Spacing = Hints.Spacing = hints * 2;
        ResizeTitle();
        Reveal();
    }

    private void ResizeTitle()
    {
        var size = Math.Clamp(Math.Min(Bounds.Width * .075, Bounds.Height * .12), 38, 174);
        GameTitle.FontSize = _model?.Current?.DisplayName.Length > 18 ? size * .62 : size;
        GameTitle.LetterSpacing = -GameTitle.FontSize * .05;
        GameTitle.MaxWidth = Bounds.Width * .74;
    }

    private void Rebuild()
    {
        _rebuilding = true;
        Strip.ItemsSource = Model.Tiles;
        _rebuilding = false;
        Tabs.Children.Clear();
        Query.IsVisible = CloseSearch.IsVisible = Model.Searching;
        Tabs.IsVisible = SearchButton.IsVisible = !Model.Searching;
        if (Model.Groups.Count == 0)
        {
            Scene.Children.Clear();
            _scene = null;
            Query.Clear();
            return;
        }
        if (Model.Searching) return;
        foreach (var group in Model.Groups.Where(g => g.Direct))
        {
            var tab = Tab(group.Name, group == Model.Group);
            tab.Click += (_, _) => Select(group);
        }
        var more = Tab(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children =
            {
                new TextBlock { Text = Model.Group.Direct ? "More" : Model.Group.Name, MaxWidth = 165, TextTrimming = TextTrimming.CharacterEllipsis },
                new Glyph { Kind = GlyphKind.ChevronDown },
            },
        }, !Model.Group.Direct);
        ToolTip.SetTip(more, "All collections");
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            foreach (var group in Model.Groups)
                menu.Items.Add(DesktopMenu.Item(group.Name, () => Select(group), group.Icon, group == Model.Group));
            DesktopMenu.Show(menu, more);
        };

        Button Tab(object content, bool chosen)
        {
            var button = new Button { Content = content, Classes = { "tab" } };
            button.Classes.Set("chosen", chosen);
            Tabs.Children.Add(button);
            return button;
        }
    }

    private void Select(PlayGroup group)
    {
        if (!Model.Groups.Contains(group)) return;
        Model.SelectGroup(group);
        FocusSelection();
    }

    private void ShowSelection()
    {
        Strip.SelectedIndex = Model.Index;
        GameHints.IsVisible = Model.Index != Model.Tiles.Length - 1;
        ResizeTitle();
        Reveal();
        if (Model.Current is not { } game)
        {
            Scene.Children.Clear();
            _scene = null;
            return;
        }
        if (_scene?.DataContext is LibraryRowViewModel old && old.Key == game.Key && old.Artwork == game.Artwork) return;
        // Keep the last decoded frame until the new artwork is ready. Dropping an in-flight
        // image detaches it and lets GameArtwork discard its stale decode.
        if (_scene is { Opacity: 0 }) Scene.Children.Remove(_scene);
        var next = _scene = new GameArtwork { DataContext = game, DecodeWidth = 1920, CornerRadius = 0, Opacity = 0 };
        next.Ready += () =>
        {
            if (next != _scene) return;
            while (Scene.Children.Count > 2) Scene.Children.RemoveAt(0);
            next.Opacity = 1;
        };
        Scene.Children.Add(next);
    }

    private ScrollViewer? Scroller => Strip.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private void Reveal()
    {
        if (_model?.Tiles.Length is not > 0 || _pitch == 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsEffectivelyVisible || Scroller is not { } scroll || _model is null) return;
            var left = _pitch * Model.Index;
            var right = left + _pitch - scroll.Viewport.Width;
            scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X, Math.Min(right, left), left), 0);
        }, DispatcherPriority.Loaded);
    }

    private void Wheel(object? sender, PointerWheelEventArgs e)
    {
        if (Math.Abs(e.Delta.Y) <= Math.Abs(e.Delta.X) || Scroller is not { } scroll) return;
        scroll.Offset -= new Vector(e.Delta.Y * _pitch, 0);
        e.Handled = true;
    }

    private void BeginSwipe(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse || !e.GetCurrentPoint(Strip).Properties.IsLeftButtonPressed || Scroller is not { } scroll) return;
        _press = e.GetPosition(Strip);
        _start = scroll.Offset.X;
        _dragging = false;
        e.Pointer.Capture(Strip);
        e.Handled = true;
    }

    private void Swipe(object? sender, PointerEventArgs e)
    {
        if (_press is not { } press || Scroller is not { } scroll) return;
        var delta = e.GetPosition(Strip).X - press.X;
        _dragging |= Math.Abs(delta) > 6;
        if (_dragging) scroll.Offset = new Vector(_start - delta, 0);
    }

    private void EndSwipe(object? sender, PointerReleasedEventArgs e)
    {
        if (_press is not { } press) return;
        _press = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (_dragging || Strip.InputHitTest(press) is not Visual visual || visual.FindAncestorOfType<ListBoxItem>(true) is not { } item) return;
        var index = Strip.IndexFromContainer(item);
        if (index == Model.Tiles.Length - 1) Shell.Library.SelectScopeCommand.Execute("all");
        else if (index >= 0) Move(index);
    }

    internal void FocusSelection()
    {
        if (!IsVisible || _model?.Tiles.Length is not > 0) return;
        Strip.Focus(NavigationMethod.Directional);
        Reveal();
    }

    private void Move(int index)
    {
        Model.Choose(index);
        FocusSelection();
    }

    private void Search(bool open)
    {
        if (!open) Query.Clear();
        Model.Search(open ? Query.Text ?? string.Empty : null);
        if (open) { Query.Focus(); Query.SelectAll(); }
        else FocusSelection();
    }

    private void SearchClick(object? sender, RoutedEventArgs e) => Search(!Model.Searching);
    private void ExitClick(object? sender, RoutedEventArgs e) => CouchRequested?.Invoke();
    private void LaunchClick(object? sender, RoutedEventArgs e)
    {
        if (!GameHints.IsVisible) Model.Choose(Model.Tiles.Length - 2);
        Model.Accept();
    }
    private void AboutClick(object? sender, RoutedEventArgs e) => Model.Current?.OpenCommand.Execute(null);
    private void ActionsClick(object? sender, RoutedEventArgs e) => ShowActions();
    private void OptionsClick(object? sender, RoutedEventArgs e) => ShowOptions();

    private void ShowOptions()
    {
        if (!Model.HasOptions) return;
        var menu = new ContextMenu();
        foreach (var target in Model.Options)
        {
            var title = target.Version is { Length: > 0 } version ? $"{target.Name}  ·  {version}" : target.Name;
            menu.Items.Add(DesktopMenu.Item(title, () => Model.Pick(target), GlyphKind.Layers, target == Model.Target));
        }
        DesktopMenu.Show(menu, Options);
    }

    private void ShowActions()
    {
        if (Model.Current is not { } game) return;
        var menu = new ContextMenu();
        menu.Items.Add(DesktopMenu.Item("About the game", game.OpenCommand, GlyphKind.Gamepad));
        menu.Items.Add(DesktopMenu.Item(game.IsFavorite ? "Remove from favorites" : "Add to favorites",
            () => Shell.Library.ToggleFavorite(game.Key), game.IsFavorite ? GlyphKind.StarFilled : GlyphKind.Star));
        menu.Items.Add(DesktopMenu.Item("Show in library", () =>
        {
            Shell.Library.SelectScopeCommand.Execute("all");
            Shell.Library.SearchText = game.DisplayName;
        }, GlyphKind.Library));
        DesktopMenu.Show(menu, More);
    }

    internal void ShowHints(bool show) => Hints.Opacity = show ? 1 : 0;

    internal bool HandleKey(KeyEventArgs e, KeyModifiers primary)
    {
        if (Model.Tiles.Length == 0) return false;
        if ((e.KeyModifiers == primary && e.Key == Key.F) || (e.KeyModifiers == KeyModifiers.None && e.PhysicalKey == PhysicalKey.Slash && !Query.IsFocused))
        {
            Search(true);
            return true;
        }
        if (e.Key == Key.Escape && (Model.Searching || ExitCouch.IsVisible))
        {
            if (Model.Searching) Search(false); else CouchRequested?.Invoke();
            return true;
        }
        if (!IsKeyboardFocusWithin && e.Source is Button) return false;
        if (e.Key == Key.Apps || e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift) { ShowActions(); return true; }
        if (e.KeyModifiers != KeyModifiers.None) return false;
        if (Query.IsFocused)
        {
            if (e.Key is not (Key.Enter or Key.Down)) return false;
            FocusSelection();
            return true;
        }
        switch (e.Key)
        {
            case Key.Home: Move(0); break;
            case Key.End: Move(Model.Tiles.Length - 2); break;
            case Key.Left: Move(Model.Index - 1); break;
            case Key.Right: Move(Model.Index + 1); break;
            case Key.Up or Key.Down when Model.Searching: Query.Focus(); break;
            case Key.Up or Key.Down: SelectRelative(e.Key == Key.Up ? -1 : 1); break;
            case Key.Enter when e.Source is not Button: Model.Accept(); break;
            default: return false;
        }
        return true;
    }

    private void SelectRelative(int delta)
    {
        if (Model.Searching) Search(false);
        else Model.ChangeGroup(delta);
        FocusSelection();
    }

    internal void HandlePad(PadKey key)
    {
        if (Model.Tiles.Length == 0) return;
        switch (key)
        {
            case PadKey.Left: Move(Model.Index - 1); break;
            case PadKey.Right: Move(Model.Index + 1); break;
            case PadKey.Previous or PadKey.Up: SelectRelative(-1); break;
            case PadKey.Next or PadKey.Down: SelectRelative(1); break;
            case PadKey.Accept: Model.Accept(); break;
            case PadKey.Option: ShowOptions(); break;
            case PadKey.About: Model.Current?.OpenCommand.Execute(null); break;
            case PadKey.Menu: ShowActions(); break;
            case PadKey.Couch: CouchRequested?.Invoke(); break;
            case PadKey.Back:
                if (!GameHints.IsVisible && Model.HasGame) Move(Model.Tiles.Length - 2);
                else if (Model.Searching) Search(false);
                else if (ExitCouch.IsVisible) CouchRequested?.Invoke();
                else RailRequested?.Invoke();
                break;
        }
    }
}
