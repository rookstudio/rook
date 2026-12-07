using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Re.GameKit;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Restores one backup archive through a staged extraction: verify the archive, validate
/// every manifest entry and digest, apply bundled files atomically, hand remote references to each
/// game, and leave the product database for adoption by the next launcher start.</summary>
internal sealed class BackupRestoreService(ProductPaths paths, IGameStatusRegistry games)
{
    private const string ManifestName = "backup-manifest.json";
    private const string Format = "rook-backup-3";
    private const long ManifestLimit = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal async Task<BackupRestoreView> PreviewAsync(
        string archive,
        string? expectedSha256,
        bool includeLauncher,
        CancellationToken ct)
    {
        using var staged = await StageAsync(archive, expectedSha256, ct).ConfigureAwait(false);
        var plan = Plan(staged, includeLauncher);
        return new BackupRestoreView(
            archive,
            staged.Manifest.Mode,
            plan.Actions.Count(action => !action.Database),
            plan.Actions.Where(action => !action.Database).Sum(action => action.Entry.Bytes),
            plan.Sets,
            plan.RemoteCount,
            plan.LauncherFiles,
            plan.HasDatabase,
            plan.Warnings);
    }

    internal async Task<BackupRestoreOutcome> RestoreAsync(
        string archive,
        string? expectedSha256,
        bool includeLauncher,
        bool allowNetwork,
        CancellationToken ct)
    {
        using var staged = await StageAsync(archive, expectedSha256, ct).ConfigureAwait(false);
        var plan = Plan(staged, includeLauncher);
        if (plan.LauncherFiles > 0 && !includeLauncher)
        {
            throw new ProductUpdateException(
                "backup.launcher",
                "This archive contains launcher binaries. Re-run with --include-launcher to "
                + "replace cli/app; the running launcher must restart afterwards.");
        }
        if (plan.RemoteCount > 0 && !allowNetwork)
        {
            throw new ProductUpdateException(
                "backup.network",
                $"This archive has {plan.RemoteCount} remote item(s); re-run with "
                + "--allow-network to complete the restore.");
        }

        var applied = 0;
        long bytes = 0;
        foreach (var action in plan.Actions)
        {
            ct.ThrowIfCancellationRequested();
            if (action.Database)
                continue;
            Apply(action, ct);
            applied++;
            bytes += action.Entry.Bytes;
        }

        var fetched = 0;
        var warnings = new List<string>(plan.Warnings);
        if (staged.Manifest.Sets.Count > 0)
        {
            var statuses = await games.ListAsync(ct).ConfigureAwait(false);
            var byId = statuses
                .Where(status => status is IBackupGame)
                .ToDictionary(status => status.Id, StringComparer.Ordinal);
            foreach (var game in staged.Manifest.Sets
                         .GroupBy(set => set.GameId, StringComparer.Ordinal))
            {
                if (!byId.TryGetValue(game.Key, out var status))
                {
                    var remote = staged.Manifest.Entries.Any(entry =>
                        string.Equals(entry.Game, game.Key, StringComparison.Ordinal)
                        && !entry.Bundled);
                    if (remote)
                    {
                        throw new ProductUpdateException(
                            "backup.restore",
                            $"Game '{game.Key}' has no backup restore provider; its remote "
                            + "content cannot be completed.");
                    }
                    continue;
                }

                var sets = game.Select(set => new BackupRestoreSet(
                        set.Id,
                        set.Root,
                        set.RestoreHint,
                        Entries(staged, plan, set)))
                    .ToArray();
                BackupRestoreResult result;
                try
                {
                    result = await ((IBackupGame)status)
                        .RestoreAsync(new BackupRestoreContext(game.Key, sets, allowNetwork), ct)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    throw new ProductUpdateException(
                        "backup.restore",
                        $"Game '{game.Key}' could not restore its remote content: {exception.Message}");
                }

                fetched += result.Fetched;
                warnings.AddRange(result.Warnings);
                if (result.Failures.Count > 0)
                {
                    throw new ProductUpdateException(
                        "backup.restore",
                        $"Game '{game.Key}' restored {result.Restored} item(s) but could not "
                        + "finish: " + string.Join("; ", result.Failures));
                }
            }
        }

        var pendingDatabase = false;
        var database = plan.Actions.FirstOrDefault(action => action.Database);
        if (database is not null)
        {
            ProductStoreRestore.Stage(database.StagedPath, paths.Store);
            pendingDatabase = true;
            warnings.Add(
                "The product database is staged as product.db.restore; the next launcher start "
                + "adopts it and keeps the previous database as product.db.pre-restore-*.");
        }

        return new BackupRestoreOutcome(
            archive,
            staged.Manifest.Mode,
            applied,
            bytes,
            fetched,
            pendingDatabase,
            warnings);
    }

