using System.Runtime.CompilerServices;
using Re.Abi;

namespace Re.Testing;

/// <summary>In-memory <see cref="IStore"/> backed by a dictionary keyed by <see cref="EntityRef"/>.
/// Reads cast to the requested type; a stored value of a different type reads as null.</summary>
public sealed class InMemoryStore : IStore
{
    private readonly Dictionary<EntityRef, object> _values = new();

    /// <summary>Reads <typeparamref name="T"/> at <paramref name="entity"/>; null when absent or
    /// of a different stored type.</summary>
    public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        if (_values.TryGetValue(entity, out var value) && value is T typed)
            return Task.FromResult<T?>(typed);

        return Task.FromResult<T?>(null);
    }

    /// <summary>Stores <paramref name="value"/> at <paramref name="entity"/>.</summary>
    public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
    {
        _values[entity] = value;
        return Task.CompletedTask;
    }

    /// <summary>Deletes <paramref name="entity"/>; true if it existed.</summary>
    public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
        => Task.FromResult(_values.Remove(entity));

    /// <summary>Enumerates every stored entity whose value is <typeparamref name="T"/>.</summary>
    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
        [EnumeratorCancellation] CancellationToken ct = default) where T : class
    {
        foreach (var (entity, value) in _values)
        {
            if (value is T typed)
                yield return (entity, typed);
        }

        await Task.CompletedTask;
    }
}