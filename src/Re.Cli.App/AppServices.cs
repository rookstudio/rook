using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.Cli.App.InMemory;

/// <summary>Temporary app-local in-memory platform services so the CLI runs stand-alone before
/// the real store/events/jobs/secret-vault platform-services slice lands. These deliberately do
/// NOT reuse Re.Testing — that package is the plugin-conformance host for the SDK, not a binhary
/// dependency of the production app.</summary>

/// <summary>In-memory <see cref="IStore"/> keyed by <see cref="EntityRef"/>; reads cast to the
/// requested type, a differently-typed value reads as null.</summary>
public sealed class AppStore : IStore
{
    private readonly Dictionary<EntityRef, object> _values = new();
    public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_values.TryGetValue(entity, out var v) && v is T t ? t : null);
    }
    public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        _values[entity] = value;
        return Task.CompletedTask;
    }
    public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_values.Remove(entity));
    }
    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>([EnumeratorCancellation] CancellationToken ct = default) where T : class
    {
        foreach (var (entity, value) in _values)
        {
            ct.ThrowIfCancellationRequested();
            if (value is T t)
                yield return (entity, t);
            await Task.CompletedTask;
        }
    }
}

/// <summary>In-memory <see cref="IEvents"/>; a handler exception is isolated and logged.</summary>
public sealed class AppEvents : IEvents
{
    private readonly List<Subscription> _subscriptions = new();
    private readonly ILogger _logger;
    public AppEvents(ILogger? logger = null) => _logger = logger ?? NullLogger.Instance;
    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : class
    {
        var s = new Subscription(typeof(TEvent), args => handler((TEvent)args[0], (CancellationToken)args[1]));
        _subscriptions.Add(s);
        return new Handle(this, s);
    }
    public async Task PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default) where TEvent : class
    {
        foreach (var s in _subscriptions.Where(s => s.EventType == typeof(TEvent)).ToArray())
        {
            try { await s.Handler(new object[] { evt, ct }); }
            catch (Exception ex) { _logger.LogError(ex, "Event handler for {Event} threw", typeof(TEvent).Name); }
        }
    }
    private void Remove(Subscription s) => _subscriptions.Remove(s);
    private sealed record Subscription(Type EventType, Func<object[], Task> Handler);
    private sealed class Handle : IDisposable
    {
        private readonly AppEvents _owner; private readonly Subscription _s;
        public Handle(AppEvents o, Subscription s) { _owner = o; _s = s; }
        public void Dispose() => _owner.Remove(_s);
    }
}

/// <summary>In-memory <see cref="IJobs"/>: runs inline with a stub context.</summary>
public sealed class AppJobs : IJobs
{
    public Task<T> RunAsync<T>(string title, Func<IJobContext, CancellationToken, Task<T>> work, CancellationToken ct = default)
        => work(new JobContextStub(), ct);
    private sealed class JobContextStub : IJobContext
    {
        public JobId Id { get; } = new(Guid.NewGuid().ToString("N"));
        public ILogger Log { get; } = NullLogger.Instance;
        public void Report(JobProgress progress) { }
        public IJobContext Child(string title, double weight = 1.0) => this;
    }
}

/// <summary>In-memory <see cref="ISecretVault"/>: opaque refs over a dictionary.</summary>
public sealed class AppSecrets : ISecretVault
{
    private readonly Dictionary<SecretRef, string> _values = new();
    public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var r = new SecretRef(Guid.NewGuid().ToString("N"));
        _values[r] = value;
        return Task.FromResult(r);
    }
    public Task<T> UseAsync<T>(SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var value = _values.TryGetValue(reference, out var v) ? v : throw new InvalidOperationException($"Unknown secret {reference}");
        return use(value);
    }
    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _values.Remove(reference);
        return Task.CompletedTask;
    }
}