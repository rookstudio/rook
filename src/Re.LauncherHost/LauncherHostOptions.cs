using Re.Abi;
using Re.Host;
using Re.Platform.Local;

namespace Re.LauncherHost;

/// <summary>Composition options for the launcher host. The executable supplies its platform
/// plugin set through <see cref="ConfigurePlatformPlugins"/> because those command declarations
/// still live in the CLI adapter until Slice S2/S3 moves them; everything else (paths, store,
/// module loading, catalog publication, command surface and daemon generations) is host-owned. Stored
/// reads need no callback; a live daemon probe uses the CLI's typed client without a plugin host.</summary>
internal sealed record LauncherHostOptions
{
    internal static LauncherHostOptions Default { get; } = new();

    internal Action<LauncherComposition>? ConfigurePlatformPlugins { get; init; }

    internal Func<ProductPaths, IExecutionContext, CancellationToken, Task<ProductCommandResult>>?
        ReadDaemonStatus { get; init; }

    /// <summary>The daemon process entry callback supplied by the executable composition. The host
    /// owns bootstrap, recovery startup lease, generation preparation and the shared operation
    /// store; the daemon process implementation owns the listener, sessions and control surface.
    /// The daemon branch refuses to run without it rather than falling back to a legacy wire.</summary>
    internal Func<HostRuntime, CancellationToken, Task<int>>? RunDaemon { get; init; }

    internal Action<LauncherComposition> RequirePlatformPlugins() =>
        ConfigurePlatformPlugins ?? throw new InvalidOperationException(
            "Active CLI composition requires platform plugin registration: "
            + "set LauncherHostOptions.ConfigurePlatformPlugins (for example PlatformComposition.Register).");

    /// <summary>Override for the packaged seed root; tests point it at a synthetic release tree.</summary>
    internal string? BundleRoot { get; init; }

    /// <summary>Test seam for the passive status/library clock.</summary>
    internal Func<DateTimeOffset>? Clock { get; init; }
}
