using Avalonia;

namespace Rook.Desktop.App;

/// <summary>Desktop process entry point. The composition is initialized off the classic lifetime
/// startup path and disposed after the lifetime exits so every owned resource is released in the
/// shell's explicit shutdown order.</summary>
public static class Program
{
    /// <summary>Runs the desktop shell.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        var exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        App.DisposeCompositionAsync().GetAwaiter().GetResult();
        return exitCode;
    }

    /// <summary>Builds the Avalonia application for desktop startup and headless test hosting.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
