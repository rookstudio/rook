using Re.Host;
using Re.Modules;
using Re.Module.Sdk;

namespace Re.Cli.App;

/// <summary>One module generation for the daemon: the launcher module set plus the scoped plugin
/// host and services those modules registered against. Keeping the host generation-scoped is what
/// lets the daemon drop every module-owned object, not just the assembly load context.</summary>
internal sealed class DaemonModuleHost : IAsyncDisposable
{
    internal sealed record Generation(
        LauncherModuleSet Modules, PluginHost Host, ModuleServices Services);

    private readonly Func<Task<Generation>> _load;
    private Generation? _current;
    private int _disposed;

    public DaemonModuleHost(Generation initial, Func<Task<Generation>> load)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(load);
        _current = initial;
        _load = load;
    }

    /// <summary>The generation a submit resolves against.</summary>
    public LauncherModuleSet Modules =>
        (Volatile.Read(ref _current) ?? throw new ObjectDisposedException(nameof(DaemonModuleHost)))
        .Modules;

    /// <summary>The services the current generation registered; a daemon-owned scheduler reads
    /// its update workflow from here and stops before the generation is released.</summary>
    public ModuleServices Services =>
        (Volatile.Read(ref _current) ?? throw new ObjectDisposedException(nameof(DaemonModuleHost)))
        .Services;

    /// <summary>Loads and activates a fresh generation, swaps it in, then deactivates and unloads
    /// the previous one. A load failure leaves the old handlers serving.</summary>
    public async Task<Generation> ReloadAsync()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var next = await _load().ConfigureAwait(false);
        var previous = Interlocked.Exchange(ref _current, next);
        if (previous is not null)
            await ReleaseAsync(previous).ConfigureAwait(false);
        return next;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        var current = Interlocked.Exchange(ref _current, null);
        if (current is not null)
            await ReleaseAsync(current).ConfigureAwait(false);
    }

    private static async Task ReleaseAsync(Generation generation)
    {
        try
        {
            await generation.Host.DeactivateAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A module's deactivation failure must not keep its assembly context alive.
        }
        finally
        {
            generation.Modules.Dispose();
        }
    }
}
