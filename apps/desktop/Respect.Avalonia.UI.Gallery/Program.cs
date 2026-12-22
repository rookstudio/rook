using Avalonia;

namespace Respect.Avalonia.UI.Gallery;

/// <summary>Gallery process entry point.</summary>
public static class Program
{
    /// <summary>Runs the gallery desktop window.</summary>
    [STAThread]
    public static int Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    /// <summary>Builds the Avalonia application for desktop startup.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
