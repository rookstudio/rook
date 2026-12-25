using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Rook.Desktop.App.Views;

/// <summary>The initial content of the desktop window while the local catalog opens.</summary>
internal partial class StartupView : UserControl
{
    public StartupView()
    {
        InitializeComponent();
    }

    internal void SetStatus(string status) => StatusText.Text = status;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as Window)?.Close();

    private void OnSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(true) is not null)
            return;
        e.Handled = true;
        (TopLevel.GetTopLevel(this) as Window)?.BeginMoveDrag(e);
    }
}
