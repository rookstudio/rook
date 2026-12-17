using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.LauncherHost;

/// <summary>Process-local event bus; durable product state belongs to the platform store, while
/// subscriptions exist only for the lifetime of the process that registered them.</summary>
internal sealed class AppEvents : IEvents
{
    private readonly object _gate = new();
    private readonly List<Subscription> _subscriptions = [];
    private readonly ILogger _logger;

    public AppEvents(ILogger? logger = null) => _logger = logger ?? NullLogger.Instance;

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new Subscription(
            typeof(TEvent),
            args => handler((TEvent)args[0], (CancellationToken)args[1]));
        lock (_gate)
            _subscriptions.Add(subscription);
        return new Handle(this, subscription);
    }

    public async Task PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default)
        where TEvent : class
    {
        Subscription[] subscriptions;
        lock (_gate)
            subscriptions = _subscriptions.Where(item => item.EventType == typeof(TEvent)).ToArray();

        foreach (var subscription in subscriptions)
        {
            try
            {
                await subscription.Handler([evt, ct]).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Event handler for {Event} threw", typeof(TEvent).Name);
            }
        }
    }

    private void Remove(Subscription subscription)
    {
        lock (_gate)
            _subscriptions.Remove(subscription);
    }

    private sealed record Subscription(Type EventType, Func<object[], Task> Handler);

    private sealed class Handle(AppEvents owner, Subscription subscription) : IDisposable
    {
        public void Dispose() => owner.Remove(subscription);
    }
}
