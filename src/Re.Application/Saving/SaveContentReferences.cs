using Re.Abi;
using Re.Kernel;
using Re.Product;

namespace Re.Application.Saving;

/// <summary>The platform's durable content references: every blob named by a save-snapshot
/// manifest. A game's store collector unions this set with its own reachable addresses, because a
/// restore point is a live reference even when no installed instance currently materializes it.
/// The union is rebuilt from manifests each time rather than cached, so a deleted snapshot stops
/// pinning its bytes immediately and no stale pin can keep garbage alive.</summary>
public sealed class SaveContentReferences : IContentReferences
{
    private readonly Func<IStore> _store;

    /// <summary>Reads manifests through a live store accessor, matching the save workflow's
    /// composition before the host binds its store.</summary>
    public SaveContentReferences(Func<IStore> store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Reads manifests through one store instance.</summary>
    public SaveContentReferences(IStore store)
        : this(() => store)
    {
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListReferencedAsync(CancellationToken ct = default)
    {
        var references = new SortedSet<string>(StringComparer.Ordinal);
        await foreach (var (_, snapshot) in _store().QueryAsync<SaveSnapshot>(ct))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var entry in snapshot.Entries)
            {
                if (BlobId.TryParse(entry.Blob, out _))
                    references.Add(entry.Blob);
            }
        }
        return [.. references];
    }
}
