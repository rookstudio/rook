using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rook.Desktop.App.Input;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Dedicated host view for provider-owned surface forms and read-only details. Layout is
/// mechanical stock controls; focus and gamepad traversal stay local to this overlay.</summary>
public partial class SurfaceFormView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public SurfaceFormView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => QueueFocusFirst();
        AttachedToVisualTree += (_, _) => QueueFocusFirst();
    }

    /// <summary>Moves controller focus across the form's inputs and buttons and activates the
    /// focused control without confirming or applying on the user's behalf.</summary>
    internal void HandlePad(PadKey key)
    {
        if (DataContext is not SurfaceFormViewModel)
            return;
        var items = FocusableInputs().ToArray();
        if (items.Length == 0)
            return;
        var current = Array.FindIndex(items, item => item.IsFocused);
        switch (key)
        {
            case PadKey.Up:
            case PadKey.Left:
            case PadKey.Previous:
                FocusAt(items, current <= 0 ? items.Length - 1 : current - 1);
                break;
            case PadKey.Down:
            case PadKey.Right:
            case PadKey.Next:
                FocusAt(items, current < 0 ? 0 : (current + 1) % items.Length);
                break;
            case PadKey.Accept:
                if (current < 0)
                {
                    FocusAt(items, 0);
                    break;
                }
                Activate(items[current]);
                break;
        }
    }

    private static void Activate(Control target)
    {
        switch (target)
        {
            case CheckBox check:
                check.IsChecked = !(check.IsChecked ?? false);
                break;
            case ComboBox combo:
                combo.IsDropDownOpen = !combo.IsDropDownOpen;
                break;
            case Button { Command: { } command } button when command.CanExecute(button.CommandParameter):
                command.Execute(button.CommandParameter);
                break;
            case Button button:
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                break;
        }
    }

    private void FocusAt(Control[] items, int index)
    {
        if (items.Length == 0)
            return;
        var item = items[Math.Clamp(index, 0, items.Length - 1)];
        item.Focus(NavigationMethod.Directional);
        item.BringIntoView();
    }

    private IEnumerable<Control> FocusableInputs() =>
        this.GetVisualDescendants().OfType<Control>()
            .Where(element => element.Focusable && element.IsEffectivelyVisible && element.IsEffectivelyEnabled)
            .Where(element => element is TextBox or CheckBox or ComboBox or Button);

    private int _focusRetries;

    private void QueueFocusFirst()
    {
        if (DataContext is SurfaceFormViewModel)
        {
            _focusRetries = 0;
            Dispatcher.UIThread.Post(FocusFirst, DispatcherPriority.Loaded);
        }
    }

    private void FocusFirst()
    {
        if (DataContext is not SurfaceFormViewModel)
            return;
        if (!IsEffectivelyVisible)
        {
            if (_focusRetries++ < 10)
                Dispatcher.UIThread.Post(FocusFirst, DispatcherPriority.Background);
            return;
        }
        _focusRetries = 0;
        var target = FocusableInputs().FirstOrDefault();
        target?.Focus(NavigationMethod.Directional);
    }
}
