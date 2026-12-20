using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Main desktop window. Code-behind handles only window state and preference handoff; all
/// behavior is forwarded to <see cref="ShellWindowViewModel"/> commands.</summary>
public partial class MainWindow : Window
{
    private bool? _compactOverride;

    /// <summary>Creates the window from compiled XAML.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Contours.Data = CreateContours();
        if (OperatingSystem.IsMacOS())
        {
            // Keep the native traffic lights, fullscreen behavior and window menu.
            ExtendClientAreaToDecorationsHint = false;
            WindowDecorations = WindowDecorations.Full;
            WindowButtons.IsVisible = false;
        }
        SizeChanged += (_, args) => UpdateRail(args.NewSize.Width);
        KeyDown += OnShellKeyDown;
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
        ShellGrid.Classes.Set("wide", width >= 1500);
        ShellGrid.Classes.Set("compact", _compactOverride ?? width < 1040);
    }

    private void ToggleRail(object? sender, RoutedEventArgs e)
    {
        _compactOverride = !ShellGrid.Classes.Contains("compact");
        UpdateRail(Bounds.Width);
    }

    private void OnShellKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt || !ShellGrid.IsEnabled ||
            DataContext is not ShellWindowViewModel vm)
            return;

        var command = e.Key switch
        {
            Key.Left => vm.BackCommand,
            Key.Right => vm.ForwardCommand,
            _ => null,
        };
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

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

    private string StateToken() => WindowState switch
    {
        WindowState.Maximized => "maximized",
        WindowState.Minimized => "minimized",
        _ => "normal",
    };
}
