using Re.Abi;

namespace Re.Host;

/// <summary>Per-plugin view of the platform event bus. Subscriptions are tracked against the
/// owning plugin so deactivation can tear them all down — a deactivated plugin never receives
/// events (§7 of the design doc).</summary>
internal sealed class PluginEvents : IEvents
{
    private readonly PluginHost _host;
    private readonly PluginId _plugin;

    public PluginEvents(PluginHost host, PluginId plugin)
    {
        _host = host;
        _plugin = plugin;
    }

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : class
        => _host.SubscribeEvents(_plugin, handler);

    public Task PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default) where TEvent : class
        => _host.Publish(_plugin, evt, ct);
}