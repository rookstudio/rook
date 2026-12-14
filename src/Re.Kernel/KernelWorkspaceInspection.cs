using System.Text.Json;
using Microsoft.Data.Sqlite;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Read-only access to unfinished effects in a kernel workspace.</summary>
public interface IEffectJournalInspection
{
    /// <summary>Reads intents not closed by a later outcome.</summary>
    Task<IReadOnlyList<JournalEntry>> ReadUnclosedAsync(CancellationToken ct);
}

/// <summary>Read-only access to storage capacity for a kernel workspace.</summary>
public interface IStorageCapacityInspection
{
    /// <summary>Reads available bytes, or null when the platform cannot answer.</summary>
    Task<long?> ReadCapacityAsync(CancellationToken ct);
}

/// <summary>Read-only access to the same-volume materialization assumption for a kernel workspace:
/// whether the content store and the world it serves live on one volume, so a materialization links
/// rather than copies.</summary>
public interface IStorageVolumeInspection
{
    /// <summary>True when the store and world share a volume, false when they are on different
    /// volumes, or null when the platform cannot answer.</summary>
    Task<bool?> ReadStoreSharesWorldVolumeAsync(CancellationToken ct);
}

/// <summary>Read-only physical usage of every configured content-store root, including the soft
/// target that decides whether a root is over budget. A root is never created by this read.</summary>
public interface IStorageTargetInspection
{
    /// <summary>Usage for every configured root, primary first.</summary>
    Task<IReadOnlyList<ContentStoreRootUsage>> ReadRootUsageAsync(CancellationToken ct);
}

