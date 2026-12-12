using Re.Abi;
using Re.Kernel;
using Re.Product;

namespace Re.Application.Saving;

/// <summary>Durable manifests for save snapshots. The bytes are the content store's; this only
/// owns the record that maps each target back to its blob. One platform component holds every
/// game's manifests, distinguished by game and instance id, so a game never registers a second
/// component just to keep restore points.</summary>
public sealed class SaveSnapshotStore(IStore store)
{
    private readonly IStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Writes one completed manifest under its durable key.</summary>
    public Task SaveAsync(SaveSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return _store.SetAsync(Entity(snapshot.Id), snapshot, ct);
    }

    /// <summary>Reads one manifest by its full <c>{gameId}:{instanceId}:{snapshotId}</c> key.</summary>
    public Task<SaveSnapshot?> GetAsync(string id, CancellationToken ct = default) =>
        _store.GetAsync<SaveSnapshot>(Entity(id), ct);

    /// <summary>Lists one game instance's snapshots, newest capture first.</summary>
    public async Task<IReadOnlyList<SaveSnapshot>> ListAsync(
        string gameId,
        string instanceId,
        CancellationToken ct = default)
    {
        var snapshots = new List<SaveSnapshot>();
        await foreach (var (_, snapshot) in _store.QueryAsync<SaveSnapshot>(ct))
        {
            if (string.Equals(snapshot.GameId, gameId, StringComparison.Ordinal)
                && string.Equals(snapshot.InstanceId, instanceId, StringComparison.Ordinal))
            {
                snapshots.Add(snapshot);
            }
        }

        return snapshots
            .OrderByDescending(snapshot => snapshot.CreatedUtc, StringComparer.Ordinal)
            .ThenBy(snapshot => snapshot.SnapshotId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Deletes one manifest. True if it existed. The blobs it referenced stay addressable
    /// until a content-store collection reclaims those no manifest names.</summary>
    public Task<bool> DeleteAsync(string id, CancellationToken ct = default) =>
        _store.DeleteAsync<SaveSnapshot>(Entity(id), ct);

    /// <summary>The stable key shared by the manifest and its commands.</summary>
    public static string Key(string gameId, string instanceId, string snapshotId) =>
        $"{gameId}:{instanceId}:{snapshotId}";

    private static EntityRef Entity(string id) => new(SaveSnapshot.ComponentId, id);
}

/// <summary>Captures, lists, restores and prunes save snapshots for any game that implements
/// <see cref="ISaveGame"/>. The game declares absolute roots and exclusions; this engine owns the
/// content-addressed copy, the manifest, confirmation, safety snapshot, retention and restore
/// confinement. A restore never trusts a stored absolute path: it resolves every manifest target
/// against the roots the game returns now, so a stale or crafted manifest cannot write elsewhere.</summary>
public sealed class SaveSnapshotWorkflow
{
    private const string Algorithm = "sha256";
    private readonly Func<IStore> _store;
    private readonly KernelWorkspace _workspace;

    /// <summary>Creates the engine over a live store accessor, so a module can construct it before
    /// activation and still write to the store the host binds later.</summary>
    public SaveSnapshotWorkflow(Func<IStore> store, KernelWorkspace? workspace = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _workspace = workspace ?? KernelWorkspace.Default();
    }

    /// <summary>Creates the engine over one store instance.</summary>
    public SaveSnapshotWorkflow(IStore store, KernelWorkspace? workspace = null)
        : this(() => store, workspace)
    {
    }

    /// <summary>Captures every file under the save set's roots into the content store and records
    /// a manifest. Existing snapshots beyond the set's retention are pruned; their blobs remain
    /// until a content-store collection reclaims them.</summary>
    public async Task<SaveCapture> CaptureAsync(
        ISaveGame game,
        string instanceId,
        string? label = null,
        bool automatic = false,
        CancellationToken ct = default)
    {
        var set = await SetAsync(game, instanceId, ct).ConfigureAwait(false);
        return await CaptureCoreAsync(set, label, automatic, prune: true, ct).ConfigureAwait(false);
    }

    /// <summary>Lists one instance's snapshots, newest first, after validating the save set.</summary>
    public async Task<IReadOnlyList<SaveSnapshot>> ListAsync(
        ISaveGame game,
        string instanceId,
        CancellationToken ct = default)
    {
        var set = await SetAsync(game, instanceId, ct).ConfigureAwait(false);
        return await Snapshots.ListAsync(set.GameId, set.InstanceId, ct).ConfigureAwait(false);
    }

    /// <summary>Reads one snapshot, or null when it does not exist for this game instance.</summary>
    public async Task<SaveSnapshot?> GetAsync(
        ISaveGame game,
        string instanceId,
        string snapshotId,
        CancellationToken ct = default)
    {
        var set = await SetAsync(game, instanceId, ct).ConfigureAwait(false);
        return await Snapshots.GetAsync(
            SaveSnapshotStore.Key(set.GameId, set.InstanceId, snapshotId), ct).ConfigureAwait(false);
    }

    /// <summary>Restores one snapshot into the roots the game currently declares. A confirmed
    /// restore takes an automatic safety snapshot first and then writes the captured bytes; a
    /// manifest whose blobs are missing is refused before anything is overwritten.</summary>
    public async Task<SaveRestore> RestoreAsync(
        ISaveGame game,
        string instanceId,
        string snapshotId,
        bool confirmed = false,
        CancellationToken ct = default)
    {
        var set = await SetAsync(game, instanceId, ct).ConfigureAwait(false);
        var key = SaveSnapshotStore.Key(set.GameId, set.InstanceId, snapshotId);
        var snapshot = await Snapshots.GetAsync(key, ct).ConfigureAwait(false)
            ?? throw new SaveException(
                SaveErrorCodes.NoSnapshot,
                $"Instance '{set.InstanceId}' has no snapshot '{snapshotId}'.");

        var content = new ContentStore(
            _workspace.StoreRoots, _workspace.StoreCapacities ?? [], maxBlobBytes: null);
        var missing = snapshot.Entries
            .Where(entry => !BlobId.TryParse(entry.Blob, out var id) || !content.Has(id))
            .ToArray();
        if (missing.Length != 0)
        {
            throw new SaveException(
                SaveErrorCodes.IncompleteSnapshot,
                $"Snapshot '{snapshotId}' cannot be restored: {missing.Length} of its "
                + $"{snapshot.Entries.Count} file(s) are no longer in the content store.");
        }

        if (!confirmed)
        {
            throw new SaveException(
                SaveErrorCodes.ConfirmationRequired,
                $"Restoring '{snapshotId}' overwrites the current save data of instance "
                + $"'{set.InstanceId}' with the snapshot's {snapshot.Entries.Count} file(s); "
                + "re-run with --yes to proceed. A snapshot of the current state is taken first, "
                + "so a restore is itself reversible.");
        }

        // Capture before overwriting, with pruning deferred: a small retention must not delete the
        // very snapshot being restored before its bytes have been read back.
        var safety = await CaptureCoreAsync(
            set, $"before restore of {snapshotId}", automatic: true, prune: false, ct)
            .ConfigureAwait(false);

        var restored = 0;
        foreach (var entry in snapshot.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var target = ResolveTarget(set, entry.Target);
            content.Materialize(
                BlobId.Parse(entry.Blob), target, MaterializationPolicy.Default);
            restored++;
        }

        await PruneAsync(set, ct).ConfigureAwait(false);
        return new SaveRestore(
            set.GameId, set.InstanceId, snapshot.SnapshotId, restored,
            safety.Snapshot.SnapshotId);
    }

    /// <summary>Deletes one snapshot manifest. The operation is gated by <paramref name="confirmed"/>
    /// because forgetting a restore point is destructive even though the bytes remain.</summary>
    public async Task<SaveSnapshot> DeleteAsync(
        ISaveGame game,
        string instanceId,
        string snapshotId,
        bool confirmed = false,
        CancellationToken ct = default)
    {
        var set = await SetAsync(game, instanceId, ct).ConfigureAwait(false);
        var key = SaveSnapshotStore.Key(set.GameId, set.InstanceId, snapshotId);
        var snapshot = await Snapshots.GetAsync(key, ct).ConfigureAwait(false)
            ?? throw new SaveException(
                SaveErrorCodes.NoSnapshot,
                $"Instance '{set.InstanceId}' has no snapshot '{snapshotId}'.");

        if (!confirmed)
        {
            throw new SaveException(
                SaveErrorCodes.ConfirmationRequired,
                $"Deleting '{snapshotId}' forgets this restore point for instance "
                + $"'{set.InstanceId}'; re-run with --yes. The captured bytes stay in the content "
                + "store until a collection reclaims them.");
        }

        await Snapshots.DeleteAsync(key, ct).ConfigureAwait(false);
        return snapshot;
    }

    private SaveSnapshotStore Snapshots => new(_store());

    private async Task<SaveSet> SetAsync(
        ISaveGame game,
        string instanceId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var set = await game.GetAsync(instanceId, ct).ConfigureAwait(false)
            ?? throw new SaveException(
                SaveErrorCodes.NoSaveSet,
                $"Game '{game.GameId}' has no save set for instance '{instanceId}'.");
        Validate(set);
        if (!string.Equals(set.GameId, game.GameId, StringComparison.Ordinal))
        {
            throw new SaveException(
                SaveErrorCodes.InvalidSaveSet,
                $"Save set game id '{set.GameId}' does not match capability '{game.GameId}'.");
        }

        return set;
    }

    private static void Validate(SaveSet set)
    {
        if (string.IsNullOrWhiteSpace(set.GameId)
            || !string.Equals(set.GameId, set.GameId.Trim(), StringComparison.Ordinal))
        {
            throw new SaveException(
                SaveErrorCodes.InvalidSaveSet, "A save set must declare a non-empty game id.");
        }

        if (string.IsNullOrWhiteSpace(set.InstanceId))
        {
            throw new SaveException(
                SaveErrorCodes.InvalidSaveSet, "A save set must declare a non-empty instance id.");
        }

        if (set.Roots is null || set.Roots.Count == 0)
        {
            throw new SaveException(
                SaveErrorCodes.InvalidSaveSet, "A save set must declare at least one root.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in set.Roots)
        {
            if (root is null || string.IsNullOrWhiteSpace(root.Id))
            {
                throw new SaveException(
                    SaveErrorCodes.InvalidSaveSet,
                    "A save root id must be non-empty.");
            }

            if (!ids.Add(root.Id))
            {
                throw new SaveException(
                    SaveErrorCodes.InvalidSaveSet,
                    $"Save root id '{root.Id}' is declared twice.");
            }

            if (root.Path is null || !Path.IsPathFullyQualified(root.Path))
            {
                throw new SaveException(
                    SaveErrorCodes.InvalidSaveSet,
                    $"Save root '{root.Id}' must be an absolute path.");
            }
        }

        if (set.Retention < 1)
        {
            throw new SaveException(
                SaveErrorCodes.InvalidSaveSet, "Save retention must keep at least one snapshot.");
        }
    }

    private async Task<SaveCapture> CaptureCoreAsync(
        SaveSet set,
        string? label,
        bool automatic,
        bool prune,
        CancellationToken ct)
    {
        var content = new ContentStore(
            _workspace.StoreRoots, _workspace.StoreCapacities ?? [], maxBlobBytes: null);
        var entries = new List<SaveSnapshotEntry>();
        foreach (var root in set.Roots)
        {
            if (!Directory.Exists(root.Path))
                continue;

            foreach (var file in Directory.EnumerateFiles(
                         root.Path, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root.Path, file).Replace(
                    Path.DirectorySeparatorChar, '/');
                if (Excluded(set, root.Id, relative))
                    continue;

                var blob = await AdmitCopyAsync(content, file, ct).ConfigureAwait(false);
                entries.Add(new SaveSnapshotEntry(
                    $"{root.Id}/{relative}", blob.ToString(), new FileInfo(file).Length));
            }
        }

        var snapshotId = NewSnapshotId();
        var snapshot = new SaveSnapshot
        {
            Id = SaveSnapshotStore.Key(set.GameId, set.InstanceId, snapshotId),
            GameId = set.GameId,
            InstanceId = set.InstanceId,
            SnapshotId = snapshotId,
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
            CreatedUtc = DateTimeOffset.UtcNow.ToString("O"),
            GameVersion = set.GameVersion,
            Entries = entries.OrderBy(entry => entry.Target, StringComparer.Ordinal).ToArray(),
            Automatic = automatic,
        };
        await Snapshots.SaveAsync(snapshot, ct).ConfigureAwait(false);
        var pruned = prune ? await PruneAsync(set, ct).ConfigureAwait(false) : 0;
        return new SaveCapture(snapshot, pruned);
    }

    private async Task<int> PruneAsync(SaveSet set, CancellationToken ct)
    {
        var snapshots = await Snapshots.ListAsync(set.GameId, set.InstanceId, ct)
            .ConfigureAwait(false);
        if (snapshots.Count <= set.Retention)
            return 0;

        var pruned = 0;
        foreach (var snapshot in snapshots.Skip(set.Retention))
        {
            if (await Snapshots.DeleteAsync(snapshot.Id, ct).ConfigureAwait(false))
                pruned++;
        }

        return pruned;
    }

    private static bool Excluded(SaveSet set, string rootId, string relative)
    {
        foreach (var exclusion in set.Excluded)
        {
            if (!string.Equals(exclusion.RootId, rootId, StringComparison.Ordinal))
                continue;
            var path = exclusion.RelativePath.Replace('\\', '/').Trim('/');
            if (path.Length == 0
                || string.Equals(relative, path, StringComparison.Ordinal)
                || relative.StartsWith(path + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveTarget(SaveSet set, string target)
    {
        foreach (var root in set.Roots.OrderByDescending(root => root.Id.Length))
        {
            if (!string.Equals(target, root.Id, StringComparison.Ordinal)
                && !target.StartsWith(root.Id + "/", StringComparison.Ordinal))
            {
                continue;
            }

            var relative = target[root.Id.Length..].TrimStart('/');
            var rootPath = Path.GetFullPath(root.Path);
            var full = Path.GetFullPath(Path.Combine(
                rootPath, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (full == rootPath
                || full.StartsWith(rootPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return full;
            }

            break;
        }

        throw new SaveException(
            SaveErrorCodes.TargetOutsideRoots,
            $"Refusing to restore '{target}': it does not resolve inside any current save root.");
    }

    /// <summary>Digests a file and, only when the store does not already hold those bytes, copies
    /// it into a staged file the store then admits. The original is a person's live save, never
    /// consumed; identical files across snapshots are stored once.</summary>
    private async Task<BlobId> AdmitCopyAsync(
        ContentStore store,
        string path,
        CancellationToken ct)
    {
        var id = await ContentStore.DigestAsync(path, Algorithm, ct).ConfigureAwait(false);
        if (store.Has(id))
            return id;

        Directory.CreateDirectory(_workspace.Stage);
        var staged = Path.Combine(_workspace.Stage, "snapshot-" + Guid.NewGuid().ToString("N"));
        File.Copy(path, staged);
        try
        {
            return await store.AdmitAsync(staged, Algorithm, ct).ConfigureAwait(false);
        }
        catch
        {
            if (File.Exists(staged))
                File.Delete(staged);
            throw;
        }
    }

    // A snapshot id is the capture instant plus a short random tail, so two snapshots in one second
    // still get distinct ids and a listing sorts them by their ISO timestamp regardless.
    private static string NewSnapshotId() =>
        DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];
}
