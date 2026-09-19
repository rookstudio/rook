using System.Runtime.CompilerServices;
using Re.Abi;

namespace Re.Accounts.Minecraft.Tests;

internal sealed class MemoryStore : IStore
{
    private readonly Dictionary<(EntityRef, Type), object> _values = new();

    public bool FailSet { get; set; }

    public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_values.TryGetValue((entity, typeof(T)), out var value)
            ? (T)value
            : null);
    }

    public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        if (FailSet)
            throw new IOException("Injected metadata write failure.");
        _values[(entity, typeof(T))] = value;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_values.Remove((entity, typeof(T))));
    }

    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
        [EnumeratorCancellation] CancellationToken ct = default) where T : class
    {
        foreach (var ((entity, type), value) in _values.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (type == typeof(T))
                yield return (entity, (T)value);
            await Task.CompletedTask;
        }
    }
}

internal sealed class RecordingVault : ISecretVault
{
    private readonly Dictionary<SecretRef, string> _values = new();
    private int _next;

    public List<string> Events { get; } = [];
    public bool FailDelete { get; set; }

    public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var reference = new SecretRef($"credential-{++_next}");
        _values[reference] = value;
        Events.Add($"store:{reference.Value}");
        return Task.FromResult(reference);
    }

    public Task<T> UseAsync<T>(
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Events.Add($"use:{reference.Value}");
        return use(_values[reference]);
    }

    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Events.Add($"delete:{reference.Value}");
        if (FailDelete)
            throw new IOException("Injected delete failure.");
        _values.Remove(reference);
        return Task.CompletedTask;
    }

    public bool Contains(SecretRef reference) => _values.ContainsKey(reference);
}

internal sealed class StubProvider(
    Func<MinecraftCredentialBundle, ProviderRefreshResult> refresh)
    : IMinecraftAccountProviderAdapter
{
    public string Provider => MinecraftAccountProviders.Microsoft;

    public Task<ProviderRefreshResult> RefreshAsync(
        MinecraftCredentialBundle current,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(refresh(current));
    }
}
