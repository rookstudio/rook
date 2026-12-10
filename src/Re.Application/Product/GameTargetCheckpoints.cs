using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;
using Re.Product;

namespace Re.Application;

/// <summary>The platform-owned checkpoint store. A game declares its restorable backup sets; this
/// service copies those sets, verifies every byte, restores through <see cref="ConfinedFileSet"/>
/// and then asks the game to repair its metadata. No game name, path or format appears here.</summary>
public sealed class GameTargetCheckpoints(
    IGameTargetRegistry targets,
    IGameStatusRegistry games,
    string root) : IGameTargetCheckpoints
{
    /// <summary>The largest checkpoint this store will write.</summary>
    internal const long MaximumBytes = 1L * 1024 * 1024 * 1024;

    /// <summary>The largest number of files one checkpoint may contain.</summary>
    internal const int MaximumFiles = 100_000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly IGameTargetRegistry _targets =
        targets ?? throw new ArgumentNullException(nameof(targets));
    private readonly IGameStatusRegistry _games =
        games ?? throw new ArgumentNullException(nameof(games));
    private readonly string _root = Path.GetFullPath(
        string.IsNullOrWhiteSpace(root)
            ? throw new ArgumentException("A checkpoint root is required.", nameof(root))
            : root);

    /// <inheritdoc />
    public async Task<IReadOnlyList<GameTargetCheckpoint>> ListAsync(
        string? gameId = null,
        string? targetId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var checkpoints = new List<GameTargetCheckpoint>();
        if (!Directory.Exists(_root))
            return checkpoints;
        foreach (var directory in Directory.EnumerateDirectories(_root))
        {
            ct.ThrowIfCancellationRequested();
            var manifest = ReadManifest(directory);
            if (manifest is null)
                continue;
            if (!string.IsNullOrWhiteSpace(gameId)
                && !string.Equals(manifest.GameId, gameId, StringComparison.Ordinal))
                continue;
            if (!string.IsNullOrWhiteSpace(targetId)
                && !string.Equals(manifest.TargetId, targetId, StringComparison.Ordinal))
                continue;
            checkpoints.Add(ToCheckpoint(manifest));
        }
        return checkpoints
            .OrderByDescending(checkpoint => checkpoint.CreatedAt)
            .ThenBy(checkpoint => checkpoint.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<GameTargetCheckpoint> CreateAsync(
        string gameId,
        string targetId,
        string reason,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var target = await _targets.FindAsync(gameId, targetId, ct).ConfigureAwait(false)
            ?? throw new GameTargetException(
                GameTargetErrorCodes.NoTarget,
                $"No installed game owns target '{targetId}' in '{gameId}'.");
        if (!target.HasCapability(GameTargetCapabilities.Backup))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoCheckpoint,
                $"'{target.Name}' does not declare a restorable backup set.");
        }
        var game = await RequireGameAsync(gameId, ct).ConfigureAwait(false);
        if (game is not IBackupGame backup)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoCheckpoint,
                $"'{game.DisplayName}' does not expose backup sets.");
        }

        var sets = await backup.DescribeBackupAsync(ct).ConfigureAwait(false);
        var scoped = Scope(target, sets);
        if (scoped.Count == 0)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoCheckpoint,
                $"'{target.Name}' has no restorable files to checkpoint.");
        }

        Directory.CreateDirectory(_root);
        var id = NewId();
        var temporary = Path.Combine(_root, ".tmp-" + id);
        var final = Path.Combine(_root, id);
        Directory.CreateDirectory(temporary);
        try
        {
            var manifestSets = new List<CheckpointSetManifest>(scoped.Count);
            var warnings = new List<string>();
            var files = 0;
            long bytes = 0;
            for (var setIndex = 0; setIndex < scoped.Count; setIndex++)
            {
                ct.ThrowIfCancellationRequested();
                var set = scoped[setIndex];
                var setRoot = RequireDirectory(set.Root, set.Id);
                var manifestFiles = new List<CheckpointFileManifest>();
                foreach (var item in set.Items)
                {
                    ct.ThrowIfCancellationRequested();
                    if (item.Class == BackupContentClass.Excluded)
                    {
                        if (!string.IsNullOrWhiteSpace(item.Reason))
                            warnings.Add($"{set.DisplayName}: {item.Reason}");
                        continue;
                    }
                    var source = Path.GetFullPath(item.SourcePath);
                    if (!PathSafety.IsWithin(setRoot, source))
                    {
                        throw new GameTargetException(
                            GameTargetErrorCodes.CheckpointFailed,
                            $"Backup item '{source}' is outside its declared root '{setRoot}'.");
                    }
                    if (IsLink(source))
                    {
                        warnings.Add($"{set.DisplayName}: skipped symbolic link '{source}'.");
                        continue;
                    }
                    if (File.Exists(source))
                    {
                        AddFile(item, source, setRoot, setIndex, manifestFiles, temporary,
                            warnings, ref files, ref bytes, ct);
                    }
                    else if (Directory.Exists(source))
                    {
                        var options = new EnumerationOptions
                        {
                            RecurseSubdirectories = true,
                            IgnoreInaccessible = false,
                            AttributesToSkip = FileAttributes.ReparsePoint,
                            ReturnSpecialDirectories = false,
                        };
                        foreach (var file in Directory.EnumerateFiles(source, "*", options))
                        {
                            ct.ThrowIfCancellationRequested();
                            AddFile(item, file, setRoot, setIndex, manifestFiles, temporary,
                                warnings, ref files, ref bytes, ct);
                        }
                    }
                    else
                    {
                        warnings.Add($"{set.DisplayName}: missing '{source}'.");
                    }
                }
                manifestSets.Add(new CheckpointSetManifest(
                    set.Id,
                    set.DisplayName,
                    setRoot,
                    set.RestoreHint,
                    manifestFiles,
                    set.Warnings));
            }
            if (files == 0)
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.CheckpointFailed,
                    $"'{target.Name}' has no regular files to checkpoint.");
            }
            var manifest = new CheckpointManifest(
                1,
                id,
                target.GameId,
                target.GameName,
                target.Id,
                target.Name,
                DateTimeOffset.UtcNow,
                string.IsNullOrWhiteSpace(reason) ? "manual" : reason.Trim(),
                manifestSets,
                warnings);
            WriteManifest(temporary, manifest);
            Directory.Move(temporary, final);
            return ToCheckpoint(manifest);
        }
        catch
        {
            TryDeleteDirectory(temporary);
            throw;
        }
        finally
        {
            // Directory.Move removed it on success; a failed create leaves no durable path.
            if (Directory.Exists(temporary))
                TryDeleteDirectory(temporary);
        }
    }

    /// <inheritdoc />
    public async Task<GameTargetCheckpointRestore> RestoreAsync(
        string checkpointId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var manifest = ReadManifest(PathFor(checkpointId));
        if (manifest is null)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.CheckpointMissing,
                $"No checkpoint '{checkpointId}' exists.");
        }
        var game = await RequireGameAsync(manifest.GameId, ct).ConfigureAwait(false);
        if (game is not IBackupGame backup)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoCheckpoint,
                $"'{manifest.GameName}' is no longer installed with backup support.");
        }

        var current = (await backup.DescribeBackupAsync(ct).ConfigureAwait(false))
            .ToDictionary(set => set.Id, StringComparer.Ordinal);
        var files = 0;
        long bytes = 0;
        var warnings = new List<string>();
        var failures = new List<string>();
        var restoreSets = new List<BackupRestoreSet>(manifest.Sets.Count);
        var writes = new List<CheckpointWrite>();
        for (var setIndex = 0; setIndex < manifest.Sets.Count; setIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var set = manifest.Sets[setIndex];
            var currentSet = current.GetValueOrDefault(set.Id)
                ?? throw new GameTargetException(
                    GameTargetErrorCodes.CheckpointFailed,
                    $"Backup set '{set.Id}' no longer exists; refusing to restore to a stale "
                    + "root.");
            var root = currentSet.Root;
            if (!Directory.Exists(root))
                Directory.CreateDirectory(root);
            var restoreItems = new List<BackupRestoreItem>(set.Files.Count);
            foreach (var file in set.Files)
            {
                ct.ThrowIfCancellationRequested();
                var archive = Path.Combine(
                    PathFor(checkpointId), "files", setIndex.ToString(CultureInfo.InvariantCulture),
                    file.Relative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(archive))
                {
                    throw new GameTargetException(
                        GameTargetErrorCodes.CheckpointFailed,
                        $"Checkpoint '{checkpointId}' is missing '{file.Relative}'.");
                }
                var info = new FileInfo(archive);
                if (info.Length != file.Length
                    || !string.Equals(Sha256(archive), file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new GameTargetException(
                        GameTargetErrorCodes.CheckpointFailed,
                        $"Checkpoint '{checkpointId}' failed verification for '{file.Relative}'.");
                }
                var target = PathSafety.CombineWithin(root, file.Relative);
                writes.Add(new CheckpointWrite(root, file.Relative, archive));
                restoreItems.Add(new BackupRestoreItem(
                    target,
                    file.Class,
                    Bundled: true,
                    Reason: null,
                    Remote: file.RemoteLocator is null
                        ? null
                        : new BackupRemoteArtifact(file.RemoteLocator, file.RemoteSha256 ?? string.Empty)));
                files++;
                bytes += file.Length;
            }
            restoreSets.Add(new BackupRestoreSet(
                set.Id,
                root,
                set.RestoreHint,
                restoreItems));
            warnings.AddRange(set.Warnings);
        }

        foreach (var group in writes.GroupBy(write => write.Root, StringComparer.Ordinal))
        {
            using var confined = new ConfinedFileSet(group.Key);
            foreach (var write in group)
            {
                ct.ThrowIfCancellationRequested();
                await using var stream = new FileStream(
                    write.Archive,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    128 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await confined.WriteAsync(write.Relative, stream, ct).ConfigureAwait(false);
            }
            await confined.CommitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            var result = await backup.RestoreAsync(
                new BackupRestoreContext(manifest.GameId, restoreSets, AllowNetwork: false),
                ct).ConfigureAwait(false);
            warnings.AddRange(result.Warnings);
            failures.AddRange(result.Failures);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures.Add(exception.Message);
        }
        return new GameTargetCheckpointRestore(
            checkpointId, files, bytes, warnings, failures);
    }

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string checkpointId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = PathFor(checkpointId);
        if (!Directory.Exists(path))
            return Task.FromResult(false);
        Directory.Delete(path, recursive: true);
        return Task.FromResult(true);
    }

    private async Task<IGameStatus> RequireGameAsync(string gameId, CancellationToken ct) =>
        (await _games.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(game => string.Equals(game.Id, gameId, StringComparison.Ordinal))
        ?? throw new GameTargetException(
            GameTargetErrorCodes.NoGame,
            $"No installed game contribution owns '{gameId}'.");

    private static IReadOnlyList<BackupSet> Scope(GameTarget target, IReadOnlyList<BackupSet> sets)
    {
        if (target.CheckpointSets.Count > 0)
        {
            var declared = target.CheckpointSets.ToHashSet(StringComparer.Ordinal);
            return sets.Where(set => declared.Contains(set.Id)).ToArray();
        }
        if (target.Kind == GameTargetKind.Instance)
        {
            var exact = sets.Where(set => string.Equals(
                set.Id, target.Id, StringComparison.Ordinal)).ToArray();
            if (exact.Length > 0)
                return exact;
        }
        return sets;
    }

    private static void AddFile(
        BackupItem item,
        string path,
        string setRoot,
        int setIndex,
        List<CheckpointFileManifest> files,
        string temporary,
        List<string> warnings,
        ref int count,
        ref long bytes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var relative = Path.GetRelativePath(setRoot, path).Replace('\\', '/');
        if (!PathSafety.TryRelative(relative, out var safe))
            throw new GameTargetException(
                GameTargetErrorCodes.CheckpointFailed,
                $"Backup path '{relative}' is not a safe relative path.");
        var length = new FileInfo(path).Length;
        count++;
        bytes += length;
        if (count > MaximumFiles || bytes > MaximumBytes)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.CheckpointFailed,
                $"Checkpoint exceeds the {MaximumFiles} file or {MaximumBytes} byte limit.");
        }
        var archive = Path.Combine(
            temporary, "files", setIndex.ToString(CultureInfo.InvariantCulture),
            safe.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        using (var input = new FileStream(
                   path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024,
                   FileOptions.SequentialScan))
        using (var output = new FileStream(
                   archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024,
                   FileOptions.SequentialScan))
        {
            input.CopyTo(output);
        }
        files.Add(new CheckpointFileManifest(
            safe,
            Sha256(archive),
            length,
            item.Class,
            item.Remote?.Locator,
            item.Remote?.Sha256));
        if (files.Count > MaximumFiles)
            throw new GameTargetException(
                GameTargetErrorCodes.CheckpointFailed,
                $"Checkpoint exceeds the {MaximumFiles} file limit.");
    }

    private GameTargetCheckpoint ToCheckpoint(CheckpointManifest manifest) =>
        new(
            manifest.Id,
            manifest.GameId,
            manifest.GameName,
            manifest.TargetId,
            manifest.TargetName,
            manifest.CreatedAt,
            manifest.Reason,
            manifest.Sets.Sum(set => set.Files.Count),
            manifest.Sets.Sum(set => set.Files.Sum(file => file.Length)),
            manifest.Warnings);

    private static string RequireDirectory(string path, string setId)
    {
        var full = Path.GetFullPath(path);
        if (!Directory.Exists(full))
            throw new GameTargetException(
                GameTargetErrorCodes.CheckpointFailed,
                $"Backup set '{setId}' root '{full}' does not exist.");
        return full;
    }

    private string PathFor(string checkpointId)
    {
        if (!PathSafety.TryFileStem(checkpointId, 128, out _))
            throw new GameTargetException(
                GameTargetErrorCodes.CheckpointMissing,
                $"'{checkpointId}' is not a checkpoint id.");
        return Path.Combine(_root, checkpointId);
    }

    private static string NewId() =>
        "cp-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)
        + "-" + Guid.NewGuid().ToString("N")[..8];

    private static void WriteManifest(string directory, CheckpointManifest manifest)
    {
        var path = Path.Combine(directory, "manifest.json");
        var temporary = path + ".part";
        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
        File.Move(temporary, path, overwrite: true);
    }

    private static CheckpointManifest? ReadManifest(string directory)
    {
        var path = Path.Combine(directory, "manifest.json");
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<CheckpointManifest>(
                File.ReadAllBytes(path), Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool IsLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null
                || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record CheckpointWrite(string Root, string Relative, string Archive);

    internal sealed record CheckpointManifest(
        int Version,
        string Id,
        string GameId,
        string GameName,
        string TargetId,
        string TargetName,
        DateTimeOffset CreatedAt,
        string Reason,
        IReadOnlyList<CheckpointSetManifest> Sets,
        IReadOnlyList<string> Warnings);

    internal sealed record CheckpointSetManifest(
        string Id,
        string DisplayName,
        string Root,
        string? RestoreHint,
        IReadOnlyList<CheckpointFileManifest> Files,
        IReadOnlyList<string> Warnings);

    internal sealed record CheckpointFileManifest(
        string Relative,
        string Sha256,
        long Length,
        BackupContentClass Class,
        string? RemoteLocator,
        string? RemoteSha256);
}
