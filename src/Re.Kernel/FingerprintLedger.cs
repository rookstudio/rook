using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Re.Kernel;

/// <summary>A file's metadata as the filesystem reports it: the only evidence the fingerprint
/// ledger trusts without reopening the file. A cached digest is served only when every field still
/// matches, so any rewrite (new length, new write time, new creation/change time) is re-hashed
/// instead of answered from the record.</summary>
internal readonly record struct FileStamp(long Length, long LastWriteTicks, long CreationTicks);

/// <summary>A durable, best-effort record of what a file at one realm-relative target hashed to.
/// It turns a repeated launch or repair inspection into a metadata comparison instead of re-reading
/// the bytes: a game's several thousand installed files stay cached across observations and
/// across sessions, so a preview no longer hashes a gigabyte to learn nothing changed.
///
/// <para>The record is never authority. It may only short-circuit a fingerprint to a value the realm
/// itself computed for exactly these bytes, and a hit requires the file to still exist with the same
/// length, last-write time and creation/change time. An absent file is a miss, never a cached
/// digest; an unreadable, corrupt or missing ledger is a miss, never a failure. Losing every record
/// costs a full re-hash, never correctness.</para>
///
/// <para>One file per realm root lives under the workspace's projection directory, and the root
/// identity is stored in every row, so two realms that happen to share a relative target can never
/// read each other's digest. The in-memory map is the hot path - a lookup is a dictionary probe plus
/// one stat - and persistence happens on a coalescing background flush, because a SQLite/JSON write
/// per observed file would cost more than hashing the small files it saves.</para>
///
/// <para>Rows and key width are bounded: a hostile or sprawling tree cannot grow the ledger without
/// limit. At the cap the least-recently-used eighth is dropped, so continued observation keeps the
/// working set rather than thrashing.</para></summary>
internal sealed class FingerprintLedger
{
    /// <summary>Most rows one ledger retains; a modded install fits comfortably below this.</summary>
    public const int DefaultMaxRows = 65_536;

    /// <summary>Longest target spelling recorded. A longer key still hashes correctly, it is only
    /// not cached, which bounds a single row from a pathologically named file.</summary>
    private const int MaxTargetChars = 1_024;

    /// <summary>A ledger larger than this is treated as unreadable rather than loaded, so a corrupt
    /// or hostile file cannot force unbounded allocation.</summary>
    private const long MaxLedgerBytes = 64L << 20;

    /// <summary>How long the background writer waits for more rows before writing one snapshot.</summary>
    private static readonly TimeSpan FlushDelay = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _root;
    private readonly string? _directory;
    private readonly string _ledgerPath;
    private readonly int _maxRows;
    private readonly ConcurrentDictionary<Key, Row> _rows = new();
    private readonly object _persistGate = new();
    private int _dirty;
    private int _scheduled;
    private long _hits;

    /// <summary>Opens the ledger for one realm root. A null directory keeps the accelerator in
    /// memory only, so a realm without a projection directory still benefits within a session but
    /// persists nothing - the fail-safe default.</summary>
    /// <param name="directory">Directory holding this realm's ledger file, or null for memory only.</param>
    /// <param name="root">Canonical realm root; its identity is stored in every row.</param>
    /// <param name="maxRows">Most rows retained, for tests and callers that want a tighter bound.</param>
    public FingerprintLedger(string? directory, string root, int maxRows = DefaultMaxRows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);
        _root = root;
        _maxRows = maxRows;

        string? usable = null;
        if (directory is not null)
        {
            try
            {
                Directory.CreateDirectory(directory);
                usable = directory;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A ledger that cannot be persisted is only a slower launch; the in-memory cache
                // still answers within this session.
            }
        }

