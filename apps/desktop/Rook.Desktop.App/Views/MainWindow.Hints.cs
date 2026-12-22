using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Rook.Desktop.App.Views;

public partial class MainWindow
{
    // A handoff and a dismissal must never race for the same presenter.
    private readonly DispatcherTimer _hintTimer = new();
    private Control? _pendingHint;
    private Control? _activeHint;
    private Control? _keyboardHint;
    private long _warmUntil;

    private void EnableHints()
    {
        _hintTimer.Tick += (_, _) =>
        {
            _hintTimer.Stop();
            if (_pendingHint != null)
                ShowHint();
            else if (Classes.Contains("motion") && !Hint.Classes.Contains("leaving"))
            {
                Hint.Classes.Add("leaving");
                ScheduleHint(90);
            }
            else
                CloseHint();
        };
        ShellGrid.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                RequestHint(HintOwner(e.Source), false);
        }, RoutingStrategies.Tunnel, true);
        ShellGrid.PointerExited += (_, _) => RequestHint(null, false);
        ShellGrid.Holding += (_, e) =>
        {
            if (e.HoldingState != HoldingState.Started || HintOwner(e.Source) is not { } owner) return;
            _pendingHint = owner;
            ShowHint();
            ScheduleHint(4000);
        };
        ShellGrid.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
            {
                _keyboardHint = HintOwner(e.Source);
                RequestHint(_keyboardHint, true);
            }
        };
        ShellGrid.LostFocus += (_, _) =>
        {
            if (_keyboardHint is not { } owner) return;
            _keyboardHint = null;
            if (!owner.IsPointerOver) RequestHint(null, true);
        };
        AddHandler(PointerPressedEvent, (_, _) => InterruptHints(), RoutingStrategies.Tunnel, true);
        AddHandler(PointerWheelChangedEvent, (_, _) => InterruptHints(), RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Escape or Key.Space or Key.Enter)) return;
            if (e.Key == Key.Escape && (_pendingHint != null || _activeHint != null)) e.Handled = true;
            InterruptHints();
        }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => InterruptHints();
        Closed += (_, _) => InterruptHints();
    }

    private static Control? HintOwner(object? source)
    {
        for (var node = source as Visual; node != null; node = node.GetVisualParent())
            if (node is Control control && ToolTip.GetTip(control) is not (null or "") &&
                (control.IsEffectivelyEnabled || ToolTip.GetShowOnDisabled(control)))
                return control;
        return null;
    }

    private void ScheduleHint(int milliseconds)
    {
        _hintTimer.Stop();
        _hintTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _hintTimer.Start();
    }

    private void RequestHint(Control? owner, bool keyboard)
    {
        if (!keyboard && owner == null) owner = _keyboardHint;
        if (owner == _pendingHint && (owner != null || _activeHint == null || _hintTimer.IsEnabled)) return;
        _hintTimer.Stop();
        _pendingHint = owner;
        if (owner == null)
        {
            if (_activeHint != null) ScheduleHint(120);
            return;
        }
        if (owner == _activeHint)
        {
            _pendingHint = null;
            Hint.Classes.Remove("leaving");
            return;
        }
        var warm = _activeHint != null || Environment.TickCount64 < _warmUntil;
        if (keyboard || Hint.Classes.Contains("leaving")) CloseHint();
        ScheduleHint(!keyboard && warm ? 400 : 1200);
    }

    private void ShowHint()
    {
        _hintTimer.Stop();
        var owner = _pendingHint;
        _pendingHint = null;
        if (owner == null || !owner.IsEffectivelyVisible || !owner.IsAttachedToVisualTree() ||
            ToolTip.GetTip(owner) is not { } content)
        {
            CloseHint();
            return;
        }
        CloseHint();
        _activeHint = owner;
        owner.DetachedFromVisualTree += HintDetached;
        HintText.Content = content;
        HintPopup.PlacementTarget = owner;
        HintPopup.Placement = ToolTip.GetPlacement(owner);
        HintPopup.HorizontalOffset = ToolTip.GetHorizontalOffset(owner);
        HintPopup.VerticalOffset = ToolTip.GetVerticalOffset(owner);
        Hint.Classes.Set("motion", Classes.Contains("motion"));
        HintPopup.IsOpen = true;
    }

    private void HintDetached(object? sender, VisualTreeAttachmentEventArgs e) => CloseHint();

    private void CloseHint()
    {
        if (_pendingHint == null) _hintTimer.Stop();
        if (_activeHint == null) return;
        _activeHint.DetachedFromVisualTree -= HintDetached;
        _activeHint = null;
        _warmUntil = Environment.TickCount64 + 1000;
        HintPopup.IsOpen = false;
        HintPopup.PlacementTarget = null;
        HintText.Content = null;
        Hint.Classes.Remove("motion");
        Hint.Classes.Remove("leaving");
    }

    private void InterruptHints()
    {
        _hintTimer.Stop();
        _pendingHint = _keyboardHint = null;
        CloseHint();
        _warmUntil = 0;
    }
}
