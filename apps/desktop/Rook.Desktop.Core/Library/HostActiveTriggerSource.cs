using System.Collections.Frozen;
using Re.Product.Api;

namespace Rook.Desktop.Core.Library;

/// <summary>Toolkit-neutral active trigger source over the typed application API. The shell
/// calls <see cref="RefreshAsync"/> (with <c>refresh</c> when it wants to bypass the host's TTL
/// cache) and then <see cref="LibraryViewModel.RefreshTriggers"/>; reads return the last committed
/// immutable snapshot. Refresh failures propagate without fabricating active triggers. Disposal
/// clears the snapshot and rejects further reads or refreshes.</summary>
public sealed class HostActiveTriggerSource : IActiveTriggerSource, IDisposable
{
    private readonly IApplicationApi _api;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _gate = new();
    private IReadOnlySet<string> _active = FrozenSet<string>.Empty;
    private bool _disposed;

    /// <summary>Creates the source over the typed application API.</summary>
    public HostActiveTriggerSource(IApplicationApi api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
    }

    /// <inheritdoc />
    public IReadOnlySet<string> GetActiveTriggers()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _active;
        }
    }

    /// <summary>Reads one trigger snapshot from the host and atomically replaces the cached
    /// active-trigger set. Cancellation and API failures propagate and leave the previous snapshot
    /// intact; a successful snapshot with no triggers is committed as an empty set.</summary>
    /// <param name="refresh">When true, bypasses a fresh host cache and forces a probe.</param>
    /// <param name="ct">Cancellation token honored while waiting and during the host call.</param>
    /// <returns>The canonical snapshot returned by the host.</returns>
    public async Task<ApplicationInstallTriggerSnapshot> RefreshAsync(
        bool refresh = false,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
                ObjectDisposedException.ThrowIf(_disposed, this);
            var snapshot = await _api.QueryApplicationInstallTriggersAsync(refresh, ct)
                .ConfigureAwait(false);
            if (snapshot is null)
            {
                throw new InvalidOperationException(
                    "The application API returned no application-install trigger snapshot.");
            }
            ct.ThrowIfCancellationRequested();
            var triggers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var trigger in snapshot.Triggers ?? [])
            {
                if (!string.IsNullOrWhiteSpace(trigger))
                    triggers.Add(trigger);
            }
            var frozen = triggers.ToFrozenSet(StringComparer.Ordinal);
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _active = frozen;
            }
            return snapshot;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _active = FrozenSet<string>.Empty;
        }
    }
}