        _directory = usable;
        _ledgerPath = usable is null
            ? string.Empty
            : Path.Combine(usable, $"content-{Identity(root)}.json");
        if (usable is not null)
            Load();
    }

    /// <summary>The file this ledger persists to; empty when it is memory-only. Exposed to the
    /// kernel's tests so a corrupt-ledger check can target the real file.</summary>
    public string LedgerPath => _ledgerPath;

    /// <summary>Rows currently held.</summary>
    public int Count => _rows.Count;

    /// <summary>Lookups answered from a record, which is what a test uses to tell a cache hit from
    /// a coincidentally equal re-hash.</summary>
    public long Hits => Interlocked.Read(ref _hits);

    /// <summary>The digest recorded for exactly this target, algorithm and file metadata, or false
    /// when the file is new, changed, or was never observed. A hit refreshes the row's last-used
    /// time so eviction favours the live working set.</summary>
    public bool TryGet(string target, string algorithm, FileStamp stamp, out string digest)
    {
        digest = string.Empty;
        var key = new Key(target, algorithm);
        if (!_rows.TryGetValue(key, out var row)
            || row.Length != stamp.Length
            || row.WriteTicks != stamp.LastWriteTicks
            || row.CreationTicks != stamp.CreationTicks)
        {
            return false;
        }

        _rows[key] = row with { UsedTicks = DateTime.UtcNow.Ticks };
        Interlocked.Increment(ref _hits);
        digest = row.Digest;
        return true;
    }

    /// <summary>Records the digest a file with exactly this metadata hashed to, replacing any earlier
    /// row. A key that cannot be stored (too long) simply is not cached; correctness does not
    /// depend on this succeeding.</summary>
    public void Record(string target, string algorithm, FileStamp stamp, string digest)
    {
        if (target.Length is 0 or > MaxTargetChars || !BlobId.Knows(algorithm))
            return;

        var key = new Key(target, algorithm);
        if (!_rows.ContainsKey(key) && _rows.Count >= _maxRows)
            EvictOldest();

        _rows[key] = new Row(
            _root, target, algorithm, stamp.Length, stamp.LastWriteTicks,
            stamp.CreationTicks, DateTime.UtcNow.Ticks, digest);
        MarkDirty();
    }

    /// <summary>Drops every record for this target. A write, rename or delete the realm performs must
    /// never leave a record that would answer for the bytes it replaced; the metadata guard would
    /// normally catch that, but the realm knows the mutation happened, so it says so rather than
    /// relying on the guard.</summary>
    public void Invalidate(string target)
    {
        var removed = false;
        foreach (var algorithm in BlobId.Algorithms)
            removed |= _rows.TryRemove(new Key(target, algorithm), out _);
        if (removed)
            MarkDirty();
    }

    /// <summary>Persists the current map now, coalescing with any background flush. Called by tests
    /// before opening a second realm over the same directories; ordinary callers never need it,
    /// because the background flush eventually writes the same snapshot.</summary>
    public Task FlushAsync()
    {
        Persist();
        return Task.CompletedTask;
    }

    private void Load()
    {
        try
        {
            var info = new FileInfo(_ledgerPath);
            if (!info.Exists || info.Length > MaxLedgerBytes)
                return;

            var rows = JsonSerializer.Deserialize<List<Row>>(
                File.ReadAllBytes(_ledgerPath), Json);
            if (rows is null)
                return;

            foreach (var row in rows)
            {
                if (row is null
                    || row.Target is null
                    || row.Algorithm is null
                    || row.Digest is null
                    || !string.Equals(row.Root, _root, StringComparison.Ordinal)
                    || row.Target.Length is 0 or > MaxTargetChars
                    || row.Length < 0
                    || !BlobId.TryParse($"{row.Algorithm}:{row.Digest}", out _))
                {
                    continue;
                }

                if (_rows.Count >= _maxRows)
                    break;
                _rows.TryAdd(new Key(row.Target, row.Algorithm), row);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // A corrupt or unreadable ledger is a miss: every observation below re-hashes, which is
            // exactly what a realm without a ledger does.
            _rows.Clear();
        }
    }

    private void EvictOldest()
    {
        var victims = _rows
            .OrderBy(pair => pair.Value.UsedTicks)
            .Take(Math.Max(1, _maxRows / 8))
            .Select(pair => pair.Key)
            .ToArray();
        foreach (var victim in victims)
            _rows.TryRemove(victim, out _);
    }

    private void MarkDirty()
    {
        if (_directory is null)
            return;

        Interlocked.Exchange(ref _dirty, 1);
        if (Interlocked.CompareExchange(ref _scheduled, 1, 0) != 0)
            return;
        _ = Task.Run(FlushLoopAsync);
    }

    /// <summary>Writes one snapshot per quiet window rather than one write per observed file. The
    /// snapshot is the whole map, so a change that lands during a write is picked up by the next
    /// iteration instead of being dropped.</summary>
    private async Task FlushLoopAsync()
    {
        try
        {
            while (Interlocked.Exchange(ref _dirty, 0) == 1)
            {
                await Task.Delay(FlushDelay).ConfigureAwait(false);
                Persist();
            }
        }
        finally
        {
            Volatile.Write(ref _scheduled, 0);
            if (Volatile.Read(ref _dirty) != 0)
                MarkDirty();
        }
    }

    private void Persist()
    {
        if (_directory is null)
            return;

        lock (_persistGate)
        {
            var pending = _ledgerPath + ".pending";
            try
            {
                var rows = _rows.Values.ToArray();
                using (var file = new FileStream(
                    pending, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    JsonSerializer.Serialize(file, rows, Json);
                    file.Flush(flushToDisk: true);
                }

                File.Move(pending, _ledgerPath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                          or NotSupportedException)
            {
                try
                {
                    File.Delete(pending);
                }
                catch (Exception cleanup) when (cleanup is IOException
                                                    or UnauthorizedAccessException)
                {
                    // A leftover pending file is noise the next snapshot overwrites.
                }
            }
        }
    }

    private static string Identity(string root) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16];

    private readonly record struct Key(string Target, string Algorithm);

    private sealed record Row(
        string Root,
        string Target,
        string Algorithm,
        long Length,
        long WriteTicks,
        long CreationTicks,
        long UsedTicks,
        string Digest);
}
