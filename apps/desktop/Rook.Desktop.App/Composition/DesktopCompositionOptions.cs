using Re.Daemon.Client;
using Re.Product.Api;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Composition;

/// <summary>Explicit composition seams. Production callers leave the fake API/control properties
/// null; only <see cref="DesktopComposition.CreateForTests"/> honors them. Endpoint, launcher and
/// preference overrides let integration tests keep production composition over a real
/// <see cref="DaemonClient"/> while isolating profile, preferences and bundled binary paths.</summary>
public sealed record DesktopCompositionOptions
{
    /// <summary>Startup arguments parsed by <see cref="DesktopStartupOptions"/>.</summary>
    public string[]? StartupArgs { get; init; }

    /// <summary>Whether the daemon may be auto-started when a launcher is available.</summary>
    public bool AutoStart { get; init; } = true;

    /// <summary>Clock used by session, board and state coordinators.</summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>Test seam overriding the launcher resolved from a bundled <c>rl</c>.</summary>
    public IDaemonProcessLauncher? Launcher { get; init; }

    /// <summary>Test seam overriding the bundled <c>rl</c> executable path.</summary>
    public string? BundledLauncherPath { get; init; }

    /// <summary>Test seam overriding the local desktop preferences file path.</summary>
    public string? PreferencesPath { get; init; }

    /// <summary>Test seam overriding the shared daemon endpoint layout.</summary>
    public Re.Product.DaemonEndpointPathInfo? EndpointPaths { get; init; }

    /// <summary>Fake application API honored only by <see cref="DesktopComposition.CreateForTests"/>.</summary>
    public IApplicationApi? ApplicationApi { get; init; }

    /// <summary>Fake daemon control honored only by <see cref="DesktopComposition.CreateForTests"/>.</summary>
    public IDaemonControl? DaemonControl { get; init; }

    /// <summary>Trusted desktop surface factories overriding
    /// <see cref="BundledDesktopSurfaces.Create"/> in tests.</summary>
    public IReadOnlyList<IDesktopSurface>? DesktopSurfaces { get; init; }
}
