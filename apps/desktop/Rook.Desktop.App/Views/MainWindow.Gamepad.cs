using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rook.Desktop.App.Input;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

public partial class MainWindow
{
    private WindowState? _beforeCouch;
    private GridLength _barHeight;
    private ContextMenu? _menu;

    private void EnableGamepad()
    {
        PlayPage.CouchRequested += SwitchCouch;
        PlayPage.RailRequested += () => PlayLink.Focus(NavigationMethod.Directional);
        PlayPage.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (PlayPage.IsVisible) Dispatcher.UIThread.Post(PlayPage.FocusSelection, DispatcherPriority.Loaded);
            else if (_beforeCouch.HasValue) LeaveCouch();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && _beforeCouch.HasValue && WindowState != WindowState.FullScreen)
                LeaveCouch();
        };
        AddHandler(PointerMovedEvent, (_, _) => PlayPage.ShowHints(false), RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => PlayPage.ShowHints(false), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, _) => PlayPage.ShowHints(false), RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            var pad = new Gamepad();
            if (!pad.Available) return;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += (_, _) =>
            {
                var key = pad.Poll(IsActive);
                if (key != PadKey.None) HandlePad(key);
                if (!pad.Connected) PlayPage.ShowHints(false);
                var interval = TimeSpan.FromMilliseconds(!pad.Connected ? 750 : IsActive ? 16 : 200);
                if (interval != timer.Interval) timer.Interval = interval;
            };
            Deactivated += (_, _) => pad.Poll(false);
            Closed += (_, _) => { timer.Stop(); pad.Dispose(); };
            timer.Start();
        };
    }

    private void ToggleCouch(object? sender, RoutedEventArgs e) => SwitchCouch();

    private void SwitchCouch()
    {
        if (_beforeCouch.HasValue) { LeaveCouch(); return; }
        _barHeight = ShellGrid.RowDefinitions[0].Height;
        _beforeCouch = WindowState;
        AppBar.IsVisible = Rail.IsVisible = false;
        ShellGrid.RowDefinitions[0].Height = new GridLength(0);
        WindowState = WindowState.FullScreen;
        PlayPage.SetCouch(true);
    }

    private void LeaveCouch()
    {
        var previous = _beforeCouch!.Value;
        _beforeCouch = null;
        AppBar.IsVisible = Rail.IsVisible = true;
        ShellGrid.RowDefinitions[0].Height = _barHeight;
        if (WindowState == WindowState.FullScreen) WindowState = previous;
        PlayPage.SetCouch(false);
    }

    internal void TrackMenu(ContextMenu menu, Control origin)
    {
        _menu = menu;
        if (PlayPage.IsVisible)
        {
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                item.MinHeight = _beforeCouch.HasValue ? 52 : 42;
                item.FontSize = _beforeCouch.HasValue ? 17 : 14;
            }
        }
        menu.Closed += (_, _) =>
        {
            if (_menu == menu) _menu = null;
            if (PlayPage.IsVisible && PlayPage.IsVisualAncestorOf(origin)) PlayPage.FocusSelection();
        };
    }

    internal void HandlePad(PadKey key)
    {
        if (DataContext is not ShellWindowViewModel vm) return;
        var delta = key switch { PadKey.Left or PadKey.Up => -1, PadKey.Right or PadKey.Down => 1, _ => 0 };
        if (vm.HasConsentDialog || vm.HasPromptDialog)
        {
            if (key == PadKey.Back) vm.ConsentDialog?.CloseCommand.Execute(null);
            else NavigateControls(vm.HasConsentDialog ? ConsentPanel : PromptPanel);
            return;
        }
        if (vm.IsPlayActive) PlayPage.ShowHints(true);
        if (_menu is { IsOpen: true } menu)
        {
            if (key == PadKey.Back) menu.Close();
            else if (key == PadKey.Accept || delta != 0)
            {
                var items = menu.Items.OfType<MenuItem>().Where(item => item.IsEnabled && item.IsVisible).ToArray();
                if (items.Length == 0) return;
                var index = Array.FindIndex(items, item => item.IsFocused || item.IsSelected);
                var item = items[index < 0 ? 0 : (index + delta + items.Length) % items.Length];
                item.Focus(NavigationMethod.Directional);
                if (key == PadKey.Accept)
                {
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.Close();
                }
            }
            return;
        }
        if (Rail.IsKeyboardFocusWithin)
        {
            if (key is PadKey.Back or PadKey.Right)
            {
                if (vm.IsPlayActive) PlayPage.FocusSelection();
                else NavigateControls(WorkspaceInset, focusFirst: true);
            }
            else NavigateControls(Rail);
            return;
        }
        if (vm.IsPlayActive) PlayPage.HandlePad(key);
        else if (key == PadKey.Back)
        {
            if (vm.IsGameActive) vm.ReturnToShelfCommand.Execute(null);
            else vm.NavigatePlayCommand.Execute(null);
        }
        else NavigateControls(WorkspaceInset);

        void NavigateControls(Control root, bool focusFirst = false)
        {
            if (!focusFirst && delta == 0 && key != PadKey.Accept) return;
            var buttons = root.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Focusable).ToArray();
            if (buttons.Length == 0) return;
            var index = Array.FindIndex(buttons, b => b.IsFocused);
            var button = buttons[focusFirst || index < 0 ? 0 : (index + delta + buttons.Length) % buttons.Length];
            button.Focus(NavigationMethod.Directional);
            button.BringIntoView();
            // A first focuses an unvisited dialog. Never confirm an unseen grant.
            if (key == PadKey.Accept && index >= 0)
                button.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
        }
    }
}
