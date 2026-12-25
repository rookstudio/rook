using Avalonia.Controls;
using Avalonia.Interactivity;
using Rook.Desktop.App.ViewModels;
using Avalonia.Controls.Presenters;

namespace Rook.Desktop.App.Views;

/// <summary>Activity list and the selected operation's live detail.</summary>
public partial class OperationDockView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public OperationDockView()
    {
        InitializeComponent();
    }

    private void Inspect(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not OperationDockViewModel model || sender is not Button { DataContext: ActivityRow row }) return;
        model.Selected = row;
        DetailScroll.Offset = default;
        BackButton.Focus();
    }

    private void Back(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not OperationDockViewModel model) return;
        var index = model.Selected is { } selected ? model.Activity.IndexOf(selected) : -1;
        model.Selected = null;
        if (index >= 0 && Rows.ContainerFromIndex(index) is ContentPresenter { Child: Button button })
            button.Focus();
    }
}
