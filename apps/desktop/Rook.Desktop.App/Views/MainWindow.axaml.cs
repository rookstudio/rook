using Avalonia.Controls;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Main desktop window. Code-behind handles only window state and preference handoff; all
/// behavior is forwarded to <see cref="ShellWindowViewModel"/> commands.</summary>
public partial class MainWindow : Window
{
    /// <summary>Creates the window from compiled XAML.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is ShellWindowViewModel viewModel)
            {
                viewModel.AttachTopLevel(this);
                ApplyWindowState(viewModel.WindowStateToken);
            }
        };
        Closing += (_, _) =>
        {
            if (DataContext is ShellWindowViewModel viewModel)
            {
                var width = Bounds.Width > 0 ? Bounds.Width : Width;
                var height = Bounds.Height > 0 ? Bounds.Height : Height;
                _ = viewModel.UpdateWindowPreferencesAsync(width, height, StateToken());
            }
        };
    }

    private void ApplyWindowState(string token) =>
        WindowState = token switch
        {
            "maximized" => WindowState.Maximized,
            "minimized" => WindowState.Minimized,
            _ => WindowState.Normal,
        };

    private string StateToken() => WindowState switch
    {
        WindowState.Maximized => "maximized",
        WindowState.Minimized => "minimized",
        _ => "normal",
    };
}
