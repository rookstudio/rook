using Avalonia;
using Avalonia.Headless;
using Rook.Desktop.App;

[assembly: AvaloniaTestApplication(typeof(Rook.Desktop.App.Headless.Tests.TestAppBuilder))]

namespace Rook.Desktop.App.Headless.Tests;

/// <summary>Headless Avalonia application builder configured with the production App theme and
/// resources. Production composition startup is guarded by the classic desktop lifetime and does
/// not run in headless tests.</summary>
public static class TestAppBuilder
{
    /// <summary>Builds the headless application.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            // Exercise real text metrics and image pixels, including transparent logo padding.
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
