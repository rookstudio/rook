using System.Collections.Concurrent;

namespace Re.GameKit;

/// <summary>A small in-memory TTL cache for artifact metadata and measurements. Entries are owned
/// by the process; a restart starts cold. Callers choose the key and lifetime, so the same cache
/// serves mirror index text and speed-test results without knowing either provider.</summary>
public sealed class ArtifactCache
{
    private readonly ConcurrentDictionary<string, Entry> _entries =
        new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    /// <summary>Creates a cache over the process clock, or a supplied one for tests.</summary>
    public ArtifactCache(TimeProvider? time = null) =>
        _time = time ?? TimeProvider.System;

    /// <summary>Reads a live value of <typeparamref name="T"/>. An expired or wrong-typed entry is
    /// removed and reads as a miss.</summary>
    public bool TryGet<T>(string key, out T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (_entries.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresAt > _time.GetUtcNow() && entry.Value is T typed)
            {
                value = typed;
                return true;
            }
            _entries.TryRemove(key, out _);
        }
        value = default!;
        return false;
    }

    /// <summary>Stores a value for <paramref name="lifetime"/>. A non-positive lifetime removes the
    /// key instead of storing an already-dead entry.</summary>
    public void Set<T>(string key, T value, TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        if (lifetime <= TimeSpan.Zero)
        {
            Remove(key);
            return;
        }
        _entries[key] = new Entry(value, _time.GetUtcNow() + lifetime);
    }

    /// <summary>Drops one key.</summary>
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _entries.TryRemove(key, out _);
    }

    /// <summary>Drops every key beginning with <paramref name="prefix"/>.</summary>
    public void RemovePrefix(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        foreach (var key in _entries.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
                _entries.TryRemove(key, out _);
        }
    }

    /// <summary>Drops every key.</summary>
    public void Clear() => _entries.Clear();

    private sealed record Entry(object Value, DateTimeOffset ExpiresAt);
}
