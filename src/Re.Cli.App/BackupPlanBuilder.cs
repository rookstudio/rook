using System.Security.Cryptography;
using Re.GameKit;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.App;

internal enum BackupPlanClass
{
    Metadata,
    LocalContent,
    RemoteContent,
    Omitted,
}

internal sealed record BackupPlanEntry(
    string ArchivePath,
    string SourcePath,
    long Bytes,
    BackupPlanClass Class,
    bool Bundle,
    string? Sha256,
    BackupRemoteArtifact? Remote,
    string? Reason,
    string GameId,
    string SetId,
    string? RestoreHint);

internal sealed record BackupGameSummary(
    string GameId,
    string DisplayName,
    int Sets,
    int BundledFiles,
    long BundledBytes,
    int RemoteFiles,
    int OmittedFiles);

internal sealed record BackupOmission(string GameId, string Path, string Reason);

internal sealed record BackupSetSummary(
    string GameId,
    string Id,
    string DisplayName,
    string Root,
    string? RestoreHint,
    IReadOnlyList<string> Warnings);

internal sealed record BackupPlan(
    bool Recipe,
    bool Complete,
    string DataRoot,
    IReadOnlyList<BackupPlanEntry> Entries,
    IReadOnlyList<BackupGameSummary> Games,
    IReadOnlyList<BackupSetSummary> Sets,
    IReadOnlyList<BackupOmission> Omissions,
    IReadOnlyList<string> Roots)
{
    public int BundledFiles => Entries.Count(entry => entry.Bundle);

    public long BundledBytes => Entries.Where(entry => entry.Bundle).Sum(entry => entry.Bytes);

    public int RemoteFiles => Entries.Count(entry => entry.Class == BackupPlanClass.RemoteContent);

    public int OmissionCount => Omissions.Count;
}