    private IReadOnlyList<BackupRestoreItem> Entries(
        StagedArchive staged,
        RestorePlan plan,
        BackupArchiveSet set)
    {
        var items = new List<BackupRestoreItem>();
        foreach (var entry in staged.Manifest.Entries.Where(entry =>
                     string.Equals(entry.Game, set.GameId, StringComparison.Ordinal)
                     && string.Equals(entry.Set, set.Id, StringComparison.Ordinal)))
        {
            var (target, _) = Target(staged, entry);
            items.Add(new BackupRestoreItem(
                target,
                ParseClass(entry.Class),
                entry.Bundled,
                entry.Reason,
                entry.Remote is { } remote
                    ? new BackupRemoteArtifact(remote.Locator, remote.Sha256)
                    : null));
        }
        return items;
    }

    private RestorePlan Plan(StagedArchive staged, bool includeLauncher)
    {
        var actions = new List<RestoreAction>();
        var warnings = new List<string>(staged.Manifest.Omissions
            .Select(omission => $"{omission.GameId}: omitted {omission.Path} ({omission.Reason})"));
        if (!staged.Manifest.Complete)
        {
            warnings.Add(
                "This archive declares itself incomplete: at least one game did not provide "
                + "backup rules. Restore the files it contains, then configure that game separately.");
        }
        var launcherFiles = 0;
        var hasDatabase = false;
        var remote = 0;
        foreach (var entry in staged.Manifest.Entries)
        {
            if (!entry.Bundled)
            {
                if (string.Equals(entry.Class, "remotecontent", StringComparison.OrdinalIgnoreCase))
                    remote++;
                continue;
            }
            if (string.Equals(
                    entry.Archive, staged.Manifest.ProductDatabase, StringComparison.Ordinal))
            {
                var databaseFile = staged.Files[entry.Archive];
                actions.Add(new RestoreAction(
                    entry,
                    databaseFile.Path,
                    Path.Combine(paths.Data, "product.db"),
                    Database: true,
                    Launcher: false,
                    databaseFile.Mode));
                hasDatabase = true;
                continue;
            }

            var (target, launcher) = Target(staged, entry);
            if (launcher)
                launcherFiles++;
            var file = staged.Files[entry.Archive];
            actions.Add(new RestoreAction(
                entry,
                file.Path,
                target,
                Database: false,
                Launcher: launcher,
                file.Mode));
        }

        if (!string.IsNullOrWhiteSpace(staged.Manifest.ProductDatabase)
            && staged.Files.TryGetValue(staged.Manifest.ProductDatabase, out var database))
        {
            var entry = new BackupArchiveEntry(
                staged.Manifest.ProductDatabase,
                string.Empty,
                "metadata",
                Bundled: true,
                database.Spec?.Bytes ?? new FileInfo(database.Path).Length,
                Sha256: null,
                Remote: null,
                Reason: null,
                Game: string.Empty,
                Set: string.Empty,
                RestoreHint: null);
            actions.Add(new RestoreAction(
                entry,
                database.Path,
                Path.Combine(paths.Data, "product.db"),
                Database: true,
                Launcher: false,
                database.Mode));
            hasDatabase = true;
        }

        if (launcherFiles > 0 && !includeLauncher)
        {
            // The preview still shows the archive; the apply path refuses before any write.
        }

        return new RestorePlan(
            actions,
            staged.Manifest.Sets,
            remote,
            launcherFiles,
            hasDatabase,
            warnings);
    }