/// <summary>Inspects an existing workspace without opening an effect session or creating the
/// workspace when it is absent.</summary>
public sealed class KernelWorkspaceInspection
    : IEffectJournalInspection,
      IStorageCapacityInspection,
      IStorageVolumeInspection,
      IStorageTargetInspection
{
    private readonly string _root;
    private readonly string _journal;
    private readonly string[] _worlds;
    private readonly string _store;
    private readonly string[] _storeRoots;
    private readonly IReadOnlyList<ContentStoreRootCapacity> _storeCapacities;

    /// <summary>Creates an inspector for the exact workspace selected by composition.</summary>
    public KernelWorkspaceInspection(KernelWorkspace workspace)
        : this(workspace, roots: null)
    {
    }

    /// <summary>Creates an inspector that also knows the roots an effect session opens, so the
    /// same-volume answer covers every world a plan can reach and not only
    /// <see cref="KernelWorkspace.World"/>.</summary>
    /// <param name="workspace">The workspace whose journal and store are inspected.</param>
    /// <param name="roots">The declared realm roots, or null for the single workspace world.</param>
    public KernelWorkspaceInspection(KernelWorkspace workspace, IReadOnlyList<KernelRealmRoot>? roots)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _root = Path.GetFullPath(workspace.Root);
        _journal = Path.GetFullPath(workspace.Journal);
        _worlds = (roots ?? [KernelRealmRoot.World(workspace)])
            .Select(root => Path.GetFullPath(root.Path))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        _store = Path.GetFullPath(workspace.Store);
        _storeRoots = [.. workspace.StoreRoots.Select(Path.GetFullPath)];
        _storeCapacities = workspace.StoreCapacities ?? [];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JournalEntry>> ReadUnclosedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(_journal))
            return Array.Empty<JournalEntry>();

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _journal,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);

        // A journal from before realm roots existed has no root column; its rows are the single
        // world they were written for, so the absent column reads as null rather than failing.
        var hasRoot = await HasColumnAsync(connection, "root", ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT seq, operation, step, kind, effects, expected,
                   {(hasRoot ? "root" : "NULL")} FROM journal i
            WHERE i.kind = 0
              AND NOT EXISTS (
                  SELECT 1 FROM journal o
                  WHERE o.step = i.step AND o.kind = 1 AND o.seq > i.seq)
            ORDER BY seq
            """;

        var rows = new List<JournalEntry>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new JournalEntry(
                reader.GetInt64(0),
                new OperationId(reader.GetString(1)),
                new StepId(reader.GetString(2)),
                (JournalKind)reader.GetInt32(3),
                JsonSerializer.Deserialize<List<Effect>>(reader.GetString(4)) ?? [],
                JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(5)) ?? [])
            {
                Root = reader.IsDBNull(6) ? null : reader.GetString(6),
            });
        }

        return rows;
    }

    private static async Task<bool> HasColumnAsync(
        SqliteConnection connection, string name, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(journal)";
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            if (string.Equals(reader.GetString(1), name, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <inheritdoc />
    public Task<long?> ReadCapacityAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult<long?>(
                new DriveInfo(Path.GetPathRoot(_root)!).AvailableFreeSpace);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException)
        {
            return Task.FromResult<long?>(null);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentStoreRootUsage>> ReadRootUsageAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The only consumer compares usage against a soft target. With no targets configured,
        // walking every blob to produce an unused number is pure doctor latency.
        if (_storeCapacities.Count == 0)
            return Task.FromResult<IReadOnlyList<ContentStoreRootUsage>>([]);
        return Task.FromResult(
            ContentStore.OpenExisting(_storeRoots, _storeCapacities).RootUsage());
    }

    /// <inheritdoc />
    public Task<bool?> ReadStoreSharesWorldVolumeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // False as soon as any declared world is on another volume: a materialization into that
        // world can only copy, which a caller treats as a reason to refuse before writing.
        foreach (var world in _worlds)
        {
            var shares = VolumeProbe.SameVolume(_store, world);
            if (shares == false)
                return Task.FromResult<bool?>(false);
        }

        return Task.FromResult<bool?>(VolumeProbe.SameVolume(_store, _worlds[0]));
    }
}

/// <summary>Answers whether two paths sit on one volume by matching each against the process mount
/// table and comparing the owning mount's device id. It reads only <c>/proc/self/mountinfo</c>, never
/// the paths themselves, so it works before either directory exists and returns null wherever the
/// mount table is unavailable — every non-Linux host, and a Linux host without procfs.</summary>
internal static class VolumeProbe
{
    /// <summary>True when both paths resolve to the same mount device, false when they differ, and
    /// null when the mount table cannot be read or a path matches no mount.</summary>
    public static bool? SameVolume(string first, string second)
    {
        List<(string MountPoint, string Device)> mounts;
        try
        {
            mounts = ReadMounts();
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException)
        {
            return null;
        }

        if (mounts.Count == 0)
            return null;

        var firstDevice = DeviceOf(first, mounts);
        var secondDevice = DeviceOf(second, mounts);
        if (firstDevice is null || secondDevice is null)
            return null;
        return string.Equals(firstDevice, secondDevice, StringComparison.Ordinal);
    }

    /// <summary>The device id of the longest mount point that is a prefix of <paramref name="path"/>,
    /// or null when none matches. A longer mount point wins, so a filesystem mounted on a subdirectory
    /// is preferred over the root it sits under.</summary>
    private static string? DeviceOf(string path, List<(string MountPoint, string Device)> mounts)
    {
        var full = Path.GetFullPath(path);
        string? device = null;
        var matched = -1;
        foreach (var (mountPoint, dev) in mounts)
        {
            if (!IsPrefix(mountPoint, full) || mountPoint.Length <= matched)
                continue;
            matched = mountPoint.Length;
            device = dev;
        }

        return device;
    }

    /// <summary>Whether <paramref name="mountPoint"/> contains <paramref name="path"/>: the same path,
    /// the filesystem root, or a parent directory on a path-segment boundary.</summary>
    private static bool IsPrefix(string mountPoint, string path)
    {
        if (mountPoint == "/")
            return true;
        if (!path.StartsWith(mountPoint, StringComparison.Ordinal))
            return false;
        return path.Length == mountPoint.Length || path[mountPoint.Length] == '/';
    }

    /// <summary>Parses each mount's mount point and "major:minor" device id from mountinfo. Field 5 is
    /// the mount point and field 3 the device id; the mount point is octal-escaped for spaces and
    /// control characters, so it is unescaped before use.</summary>
    private static List<(string MountPoint, string Device)> ReadMounts()
    {
        const string mountInfo = "/proc/self/mountinfo";
        var mounts = new List<(string, string)>();
        if (!File.Exists(mountInfo))
            return mounts;

        foreach (var line in File.ReadLines(mountInfo))
        {
            var fields = line.Split(' ');
            if (fields.Length < 5)
                continue;
            mounts.Add((Unescape(fields[4]), fields[2]));
        }

        return mounts;
    }

    /// <summary>Reverses mountinfo's octal escaping (for example <c>\040</c> for a space).</summary>
    private static string Unescape(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal))
            return value;

        var builder = new System.Text.StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '\\' && index + 3 < value.Length
                && IsOctal(value[index + 1]) && IsOctal(value[index + 2]) && IsOctal(value[index + 3]))
            {
                builder.Append((char)Convert.ToInt32(value.Substring(index + 1, 3), 8));
                index += 3;
            }
            else
            {
                builder.Append(value[index]);
            }
        }

        return builder.ToString();
    }

    private static bool IsOctal(char value) => value is >= '0' and <= '7';
}
