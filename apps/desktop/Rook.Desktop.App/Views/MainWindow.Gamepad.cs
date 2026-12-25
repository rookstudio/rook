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
    private Point? _pointer;
    private string? _padName;
    private bool _dispatchingPad;
    private InputModality _lastInput = InputModality.Unspecified;

    private enum InputModality
    {
        Unspecified,
        Pointer,
        Keyboard,
        Gamepad,
    }

    private NavigationMethod AutomaticFocusMethod => _lastInput switch
    {
        InputModality.Pointer => NavigationMethod.Pointer,
        InputModality.Keyboard => NavigationMethod.Tab,
        InputModality.Gamepad => NavigationMethod.Directional,
        _ => NavigationMethod.Unspecified,
    };

    private void EnableGamepad()
    {
        GamePage.PropertyChanged += PageVisibilityChanged;
        SurfaceHost.PropertyChanged += PageVisibilityChanged;
        NativeSurfacePage.PropertyChanged += PageVisibilityChanged;
        Routes.PropertyChanged += PageVisibilityChanged;
        PropertyChanged += (_, e) =>
        {
            // Some window managers report the old state again before accepting fullscreen.
            if (e.Property == WindowStateProperty && _beforeCouch.HasValue &&
                e.OldValue is WindowState.FullScreen && e.NewValue is WindowState.Normal or WindowState.Maximized)
                LeaveCouch(restoreWindow: false);
        };
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            // Layout and popup changes can resend the stationary pointer.
            var position = e.GetPosition(this);
            if (_pointer is { } previous && Math.Abs(position.X - previous.X) < 5 && Math.Abs(position.Y - previous.Y) < 5) return;
            _lastInput = InputModality.Pointer;
            if (_pointer.HasValue) _presentationPage?.ShowHints(false);
            _pointer = position;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            _lastInput = InputModality.Pointer;
            _presentationPage?.ShowHints(false);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, (_, _) =>
        {
            _lastInput = InputModality.Pointer;
            _presentationPage?.ShowHints(false);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) =>
        {
            if (_dispatchingPad)
            {
                _lastInput = InputModality.Gamepad;
            }
            else
            {
                _lastInput = InputModality.Keyboard;
                _presentationPage?.ShowHints(false);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Opened += (_, _) =>
        {
            var pad = new Gamepad();
            if (!pad.Available) return;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += (_, _) =>
            {
                var key = pad.Poll(IsActive);
                if (_padName != pad.Name)
                {
                    _padName = pad.Name;
                    _presentationPage?.SetController(_padName);
                }
                if (key != PadKey.None)
                {
                    _lastInput = InputModality.Gamepad;
                    _dispatchingPad = true;
                    try { HandlePad(key); }
                    finally { _dispatchingPad = false; }
                }
                var interval = TimeSpan.FromMilliseconds(!pad.Connected ? 500 : IsActive ? 16 : 200);
                if (interval != timer.Interval) timer.Interval = interval;
            };
            Deactivated += (_, _) => pad.Poll(false);
            Closed += (_, _) => { timer.Stop(); pad.Dispose(); };
            timer.Start();
        };
    }

    private void PageVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (ReferenceEquals(sender, NativeSurfacePage))
        {
            if (NativeSurfacePage.IsVisible
                && (e.Property == IsVisibleProperty || e.Property == ContentControl.ContentProperty))
            {
                Dispatcher.UIThread.Post(FocusNativeSurface, DispatcherPriority.Loaded);
                return;
            }
            if (e.Property != IsVisibleProperty) return;
        }
        else if (e.Property != IsVisibleProperty) return;

        if (ReferenceEquals(sender, _presentationPage))
        {
            var page = _presentationPage!;
            if (page.IsVisible)
            {
                page.ShowHints(_padName is not null);
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_presentationPage, page) && page.IsVisible)
                        page.FocusSelection();
                }, DispatcherPriority.Loaded);
                return;
            }
        }
        else if (ReferenceEquals(sender, SurfaceHost) && SurfaceHost.IsVisible)
        {
            Dispatcher.UIThread.Post(FocusSurface, DispatcherPriority.Loaded);
            return;
        }
        if (_beforeCouch.HasValue)
        {
            // Let all route bindings settle before deciding whether we left Play and its game.
            Dispatcher.UIThread.Post(() =>
            {
                if (_beforeCouch.HasValue && !(_presentationPage?.IsVisible ?? false)
                    && !(Routes.IsVisible && GamePage.IsVisible))
                    LeaveCouch();
            }, DispatcherPriority.Loaded);
        }
    }

    private void FocusSurface()
    {
        if (!SurfaceHost.IsVisible) return;
        if (NativeSurfacePage.IsVisible)
        {
            FocusNativeSurface();
            return;
        }
        SurfacePage.Focus(AutomaticFocusMethod);
    }

    private void FocusNativeSurface()
    {
        if (!NativeSurfacePage.IsVisible) return;
        var method = AutomaticFocusMethod;
        if (DataContext is ShellWindowViewModel vm && vm.NativeSurfaceView is { } native)
        {
            if (native.Focus(method)) return;
            var target = native.GetVisualDescendants().OfType<InputElement>()
                .FirstOrDefault(element => element.Focusable && element.IsEffectivelyVisible && element.IsEffectivelyEnabled);
            if (target is not null && target.Focus(method)) return;
        }
        NativeSurfacePage.Focus(method);
    }

    private void ToggleCouch(object? sender, RoutedEventArgs e) => SwitchCouch();

    private void SwitchCouch()
    {
        if (_beforeCouch.HasValue) { LeaveCouch(); return; }
        _barHeight = ShellGrid.RowDefinitions[0].Height;
        var previous = WindowState;
        if (previous != WindowState.FullScreen) WindowState = WindowState.FullScreen;
        _beforeCouch = previous;
        AppBar.IsVisible = Rail.IsVisible = false;
        ShellGrid.RowDefinitions[0].Height = new GridLength(0);
        CouchReturn.IsVisible = true;
        _presentationPage?.SetCouch(true);
    }

    private void LeaveCouch(bool restoreWindow = true)
    {
        var previous = _beforeCouch!.Value;
        _beforeCouch = null;
        AppBar.IsVisible = Rail.IsVisible = true;
        ShellGrid.RowDefinitions[0].Height = _barHeight;
        CouchReturn.IsVisible = false;
        if (restoreWindow && previous != WindowState.FullScreen) WindowState = previous;
        _presentationPage?.SetCouch(false);
    }

    void IMenuHost.TrackMenu(ContextMenu menu, Control origin)
    {
        _menu = menu;
        menu.Closed += (_, _) =>
        {
            if (_menu == menu) _menu = null;
            if (_presentationPage is { IsVisible: true } page && page.IsVisualAncestorOf(origin))
                page.FocusSelection();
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
        if (vm.HasSurfaceForm)
        {
            if (key == PadKey.Back)
            {
                vm.SurfaceForm?.CancelCommand.Execute(null);
                Dispatcher.UIThread.Post(FocusSurface, DispatcherPriority.Loaded);
            }
            else SurfaceFormPage.HandlePad(key);
            return;
        }
        if (vm.IsPlayActive) _presentationPage?.ShowHints(true);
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
                if (vm.IsPlayActive) _presentationPage?.FocusSelection();
                else NavigateControls(WorkspaceInset, focusFirst: true);
            }
            else NavigateControls(Rail);
            return;
        }
        if (vm.IsPlayActive) _presentationPage?.HandlePad(key);
        else if (vm.IsSurfaceActive)
        {
            if (vm.HasNativeSurface)
            {
                if (key == PadKey.Back)
                {
                    if (vm.CanGoBack) vm.BackCommand.Execute(null);
                    else vm.NavigateOverviewCommand.Execute(null);
                }
                else if (vm.NativeSurfaceView is { } native)
                {
                    NavigateControls(native);
                }
            }
            else HandleSurfacePad(vm, key);
        }
        else if (key == PadKey.Couch && _beforeCouch.HasValue) LeaveCouch();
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

    private static void HandleSurfacePad(ShellWindowViewModel vm, PadKey key)
    {
        switch (key)
        {
            case PadKey.Left:
            case PadKey.Up:
                vm.Surface.MoveSelection(-1);
                break;
            case PadKey.Right:
            case PadKey.Down:
                vm.Surface.MoveSelection(1);
                break;
            case PadKey.Previous:
                vm.Surface.MoveSection(-1);
                break;
            case PadKey.Next:
                vm.Surface.MoveSection(1);
                break;
            case PadKey.Accept:
                vm.Surface.ActivateSelected();
                break;
            case PadKey.Back:
                if (vm.CanGoBack)
                    vm.BackCommand.Execute(null);
                else
                    vm.NavigateOverviewCommand.Execute(null);
                break;
        }
    }
}