/// <summary>Builds one deterministic plan from the platform tree and each game's declared backup
/// rules. The plan owns every path decision: games classify their content, never choose an archive
/// path or a traversal. Preview and create use the same plan, so their counts cannot drift.</summary>
internal sealed class BackupPlanBuilder(ProductPaths paths, IGameStatusRegistry games)
{
    internal async Task<BackupPlan> BuildAsync(bool recipe, CancellationToken ct)
    {
        var entries = new Dictionary<string, BackupPlanEntry>(ArchiveComparer);
        var exclusions = new List<(string Path, string Reason, string GameId)>();
        var omissions = new List<BackupOmission>();
        var summaries = new List<BackupGameSummary>();
        var setSummaries = new List<BackupSetSummary>();
        var roots = new List<string> { paths.Data };
        var complete = true;
        var statuses = await games.ListAsync(ct).ConfigureAwait(false);
        var slugs = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var status in statuses)
        {
            ct.ThrowIfCancellationRequested();
            var externalStore = status as IExternalStoreGame;
            if (status is not IBackupGame backup)
            {
                if (externalStore is not null)
                {
                    // External-store cards are catalog entries, not launcher-owned games. Their files stay
                    // with the external store; the omission is visible, but it does not make the
                    // launcher's own backup incomplete.
                    omissions.Add(new BackupOmission(
                        status.Id,
                        string.Empty,
                        $"{ExternalStoreDescription(externalStore)} owns this game's files; "
                        + "Rook does not back them up"));
                    summaries.Add(new BackupGameSummary(
                        status.Id,
                        status.DisplayName,
                        0,
                        0,
                        0,
                        0,
                        1));
                    continue;
                }
                complete = false;
                omissions.Add(new BackupOmission(
                    status.Id,
                    string.Empty,
                    "game does not declare backup rules; its files are not included"));
                summaries.Add(new BackupGameSummary(
                    status.Id,
                    status.DisplayName,
                    0,
                    0,
                    0,
                    0,
                    1));
                continue;
            }

            if (!string.Equals(status.Id, backup.GameId, StringComparison.Ordinal))
            {
                throw new ProductUpdateException(
                    "backup.game",
                    $"Game status '{status.Id}' reports backup identity '{backup.GameId}'; "
                    + "the two must match.");
            }

            var slug = Slug(status.Id);
            if (slugs.TryGetValue(slug, out var owner)
                && !string.Equals(owner, status.Id, StringComparison.Ordinal))
            {
                throw new ProductUpdateException(
                    "backup.game",
                    $"Games '{owner}' and '{status.Id}' share the archive segment '{slug}'.");
            }
            slugs[slug] = status.Id;

            IReadOnlyList<BackupSet> sets;
            try
            {
                sets = await backup.DescribeBackupAsync(ct).ConfigureAwait(false) ?? [];
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new ProductUpdateException(
                    "backup.game",
                    $"Game '{status.Id}' could not describe its backup: {exception.Message}");
            }

            var seenSets = new HashSet<string>(StringComparer.Ordinal);
            var bundledFiles = 0;
            var bundledBytes = 0L;
            var remoteFiles = 0;
            var omittedFiles = 0;
            foreach (var set in sets)
            {
                ct.ThrowIfCancellationRequested();
                if (!PathSafety.TryFileStem(set.Id, 64, out var setReason))
                {
                    throw new ProductUpdateException(
                        "backup.set",
                        $"Game '{status.Id}' declares invalid backup set id '{set.Id}': {setReason}");
                }
                if (!seenSets.Add(set.Id))
                {
                    throw new ProductUpdateException(
                        "backup.set",
                        $"Game '{status.Id}' declares backup set '{set.Id}' twice.");
                }
                if (!Directory.Exists(set.Root))
                {
                    throw new ProductUpdateException(
                        "backup.set",
                        $"Backup set '{set.Id}' for '{status.Id}' names a missing root "
                        + $"'{set.Root}'.");
                }
                if (IsLink(set.Root))
                {
                    throw new ProductUpdateException(
                        "backup.set",
                        $"Backup set '{set.Id}' for '{status.Id}' names a symbolic-link root "
                        + $"'{set.Root}'.");
                }
                ValidateRoot(status.Id, set);
                roots.Add(Path.GetFullPath(set.Root));
                setSummaries.Add(new BackupSetSummary(
                    status.Id,
                    set.Id,
                    set.DisplayName,
                    Path.GetFullPath(set.Root),
                    set.RestoreHint,
                    set.Warnings));
                var setArchiveRoot = ArchiveRoot(status.Id, slug, set);
                foreach (var item in set.Items)
                {
                    ct.ThrowIfCancellationRequested();
                    ValidateItem(status.Id, set, item);
                    if (item.Class == BackupContentClass.Excluded)
                    {
                        exclusions.Add((
                            Path.GetFullPath(item.SourcePath),
                            item.Reason ?? "excluded by the game's backup rules",
                            status.Id));
                        omittedFiles++;
                        continue;
                    }

                    var added = AddItem(
                        entries,
                        omissions,
                        item,
                        status.Id,
                        set,
                        setArchiveRoot,
                        recipe,
                        ct);
                    foreach (var entry in added)
                    {
                        if (entry.Bundle)
                        {
                            bundledFiles++;
                            bundledBytes += entry.Bytes;
                        }
                        if (entry.Class == BackupPlanClass.RemoteContent)
                            remoteFiles++;
                    }
                }
            }

            if (externalStore is not null)
            {
                // The game keeps its launcher-owned sets, but its install belongs to the external
                // store. The omission is visible without making the launcher's archive incomplete.
                omissions.Add(new BackupOmission(
                    status.Id,
                    string.Empty,
                    $"{ExternalStoreDescription(externalStore)} owns this game's install "
                    + "files; Rook backs up only its launcher-owned sets"));
                omittedFiles++;
            }

            summaries.Add(new BackupGameSummary(
                status.Id,
                status.DisplayName,
                sets.Count,
                bundledFiles,
                bundledBytes,
                remoteFiles,
                omittedFiles));
        }