    private (string Target, bool Launcher) Target(StagedArchive staged, BackupArchiveEntry entry)
    {
        if (!TryRestoreRelative(entry.Archive, out var archive))
            throw new ProductUpdateException(
                "backup.manifest", $"Archive path '{entry.Archive}' is unsafe.");

        if (archive.StartsWith("rook/", StringComparison.Ordinal))
        {
            var relative = archive["rook/".Length..];
            if (!TryRestoreRelative(relative, out var normalized))
                throw new ProductUpdateException(
                    "backup.manifest", $"Archive path '{entry.Archive}' is unsafe.");
            var target = Path.Combine(paths.Data, normalized.Replace('/', Path.DirectorySeparatorChar));
            if (!PathSafety.IsWithin(paths.Data, target))
                throw new ProductUpdateException(
                    "backup.manifest", $"Archive path '{entry.Archive}' escapes the data root.");
            var first = normalized.Split('/', 2)[0];
            return (target, first is "cli" or "app");
        }

        if (archive.StartsWith("games/", StringComparison.Ordinal))
        {
            var parts = archive.Split('/');
            if (parts.Length < 4)
                throw new ProductUpdateException(
                    "backup.manifest", $"External archive path '{entry.Archive}' is incomplete.");
            var set = staged.Manifest.Sets.FirstOrDefault(candidate =>
                string.Equals(candidate.GameId, entry.Game, StringComparison.Ordinal)
                && string.Equals(candidate.Id, entry.Set, StringComparison.Ordinal));
            if (set is null)
                throw new ProductUpdateException(
                    "backup.manifest",
                    $"Archive path '{entry.Archive}' names set '{entry.Set}' for '{entry.Game}', "
                    + "which the manifest does not describe.");
            var relative = string.Join('/', parts.Skip(3));
            if (!TryRestoreRelative(relative, out var normalized))
                throw new ProductUpdateException(
                    "backup.manifest", $"External archive path '{entry.Archive}' is unsafe.");
            var target = Path.Combine(set.Root, normalized.Replace('/', Path.DirectorySeparatorChar));
            if (!PathSafety.IsWithin(set.Root, target))
                throw new ProductUpdateException(
                    "backup.manifest", $"Archive path '{entry.Archive}' escapes set root.");
            return (target, false);
        }

        throw new ProductUpdateException(
            "backup.manifest", $"Archive path '{entry.Archive}' has no restore target.");
    }

