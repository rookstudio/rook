using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.Core.Tests.Support;

/// <summary>Atomic in-memory preference store for navigator and concurrency tests.</summary>
internal sealed class InMemoryPreferencesStore : IDesktopPreferencesStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DesktopPreferences _current = new();
    private int _loads;
    private int _saves;
    private int _updates;

    public int LoadCalls => Volatile.Read(ref _loads);
    public int SaveCalls => Volatile.Read(ref _saves);
    public int UpdateCalls => Volatile.Read(ref _updates);

    public Task<DesktopPreferences> LoadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _loads);
        return Task.FromResult(Volatile.Read(ref _current));
    }

    public async Task SaveAsync(DesktopPreferences preferences, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Interlocked.Increment(ref _saves);
            await Task.Yield();
            Volatile.Write(ref _current, preferences);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DesktopPreferences> UpdateAsync(
        Func<DesktopPreferences, DesktopPreferences> update,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Interlocked.Increment(ref _updates);
            var current = Volatile.Read(ref _current);
            var updated = update(current)
                ?? throw new InvalidOperationException("The preferences update returned null.");
            await Task.Yield();
            Volatile.Write(ref _current, updated);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }
}