        AddPlatformTree(entries, omissions, recipe, ct);
        ApplyExclusions(entries, omissions, exclusions);
        var ordered = entries.Values
            .OrderBy(entry => entry.ArchivePath, ArchiveComparer)
            .ToArray();
        return new BackupPlan(
            recipe,
            complete,
            paths.Data,
            ordered,
            summaries
                .OrderBy(summary => summary.GameId, StringComparer.Ordinal)
                .ToArray(),
            setSummaries
                .OrderBy(set => set.GameId, StringComparer.Ordinal)
                .ThenBy(set => set.Id, StringComparer.Ordinal)
                .ToArray(),
            omissions
                .OrderBy(omission => omission.GameId, StringComparer.Ordinal)
                .ThenBy(omission => omission.Path, ArchiveComparer)
                .ToArray(),
            roots.Distinct(ArchiveComparer).ToArray());
    }

    private static string ExternalStoreDescription(IExternalStoreGame game)
    {
        var names = (game.ExternalStores ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return names.Length == 0
            ? "an external store"
            : $"external store '{string.Join(", ", names)}'";
    }

    private List<BackupPlanEntry> AddItem(
        Dictionary<string, BackupPlanEntry> entries,
        List<BackupOmission> omissions,
        BackupItem item,
        string gameId,
        BackupSet set,
        string setArchiveRoot,
        bool recipe,
        CancellationToken ct)
    {
        var source = Path.GetFullPath(item.SourcePath);
        if (!PathSafety.IsWithin(set.Root, source))
        {
            throw new ProductUpdateException(
                "backup.item",
                $"Game '{gameId}' item '{item.SourcePath}' escapes set root '{set.Root}'.");
        }

        var added = new List<BackupPlanEntry>();
        if ((File.Exists(source) || Directory.Exists(source)) && IsLink(source))
        {
            throw new ProductUpdateException(
                "backup.item",
                $"Game '{gameId}' backup item '{item.SourcePath}' is a symbolic link.");
        }
        var directory = Directory.Exists(source);
        if (directory && item.Class == BackupContentClass.RemoteContent)
        {
            throw new ProductUpdateException(
                "backup.remote",
                $"Game '{gameId}' marks directory '{item.SourcePath}' as remote content; "
                + "only a regular file has one verifiable digest.");
        }

        if (!directory && !File.Exists(source))
        {
            if (item.Class != BackupContentClass.RemoteContent || item.Remote is null)
            {
                throw new ProductUpdateException(
                    "backup.missing",
                    $"Game '{gameId}' backup item '{item.SourcePath}' is missing and cannot be "
                    + "re-fetched.");
            }

            var missingArchive = ItemArchivePath(paths, set, setArchiveRoot, source, isDirectory: false);
            Add(entries, new BackupPlanEntry(
                missingArchive,
                source,
                0,
                BackupPlanClass.RemoteContent,
                Bundle: false,
                item.Remote.Sha256,
                item.Remote,
                item.Reason ?? "not present; re-fetch the pinned artifact",
                gameId,
                set.Id,
                set.RestoreHint));
            return added;
        }

        if (directory)
        {
            WalkFiles(source, ct, (file, _) =>
            {
                var archive = ItemArchivePath(paths, set, setArchiveRoot, file, isDirectory: false);
                added.Add(AddFileEntry(
                    entries,
                    omissions,
                    item.Class,
                    file,
                    archive,
                    item.Reason,
                    item.Remote,
                    recipe,
                    gameId,
                    set.Id,
                    set.RestoreHint));
            });
            return added;
        }

        var archivePath = ItemArchivePath(paths, set, setArchiveRoot, source, isDirectory: false);
        added.Add(AddFileEntry(
            entries,
            omissions,
            item.Class,
            source,
            archivePath,
            item.Reason,
            item.Remote,
            recipe,
            gameId,
            set.Id,
            set.RestoreHint));
        return added;
    }

    private static BackupPlanEntry AddFileEntry(
        Dictionary<string, BackupPlanEntry> entries,
        List<BackupOmission> omissions,
        BackupContentClass contentClass,
        string file,
        string archivePath,
        string? reason,
        BackupRemoteArtifact? remote,
        bool recipe,
        string gameId,
        string setId,
        string? restoreHint)
    {
        var size = new FileInfo(file).Length;
        if (contentClass == BackupContentClass.RemoteContent)
        {
            if (remote is null)
                throw new ProductUpdateException(
                    "backup.remote",
                    $"Remote content '{file}' has no locator or digest.");
            var actual = Sha256File(file);
            if (!string.Equals(actual, remote.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                var downgraded = new BackupPlanEntry(
                    archivePath,
                    file,
                    size,
                    BackupPlanClass.LocalContent,
                    Bundle: true,
                    actual,
                    null,
                    $"publisher digest mismatch; archived actual bytes ({actual[..12]}…) instead of "
                    + $"{remote.Sha256[..12]}…",
                    gameId,
                    setId,
                    restoreHint);
                Add(entries, downgraded);
                return downgraded;
            }

            var entry = new BackupPlanEntry(
                archivePath,
                file,
                size,
                BackupPlanClass.RemoteContent,
                Bundle: !recipe,
                actual,
                remote,
                reason,
                gameId,
                setId,
                restoreHint);
            Add(entries, entry);
            return entry;
        }

        var digest = Sha256File(file);
        var local = new BackupPlanEntry(
            archivePath,
            file,
            size,
            contentClass == BackupContentClass.Metadata
                ? BackupPlanClass.Metadata
                : BackupPlanClass.LocalContent,
            Bundle: true,
            Sha256: digest,
            Remote: null,
            reason,
            gameId,
            setId,
            restoreHint);
        Add(entries, local);
        return local;
    }

    private void AddPlatformTree(
        Dictionary<string, BackupPlanEntry> entries,
        List<BackupOmission> omissions,
        bool recipe,
        CancellationToken ct)
    {
        if (!Directory.Exists(paths.Data))
            return;

        WalkData(paths.Data, string.Empty, recipe, entries, omissions, ct);
    }

    private void WalkData(
        string directory,
        string relative,
        bool recipe,
        Dictionary<string, BackupPlanEntry> entries,
        List<BackupOmission> omissions,
        CancellationToken ct)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(entry);
            var child = string.IsNullOrEmpty(relative) ? name : relative + "/" + name;
            if (Excluded(child))
                continue;
            if (recipe && IsLauncherTree(child))
                continue;
            if (recipe && (child == "kernel" || child.StartsWith("kernel/", StringComparison.Ordinal)
                           || name.EndsWith(".lock", StringComparison.Ordinal)))
            {
                continue;
            }
            if (IsLink(entry))
            {
                omissions.Add(new BackupOmission(
                    string.Empty,
                    entry,
                    "symbolic link is not followed"));
                continue;
            }

            if (Directory.Exists(entry))
            {
                WalkData(entry, child, recipe, entries, omissions, ct);
                continue;
            }

            if (!File.Exists(entry))
                continue;
            var info = new FileInfo(entry);
            var archive = "rook/" + child;
            if (entries.ContainsKey(archive))
                continue;
            if (!recipe || MetadataFile(entry))
            {
                Add(entries, new BackupPlanEntry(
                    archive,
                    entry,
                    info.Length,
                    MetadataFile(entry) ? BackupPlanClass.Metadata : BackupPlanClass.Omitted,
                    Bundle: true,
                    Sha256: Sha256File(entry),
                    Remote: null,
                    MetadataFile(entry) ? null : "not claimed by a game backup rule; full mode chose it",
                    string.Empty,
                    string.Empty,
                    null));
                continue;
            }

            var omitted = new BackupPlanEntry(
                archive,
                entry,
                info.Length,
                BackupPlanClass.Omitted,
                Bundle: false,
                Sha256: null,
                Remote: null,
                "not claimed by a game backup rule; omitted from a recipe",
                string.Empty,
                string.Empty,
                null);
            Add(entries, omitted);
            omissions.Add(new BackupOmission(
                string.Empty,
                entry,
                omitted.Reason ?? "not claimed by a game backup rule"));
        }
    }

    private static void ApplyExclusions(
        Dictionary<string, BackupPlanEntry> entries,
        List<BackupOmission> omissions,
        IReadOnlyList<(string Path, string Reason, string GameId)> exclusions)
    {
        foreach (var (path, reason, gameId) in exclusions)
        {
            foreach (var (archive, entry) in entries.ToArray())
            {
                if (!PathSafety.IsWithin(path, entry.SourcePath))
                    continue;
                entries.Remove(archive);
            }
            omissions.Add(new BackupOmission(gameId, path, reason));
        }
    }

    private static void Add(
        Dictionary<string, BackupPlanEntry> entries,
        BackupPlanEntry entry)
    {
        if (entries.TryGetValue(entry.ArchivePath, out var existing))
        {
            if (string.Equals(existing.SourcePath, entry.SourcePath, ArchiveComparison)
                && (string.Equals(existing.GameId, entry.GameId, StringComparison.Ordinal)
                    && string.Equals(existing.SetId, entry.SetId, StringComparison.Ordinal)
                    || existing.GameId.Length == 0
                    || entry.GameId.Length == 0))
            {
                return;
            }
            throw new ProductUpdateException(
                "backup.overlap",
                $"Two backup items claim archive path '{entry.ArchivePath}': "
                + $"'{existing.SourcePath}' and '{entry.SourcePath}'.");
        }
        entries[entry.ArchivePath] = entry;
    }

    private void ValidateRoot(string gameId, BackupSet set)
    {
        var root = Path.GetFullPath(set.Root);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.Equals(root, Path.GetPathRoot(root), ArchiveComparison)
            || (!string.IsNullOrWhiteSpace(home)
                && string.Equals(root, Path.GetFullPath(home), ArchiveComparison))
            || PathSafety.IsWithin(root, paths.Data))
        {
            throw new ProductUpdateException(
                "backup.set",
                $"Game '{gameId}' backup set '{set.Id}' cannot name '{set.Root}': a backup root "
                + "must be a game-owned directory, not a drive, home or ancestor of the product "
                + "data root.");
        }
    }

    private void ValidateItem(string gameId, BackupSet set, BackupItem item)
    {
        if (!Path.IsPathFullyQualified(item.SourcePath))
        {
            throw new ProductUpdateException(
                "backup.item",
                $"Game '{gameId}' backup item '{item.SourcePath}' must be an absolute path.");
        }
        if (item.Class == BackupContentClass.Excluded)
        {
            if (string.IsNullOrWhiteSpace(item.Reason))
            {
                throw new ProductUpdateException(
                    "backup.item",
                    $"Game '{gameId}' excludes '{item.SourcePath}' without a reason.");
            }
            return;
        }

        if (item.Class == BackupContentClass.RemoteContent)
        {
            if (item.Remote is null
                || string.IsNullOrWhiteSpace(item.Remote.Locator)
                || !IsSha256(item.Remote.Sha256))
            {
                throw new ProductUpdateException(
                    "backup.remote",
                    $"Game '{gameId}' remote item '{item.SourcePath}' needs a locator and a "
                    + "64-character SHA-256.");
            }
        }
        else if (item.Remote is not null)
        {
            throw new ProductUpdateException(
                "backup.remote",
                $"Game '{gameId}' item '{item.SourcePath}' carries a remote locator but is not "
                + "remote content.");
        }

        if (IsInsideData(item.SourcePath) && IsReserved(RelativeToData(item.SourcePath)))
        {
            throw new ProductUpdateException(
                "backup.item",
                $"Game '{gameId}' backup item '{item.SourcePath}' is a reserved launcher path.");
        }
    }

    private string ArchiveRoot(string gameId, string slug, BackupSet set)
    {
        var root = Path.GetFullPath(set.Root);
        if (PathSafety.IsWithin(paths.Data, root))
        {
            var relative = Path.GetRelativePath(paths.Data, root);
            return string.IsNullOrEmpty(relative)
                ? "rook"
                : "rook/" + Slash(relative);
        }

        var setPath = PathSafety.TryFileStem(set.Id, 64, out _)
            ? set.Id
            : throw new ProductUpdateException(
                "backup.set", $"Backup set '{set.Id}' is not a safe archive segment.");
        return "games/" + slug + "/" + setPath;
    }

    private static string ItemArchivePath(
        ProductPaths paths,
        BackupSet set,
        string setArchiveRoot,
        string source,
        bool isDirectory)
    {
        if (PathSafety.IsWithin(paths.Data, source))
        {
            var relative = Path.GetRelativePath(paths.Data, source);
            if (string.IsNullOrEmpty(relative))
                return "rook";
            if (!TryBackupRelative(relative, out var normalized))
                throw new ProductUpdateException(
                    "backup.item",
                    $"Backup item '{source}' has an unsafe data-root path.");
            return "rook/" + normalized;
        }

        if (!PathSafety.IsWithin(set.Root, source))
        {
            throw new ProductUpdateException(
                "backup.item",
                $"Backup item '{source}' escapes set root '{set.Root}'.");
        }
        var within = Path.GetRelativePath(set.Root, source);
        if (string.IsNullOrEmpty(within))
            return setArchiveRoot;
        if (!TryBackupRelative(within, out var normalizedWithin))
            throw new ProductUpdateException(
                "backup.item",
                $"Backup item '{source}' has an unsafe set-relative path.");
        return setArchiveRoot + "/" + normalizedWithin;
    }

    private static void WalkFiles(
        string directory,
        CancellationToken ct,
        Action<string, string> file)
    {
        var stack = new Stack<(string Directory, string Relative)>();
        stack.Push((directory, string.Empty));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (current, relative) = stack.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(current)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                if (IsLink(entry))
                {
                    throw new ProductUpdateException(
                        "backup.item",
                        $"Game backup content contains a symbolic link: '{entry}'.");
                }
                var name = Path.GetFileName(entry);
                var child = string.IsNullOrEmpty(relative) ? name : relative + "/" + name;
                if (Directory.Exists(entry))
                {
                    stack.Push((entry, child));
                    continue;
                }
                if (File.Exists(entry))
                    file(entry, child);
            }
        }
    }

    private static bool TryBackupRelative(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var text = value.Replace('\\', '/');
        if (text.StartsWith('/')
            || (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':'))
        {
            return false;
        }

        var segments = text.Split('/');
        var kept = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment == ".")
                continue;
            if (segment == "..")
                return false;
            if (!PathSafety.TryFileStem(segment, 255, out _))
                return false;
            kept.Add(segment);
        }
        if (kept.Count == 0)
            return false;
        normalized = string.Join('/', kept);
        return true;
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private bool IsInsideData(string path) =>
        PathSafety.IsWithin(paths.Data, Path.GetFullPath(path));

    private string RelativeToData(string path) =>
        Path.GetRelativePath(paths.Data, Path.GetFullPath(path));

    private static bool IsLink(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static string Slug(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        var separator = false;
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                separator = false;
            }
            else if (builder.Length > 0 && !separator)
            {
                builder.Append('-');
                separator = true;
            }
        }
        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
        {
            throw new ProductUpdateException(
                "backup.game",
                $"Game id '{value}' cannot produce a portable archive segment.");
        }
        return slug;
    }

    private static bool Excluded(string relative)
    {
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;
        if (segments.Any(segment => segment is ".transactions" or ".updater"))
            return true;
        var first = segments[0];
        if (first is "run")
            return true;
        if (first.StartsWith("cli.", StringComparison.Ordinal)
            || first.StartsWith("app.", StringComparison.Ordinal))
            return true;
        if (first is "product.db" or "product.db-wal" or "product.db-shm")
            return true;
        return false;
    }

    private static bool IsReserved(string relative) =>
        relative.Split('/', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } segments
        && (segments[0] is "run" or "cli" or "app"
            || segments[0].StartsWith("cli.", StringComparison.Ordinal)
            || segments[0].StartsWith("app.", StringComparison.Ordinal)
            || segments[0].StartsWith("product.db", StringComparison.Ordinal)
            || segments.Any(segment => segment is ".transactions" or ".updater"));

    private static bool IsLauncherTree(string relative)
    {
        var first = relative.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is "cli" or "app";
    }

    private static bool MetadataFile(string path)
    {
        var name = Path.GetFileName(path);
        if (name is "active-profile" or "module.json" or "VERSION")
            return true;
        var extension = Path.GetExtension(name).ToLowerInvariant();
        return extension is ".json" or ".jsonc" or ".yaml" or ".yml" or ".toml"
            or ".ini" or ".conf" or ".txt" or ".md";
    }

    private static string Slash(string path) => path.Replace('\\', '/');

    private static StringComparer ArchiveComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static StringComparison ArchiveComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
}
