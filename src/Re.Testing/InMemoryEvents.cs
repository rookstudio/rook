using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.Testing;

/// <summary>In-memory <see cref="IEvents"/>. A handler exception is isolated and logged — it never
/// propagates to the publisher.</summary>
public sealed class InMemoryEvents : IEvents
{
    private readonly List<Subscription> _subscriptions = new();
    private readonly ILogger _logger;

    /// <summary>Creates an empty event bus; <paramref name="logger"/> (if any) receives isolated
    /// handler exceptions.</summary>
    public InMemoryEvents(ILogger? logger = null) => _logger = logger ?? NullLogger.Instance;

    /// <summary>Registers <paramref name="handler"/> for <typeparamref name="TEvent"/>; the
    /// returned handle unsubscribes.</summary>
    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : class
    {
        var subscription = new Subscription(typeof(TEvent), args =>
        {
            var argsArray = (object[])args;
            return handler((TEvent)argsArray[0], (CancellationToken)argsArray[1]);
        });
        _subscriptions.Add(subscription);
        return new UnsubscribeHandle(this, subscription);
    }

    /// <summary>Fans <paramref name="evt"/> out to every subscribed handler; a throwing handler
    /// is isolated and logged.</summary>
    public async Task PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default) where TEvent : class
    {
        foreach (var subscription in _subscriptions.Where(s => s.EventType == typeof(TEvent)).ToArray())
        {
            try
            {
                await subscription.Handler(new object[] { evt, ct });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Event handler for {Event} threw", typeof(TEvent).Name);
            }
        }
    }

    private void Unsubscribe(Subscription subscription) => _subscriptions.Remove(subscription);

    private sealed record Subscription(Type EventType, Func<object[], Task> Handler);

    private sealed class UnsubscribeHandle : IDisposable
    {
        private readonly InMemoryEvents _owner;
        private readonly Subscription _subscription;

        public UnsubscribeHandle(InMemoryEvents owner, Subscription subscription)
        {
            _owner = owner;
            _subscription = subscription;
        }

        public void Dispose() => _owner.Unsubscribe(_subscription);
    }
}