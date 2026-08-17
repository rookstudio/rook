namespace Re.Abi;

/// <summary>Typed events only; no string topics. A handler exception is isolated and logged, never
/// propagated to the publisher.</summary>
public interface IEvents
{
    /// <summary>Subscribes a handler for <typeparamref name="TEvent"/>. Dispose the handle to
    /// unsubscribe.</summary>
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : class;

    /// <summary>Publishes <paramref name="evt"/> to all subscribed handlers.</summary>
    Task PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default) where TEvent : class;
}