    private static void Apply(RestoreAction action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(action.Target);
        if (string.IsNullOrWhiteSpace(directory))
            throw new ProductUpdateException(
                "backup.write", $"Restore target '{action.Target}' has no parent directory.");
        EnsureNoLink(directory);
        Directory.CreateDirectory(directory);
        var temporary = action.Target + ".restore-" + Guid.NewGuid().ToString("n");
        try
        {
            File.Copy(action.StagedPath, temporary, overwrite: true);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var mode = action.Mode
                    ?? UnixFileMode.UserRead | UnixFileMode.UserWrite;
                File.SetUnixFileMode(temporary, mode);
            }
            File.Move(temporary, action.Target, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void EnsureNoLink(string directory)
    {
        var current = Path.GetFullPath(directory);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current)
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new ProductUpdateException(
                    "backup.write",
                    $"Restore target parent '{current}' is a symbolic link.");
            }
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent)
                || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }
            current = parent;
        }
    }

    private async Task<StagedArchive> StageAsync(
        string archive,
        string? expectedSha256,
        CancellationToken ct)
    {
        var full = Path.GetFullPath(archive);
        if (!File.Exists(full))
            throw new ProductUpdateException(
                "backup.archive", $"Backup archive '{archive}' does not exist.");
        VerifyChecksum(full, expectedSha256, ct);

        var root = Path.Combine(
            Path.GetTempPath(), "rook-restore-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            await using var file = File.OpenRead(full);
            await using var gzip = new GZipStream(file, CompressionMode.Decompress);
            await using var tar = new TarReader(gzip);
            var first = await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false);
            if (first is null
                || !string.Equals(first.Name, ManifestName, StringComparison.Ordinal)
                || first.DataStream is null)
            {
                throw new ProductUpdateException(
                    "backup.manifest",
                    "The archive must start with backup-manifest.json.");
            }

            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await first.DataStream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > ManifestLimit)
                    throw new ProductUpdateException(
                        "backup.manifest", "backup-manifest.json is larger than 64 MiB.");
            }
            var manifest = JsonSerializer.Deserialize<BackupArchiveManifest>(
                    buffer.ToArray(), Json)
                ?? throw new ProductUpdateException(
                    "backup.manifest", "backup-manifest.json is empty or invalid.");
            if (!string.Equals(manifest.Format, Format, StringComparison.Ordinal))
            {
                throw new ProductUpdateException(
                    "backup.manifest",
                    $"Archive format '{manifest.Format}' is not supported by this launcher; "
                    + $"expected '{Format}'. Create a new backup with this build.");
            }

            var entries = manifest.Entries
                .GroupBy(entry => entry.Archive, ArchiveComparer)
                .ToDictionary(group => group.Key, group => group.First(), ArchiveComparer);
            if (entries.Count != manifest.Entries.Count)
                throw new ProductUpdateException(
                    "backup.manifest", "backup-manifest.json contains duplicate archive paths.");
            foreach (var entry in manifest.Entries)
            {
                if (!TryRestoreRelative(entry.Archive, out var normalized)
                    || !string.Equals(normalized, entry.Archive, StringComparison.Ordinal))
                {
                    throw new ProductUpdateException(
                        "backup.manifest", $"Archive path '{entry.Archive}' is unsafe.");
                }
                if (entry.Bundled
                    && (!string.IsNullOrWhiteSpace(manifest.ProductDatabase)
                        && string.Equals(
                            entry.Archive, manifest.ProductDatabase, StringComparison.Ordinal)
                        || entry.Sha256 is not { Length: 64 }
                        || !entry.Sha256.All(char.IsAsciiHexDigit)))
                {
                    if (!string.Equals(
                            entry.Archive, manifest.ProductDatabase, StringComparison.Ordinal))
                    {
                        throw new ProductUpdateException(
                            "backup.manifest",
                            $"Bundled entry '{entry.Archive}' has no valid SHA-256.");
                    }
                }
            }

            var files = new Dictionary<string, StagedFile>(ArchiveComparer);
            while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false)
                   is { } entry)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.EntryType is TarEntryType.Directory)
                    continue;
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    throw new ProductUpdateException(
                        "backup.archive",
                        $"Archive entry '{entry.Name}' is not a regular file.");
                if (!TryRestoreRelative(entry.Name, out var normalized)
                    || !string.Equals(normalized, entry.Name, StringComparison.Ordinal))
                {
                    throw new ProductUpdateException(
                        "backup.archive", $"Archive entry '{entry.Name}' is unsafe.");
                }
                if (string.Equals(normalized, ManifestName, StringComparison.Ordinal))
                    throw new ProductUpdateException(
                        "backup.archive", "backup-manifest.json appears twice.");

                var spec = entries.GetValueOrDefault(normalized);
                var isDatabase = string.Equals(
                    normalized, manifest.ProductDatabase, StringComparison.Ordinal);
                if (spec is null && !isDatabase)
                    throw new ProductUpdateException(
                        "backup.manifest",
                        $"Archive entry '{normalized}' has no manifest entry.");
                if (spec is { Bundled: false })
                    throw new ProductUpdateException(
                        "backup.manifest",
                        $"Archive contains remote-only entry '{normalized}'.");

                var stagedPath = Path.Combine(
                    root, normalized.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                await using (var output = new FileStream(
                                 stagedPath,
                                 FileMode.CreateNew,
                                 FileAccess.Write,
                                 FileShare.None,
                                 81920,
                                 FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    if (entry.DataStream is not null)
                        await entry.DataStream.CopyToAsync(output, ct).ConfigureAwait(false);
                }
                var info = new FileInfo(stagedPath);
                if (spec is not null && info.Length != spec.Bytes)
                {
                    throw new ProductUpdateException(
                        "backup.manifest",
                        $"Archive entry '{normalized}' is {info.Length} bytes; the manifest says "
                        + $"{spec.Bytes}.");
                }
                files[normalized] = new StagedFile(
                    stagedPath,
                    spec,
                    isDatabase,
                    entry.Mode);
            }

            foreach (var spec in manifest.Entries.Where(entry => entry.Bundled))
            {
                if (!files.TryGetValue(spec.Archive, out var staged))
                    throw new ProductUpdateException(
                        "backup.manifest",
                        $"Archive is missing bundled entry '{spec.Archive}'.");
                if (spec.Sha256 is { Length: 64 } expected)
                {
                    var actual = Sha256File(staged.Path);
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ProductUpdateException(
                            "backup.manifest",
                            $"Archive entry '{spec.Archive}' failed its SHA-256 check.");
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(manifest.ProductDatabase)
                && !files.ContainsKey(manifest.ProductDatabase))
            {
                throw new ProductUpdateException(
                    "backup.manifest",
                    $"Archive is missing '{manifest.ProductDatabase}'.");
            }

            return new StagedArchive(root, manifest, files);
        }
        catch
        {
            TryDeleteDirectory(root);
            throw;
        }
    }

    private static void VerifyChecksum(string archive, string? expectedSha256, CancellationToken ct)
    {
        var expected = expectedSha256;
        if (string.IsNullOrWhiteSpace(expected))
        {
            var sidecar = archive + ".sha256";
            if (!File.Exists(sidecar))
                throw new ProductUpdateException(
                    "backup.checksum",
                    $"Checksum sidecar '{sidecar}' is missing; pass --sha256 HEX.");
            var text = File.ReadAllText(sidecar).Trim();
            expected = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
        }
        if (expected is not { Length: 64 } || !expected.All(char.IsAsciiHexDigit))
            throw new ProductUpdateException(
                "backup.checksum", "The expected backup checksum is not a SHA-256 value.");

        using var stream = File.OpenRead(archive);
        var actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new ProductUpdateException(
                "backup.checksum",
                $"Backup archive checksum mismatch: expected {expected}, actual {actual}.");
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool TryRestoreRelative(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var text = value.Replace('\\', '/');
        if (text.StartsWith('/') || (text.Length >= 2
            && char.IsAsciiLetter(text[0]) && text[1] == ':'))
        {
            return false;
        }
        var kept = new List<string>();
        foreach (var segment in text.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
                continue;
            if (segment == ".." || !PathSafety.TryFileStem(segment, 255, out _))
                return false;
            kept.Add(segment);
        }
        if (kept.Count == 0)
            return false;
        normalized = string.Join('/', kept);
        return true;
    }

    private static BackupContentClass ParseClass(string value) =>
        value.ToLowerInvariant() switch
        {
            "metadata" => BackupContentClass.Metadata,
            "localcontent" => BackupContentClass.LocalContent,
            "remotecontent" => BackupContentClass.RemoteContent,
            _ => BackupContentClass.Excluded,
        };

    private static StringComparer ArchiveComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record RestoreAction(
        BackupArchiveEntry Entry,
        string StagedPath,
        string Target,
        bool Database,
        bool Launcher,
        UnixFileMode? Mode);

    private sealed record RestorePlan(
        IReadOnlyList<RestoreAction> Actions,
        IReadOnlyList<BackupArchiveSet> Sets,
        int RemoteCount,
        int LauncherFiles,
        bool HasDatabase,
        IReadOnlyList<string> Warnings);

    private sealed record StagedFile(
        string Path,
        BackupArchiveEntry? Spec,
        bool IsDatabase,
        UnixFileMode? Mode);

    private sealed partial class StagedArchive : IDisposable
    {
        private readonly string _root;

        internal StagedArchive(
            string root,
            BackupArchiveManifest manifest,
            IReadOnlyDictionary<string, StagedFile> files)
        {
            _root = root;
            Manifest = manifest;
            Files = files;
        }

        internal BackupArchiveManifest Manifest { get; }

        internal IReadOnlyDictionary<string, StagedFile> Files { get; }

        internal string StagedPath(string archive) =>
            Files.TryGetValue(archive, out var file)
                ? file.Path
                : throw new ProductUpdateException(
                    "backup.manifest", $"Archive entry '{archive}' is missing from staging.");

        public void Dispose() => TryDeleteDirectory(_root);
    }
}

