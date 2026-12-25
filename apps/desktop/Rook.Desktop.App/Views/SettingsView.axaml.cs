using Avalonia.Controls;
using Avalonia.Interactivity;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Local action preferences and read-only effective settings.</summary>
public partial class SettingsView : UserControl
{
    /// <summary>Creates the view from compiled XAML.</summary>
    public SettingsView()
    {
        InitializeComponent();
    }

    private void Standard(object? sender, RoutedEventArgs e) => Choose(false);
    private void Detailed(object? sender, RoutedEventArgs e) => Choose(true);

    private void Choose(bool detailed)
    {
        if (TopLevel.GetTopLevel(this)?.DataContext is ShellWindowViewModel shell && shell.DetailedReview != detailed)
            _ = shell.SetDetailedReviewAsync(detailed);
    }
}
