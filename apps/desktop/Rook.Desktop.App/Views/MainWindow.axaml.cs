using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Respect.Avalonia.UI;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Main desktop window. Code-behind handles only window state and preference handoff; all
/// behavior is forwarded to <see cref="ShellWindowViewModel"/> commands.</summary>
public partial class MainWindow : Window, IMenuHost, IGameMenuHost
{
    private bool _collapsed;
    private bool _expandedNarrow;
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private Action? _undo;

    private Button? ActivityButton => AppTools.Children.OfType<Button>()
        .FirstOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("activity"));

    private void ActivityOpened(object? sender, EventArgs e)
    {
        if (DataContext is not ShellWindowViewModel vm) return;
        vm.OperationDock.Present(true);
        vm.LoadActivityGames();
        if (!vm.Operations.HasLoaded && !vm.Operations.IsLoading && !vm.IsDaemonUnavailable)
            vm.Operations.RefreshCommand.Execute(null);
    }

    private void ActivityClosed(object? sender, EventArgs e) =>
        (DataContext as ShellWindowViewModel)?.OperationDock.Present(false);

    private void OpenActivityGame(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellWindowViewModel { OperationDock.Selected.Game: { } game }) return;
        ActivityButton?.Flyout?.Hide();
        game.OpenCommand.Execute(null);
    }

    private void OpenHistory(object? sender, RoutedEventArgs e)
    {
        ActivityButton?.Flyout?.Hide();
        if (DataContext is not ShellWindowViewModel vm) return;
        if (vm.Operations.HasLoaded && !vm.Operations.IsLoading && !vm.Operations.IsLoadingMore)
            vm.Operations.RefreshCommand.Execute(null);
        vm.NavigateOperationsCommand.Execute(null);
    }

    private void ResizeFromEdge(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Border { Tag: WindowEdge edge } && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            e.Handled = true;
            BeginResizeDrag(edge, e);
        }
    }

    /// <summary>Creates the window from compiled XAML.</summary>
    public MainWindow()
    {
        InitializeComponent();
        InitializeLayout();
        Contours.Data = CreateContours();
        if (OperatingSystem.IsMacOS())
        {
            // AppKit places real traffic lights over the extended client area.
            ShellGrid.Classes.Add("mac");
            WindowDecorations = WindowDecorations.Full;
            WindowButtons.IsVisible = false;
        }
        else if (OperatingSystem.IsLinux())
        {
            WindowButtons.Classes.Add("linux");
            ResizeEdges.Classes.Add("linux");
            WindowButtons.Spacing = 8;
            WindowButtons.Margin = new Thickness(0, 0, 6, 0);
        }
        SizeChanged += (_, args) => UpdateRail(args.NewSize.Width);
        SizeChanged += (_, args) => ShellGrid.Classes.Set("short", args.NewSize.Height <= 650);
        Rail.SizeChanged += (_, _) =>
        {
            if (!ShellGrid.Classes.Contains("sliding")) return;
            var folded = ShellGrid.Classes.Contains("fold");
            if (folded ? Rail.Bounds.Width <= (OperatingSystem.IsMacOS() ? 88 : 72) : Rail.Bounds.Width >= RailContent.Bounds.Width + 1)
            {
                ShellGrid.Classes.Set("compact", folded);
                ShellGrid.Classes.Remove("sliding");
            }
        };
        EnableHints();
        EnableGamepad();
        // History shortcuts take precedence over directional focus on the new page.
        AddHandler(KeyDownEvent, OnShellKeyDown, RoutingStrategies.Tunnel);
        EnableLibraryDrag();
        LibraryPage.MembershipChanged += (message, undo) =>
        {
            _noticeTimer.Stop();
            _undo = undo;
            NoticeText.Text = message;
            Notice.IsVisible = true;
            _noticeTimer.Start();
        };
        _noticeTimer.Tick += (_, _) =>
        {
            if (!Notice.IsPointerOver && !Notice.IsKeyboardFocusWithin)
                DismissNotice();
        };
        Closed += (_, _) => DismissNotice();
        Opened += (_, _) => ApplyWindowPreferences();
        Closing += (_, _) =>
        {
            if (DataContext is ShellWindowViewModel viewModel)
            {
                var width = WindowState == WindowState.Normal && Bounds.Width > 0 ? Bounds.Width : viewModel.WindowWidth;
                var height = WindowState == WindowState.Normal && Bounds.Height > 0 ? Bounds.Height : viewModel.WindowHeight;
                _ = viewModel.UpdateWindowPreferencesAsync(width, height, StateToken(_beforeCouch ?? WindowState));
            }
        };
    }

    private void ApplyWindowPreferences()
    {
        if (DataContext is not ShellWindowViewModel viewModel) return;
        _collapsed = viewModel.SidebarCollapsed;
        UpdateRail(Bounds.Width);
        viewModel.AttachTopLevel(this);
        // The compositor owns live geometry. Do not send a restore on first map.
        if (viewModel.WindowStateToken != "normal")
            ApplyWindowState(viewModel.WindowStateToken);
    }

    internal void ShowStartup(Rook.Desktop.Core.Preferences.DesktopPreferences preferences)
    {
        SetCurrentValue(WidthProperty, (double)preferences.WindowWidth);
        SetCurrentValue(HeightProperty, (double)preferences.WindowHeight);
        if (preferences.WindowState != "normal") ApplyWindowState(preferences.WindowState);
        Show();
    }

    internal void OpenWorkspace(ShellWindowViewModel model, object? workspace)
    {
        Content = workspace;
        DataContext = model;
        Classes.Add("motion");
        ApplyWindowPreferences();
    }

    private void DismissNotice()
    {
        _noticeTimer.Stop();
        _undo = null;
        Notice.IsVisible = false;
    }

    private void UndoMembership(object? sender, RoutedEventArgs e)
    {
        var undo = _undo;
        DismissNotice();
        undo?.Invoke();
    }

    private static StreamGeometry CreateContours()
    {
        var lines = new StreamGeometry();
        using var context = lines.Open();
        for (var i = 0; i < 36; i++)
        {
            context.BeginFigure(new Point(0, 184 - 3 * i), false);
            context.CubicBezierTo(new Point(280, 90 + 4 * i), new Point(330, 230 - 8 * i), new Point(512, 122 - 5 * i));
            context.CubicBezierTo(new Point(694, 14 - 2 * i), new Point(690, 50 + 5 * i), new Point(960, -110 + 6 * i));
            context.EndFigure(false);
        }
        return lines;
    }

    private void UpdateRail(double width)
    {
        var narrow = width < 1040;
        if (!narrow)
            _expandedNarrow = false;
        ShellGrid.Classes.Set("wide", width >= 1500);
        var compact = _collapsed || (narrow && !_expandedNarrow);
        ShellGrid.Classes.Remove("sliding");
        ShellGrid.Classes.Set("fold", compact);
        ShellGrid.Classes.Set("compact", compact);
    }

    private void ToggleRail(object? sender, RoutedEventArgs e)
    {
        _collapsed = !ShellGrid.Classes.Contains("fold");
        _expandedNarrow = !_collapsed && Bounds.Width < 1040;
        if (DataContext is ShellWindowViewModel vm)
            _ = vm.SaveSidebarAsync(_collapsed);
        if (!Classes.Contains("motion"))
        {
            UpdateRail(Bounds.Width);
            return;
        }
        ShellGrid.Classes.Add("sliding");
        ShellGrid.Classes.Remove("compact");
        ShellGrid.Classes.Set("fold", _collapsed);
    }

    private void OnShellKeyDown(object? sender, KeyEventArgs e)
    {
        if (Content is StartupView && e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key == Key.Escape && _dragPointer is { } pointer)
        {
            pointer.Capture(null);
            e.Handled = true;
            return;
        }
        if (DataContext is not ShellWindowViewModel vm)
            return;
        // The shell tunnels keys before the dropdown can accept or dismiss its selection.
        if (e.Source is ComboBoxItem or ComboBox { IsDropDownOpen: true })
            return;
        if (vm.HasReview)
        {
            if (e.Key == Key.Escape && !vm.HasConsentDialog && !vm.HasPromptDialog)
            {
                vm.CancelReview();
                e.Handled = true;
            }
            return;
        }
        if (!ShellGrid.IsEnabled) return;
        if (vm.HasSurfaceForm && !vm.HasConsentDialog && !vm.HasPromptDialog)
        {
            if (e.Key == Key.Escape)
            {
                vm.SurfaceForm?.CancelCommand.Execute(null);
                e.Handled = true;
                Dispatcher.UIThread.Post(FocusSurface, DispatcherPriority.Loaded);
            }
            return;
        }

        var mac = OperatingSystem.IsMacOS();
        var primary = mac ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key == Key.J && e.KeyModifiers == primary)
        {
            if (ActivityButton is { Flyout: { } activity } trigger)
            {
                if (activity.IsOpen) activity.Hide();
                else activity.ShowAt(trigger);
            }
            else vm.NavigateOperationsCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (vm.IsPlayActive && _presentationPage is { } presentation && presentation.HandleKey(e, primary))
        {
            e.Handled = true;
            return;
        }
        if (vm.IsSurfaceActive && !Rail.IsKeyboardFocusWithin && !vm.HasNativeSurface && HandleSurfaceKey(vm.Surface, e))
        {
            e.Handled = true;
            return;
        }
        if (vm.IsSurfaceActive && !Rail.IsKeyboardFocusWithin
            && e.Key == Key.Escape && e.Source is not TextBox)
        {
            if (vm.CanGoBack)
                vm.BackCommand.Execute(null);
            else
                vm.NavigateOverviewCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (_beforeCouch.HasValue && vm.IsGameActive && e.Key == Key.Escape && e.Source is not TextBox)
        {
            vm.ReturnToShelfCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift && e.Source is Button button)
        {
            if (button.DataContext is LibraryRowViewModel && (button.FindAncestorOfType<LibraryView>() is not null ||
                button.FindAncestorOfType<ItemsControl>()?.Name == "Pins"))
                LibraryPage.ShowGameMenu(button, false);
            else if (button.DataContext is LibraryCollection collection)
                LibraryPage.ShowCollectionMenu(button, collection.Name, false);
            else
                return;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && e.Source is TextBox { Text.Length: > 0 } query && query.Classes.Contains("search"))
        {
            query.SetCurrentValue(TextBox.TextProperty, string.Empty);
            e.Handled = true;
            return;
        }
        var slash = e.KeyModifiers == KeyModifiers.None && e.PhysicalKey == PhysicalKey.Slash && e.Source is not TextBox;
        if (vm.IsGameActive && (slash || e.KeyModifiers == primary && e.Key == Key.F))
        {
            if (GamePage.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => box.IsEffectivelyVisible && box.Classes.Contains("search")) is { } field)
            {
                field.Focus();
                field.SelectAll();
            }
            else
                ShowGameFinder();
            e.Handled = true;
            return;
        }
        if ((slash || e.KeyModifiers == primary && e.Key == Key.F) && !vm.IsDaemonUnavailable
            && (vm.IsLibraryActive || vm.IsDiscoverActive || vm.IsModulesActive))
        {
            var search = Routes.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => box.IsEffectivelyVisible && box.Classes.Contains("search"));
            if (search is null) return;
            search.Focus();
            search.SelectAll();
            e.Handled = true;
            return;
        }
        var command = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.Alt, Key.Left) => vm.BackCommand,
            (KeyModifiers.Alt, Key.Right) => vm.ForwardCommand,
            (KeyModifiers.Meta, Key.OemOpenBrackets) when mac => vm.BackCommand,
            (KeyModifiers.Meta, Key.OemCloseBrackets) when mac => vm.ForwardCommand,
            _ => null,
        };
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

    private static bool HandleSurfaceKey(SurfaceScreenViewModel surface, KeyEventArgs e)
    {
        if (surface.Items.Count == 0)
            return false;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Up:
                surface.MoveSelection(-1);
                return true;
            case Key.Right:
            case Key.Down:
                surface.MoveSelection(1);
                return true;
            case Key.Home:
                surface.SelectFirst();
                return true;
            case Key.End:
                surface.SelectLast();
                return true;
            case Key.PageUp:
                surface.MoveSection(-1);
                return true;
            case Key.PageDown:
                surface.MoveSection(1);
                return true;
            case Key.Enter:
            case Key.Space:
                if (e.Source is Button)
                    return false;
                surface.ActivateSelected();
                return true;
            default:
                return false;
        }
    }

    private LibraryScreenViewModel Library => ((ShellWindowViewModel)DataContext!).Library;

    private void MoreOptions(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ShellWindowViewModel vm } button) return;
        var menu = new ContextMenu();
        var mac = OperatingSystem.IsMacOS();
        Add("Back", GlyphKind.Back, vm.BackCommand, mac ? "⌘ + [" : "Alt + ←");
        Add("Forward", GlyphKind.Forward, vm.ForwardCommand, mac ? "⌘ + ]" : "Alt + →");
        menu.Items.Add(new Separator());
        Add("Overview", GlyphKind.Home, vm.NavigateOverviewCommand);
        Add(vm.IsPlayMode ? "Desktop mode" : "Play mode", GlyphKind.Play, vm.TogglePresentationModeCommand);
        Add("Operations", GlyphKind.Download, vm.NavigateOperationsCommand);
        Add("Modules", GlyphKind.Modules, vm.NavigateModulesCommand);
        Add("Doctor", GlyphKind.Activity, vm.NavigateDiagnosticsCommand);
        AddOverflow(menu, button);
        menu.Items.Add(new Separator());
        menu.Items.Add(DesktopMenu.Item("Customize layout…", () => ShowLayoutEditor(button), GlyphKind.Filter));
        menu.Items.Add(DesktopMenu.Item(ShellGrid.Classes.Contains("fold") ? "Expand sidebar" : "Collapse sidebar",
            () => ToggleRail(button, e), GlyphKind.Panel));
        Add("Settings", GlyphKind.Settings, vm.NavigateSettingsCommand);
        DesktopMenu.Show(menu, button);

        void Add(string title, GlyphKind glyph, RelayCommand command, string? shortcut = null) =>
            menu.Items.Add(DesktopMenu.Item(title, command, glyph, shortcut));
    }

    private void ChooseCollection(object? sender, RoutedEventArgs e) => LibraryPage.CollectionsMenu((Control)sender!);

    private void MinimizeWindow(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void ToggleMaximized(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private void ApplyWindowState(string token) =>
        WindowState = token switch
        {
            "maximized" => WindowState.Maximized,
            "minimized" => WindowState.Minimized,
            _ => WindowState.Normal,
        };

    private static string StateToken(WindowState state) => state switch
    {
        WindowState.Maximized => "maximized",
        WindowState.Minimized => "minimized",
        _ => "normal",
    };
}