internal sealed record BackupRestoreView(
    string Archive,
    string Mode,
    int Files,
    long Bytes,
    IReadOnlyList<BackupArchiveSet> Sets,
    int Remote,
    int LauncherFiles,
    bool HasDatabase,
    IReadOnlyList<string> Warnings);

internal sealed record BackupRestoreOutcome(
    string Archive,
    string Mode,
    int Files,
    long Bytes,
    int Fetched,
    bool PendingDatabase,
    IReadOnlyList<string> Warnings);

internal sealed record BackupArchiveManifest(
    string Format,
    string Mode,
    bool Complete,
    string Data,
    string ProductDatabase,
    IReadOnlyList<BackupArchiveSet> Sets,
    IReadOnlyList<BackupArchiveEntry> Entries,
    IReadOnlyList<BackupOmission> Omissions);

internal sealed record BackupArchiveSet(
    string GameId,
    string Id,
    string DisplayName,
    string Root,
    string? RestoreHint,
    IReadOnlyList<string> Warnings);

internal sealed record BackupArchiveEntry(
    string Archive,
    string Source,
    string Class,
    bool Bundled,
    long Bytes,
    string? Sha256,
    BackupArchiveRemote? Remote,
    string? Reason,
    string Game,
    string Set,
    string? RestoreHint);

internal sealed record BackupArchiveRemote(string Locator, string Sha256);
