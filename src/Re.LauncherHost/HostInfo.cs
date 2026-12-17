using Re.Platform;
using Re.Platform.Local;

namespace Re.LauncherHost;

/// <summary>The composition root's answer to <see cref="IHostInfo"/>. The executable is resolved
/// once, before modules register, so a development module can re-enter the same launcher instead of
/// discovering a different binary on PATH.</summary>
internal sealed class HostInfo(
    string executable,
    ProductPaths paths,
    bool isDaemon) : IHostInfo
{
    public string Executable { get; } = executable;

    public string BaseDirectory { get; } = Path.GetFullPath(AppContext.BaseDirectory);

    public string ProductData => paths.Data;

    public string? ActiveRoot => paths.ProfileRoot ?? paths.PortableRoot;

    public string DaemonSocket => paths.DaemonSocket;

    public bool IsDaemon => isDaemon;
}
