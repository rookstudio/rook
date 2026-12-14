using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Re.Platform.Local;

/// <summary>The stable refusal codes an explicit legacy-root import carries.</summary>
public static class LegacyRootImportErrorCodes
{
    /// <summary>The source directory does not exist or is a symbolic link.</summary>
    public const string Source = "profile.import-source";

    /// <summary>The source, target or backup paths overlap or contain an unsafe entry.</summary>
    public const string Overlap = "profile.import-overlap";

    /// <summary>The legacy database schema is newer, unknown or lacks the expected table shape.</summary>
    public const string Schema = "profile.import-schema";

    /// <summary>The legacy database is corrupt or cannot be read.</summary>
    public const string Corrupt = "profile.import-corrupt";

    /// <summary>The current target already holds user state or components.</summary>
    public const string TargetNotEmpty = "profile.import-target";

    /// <summary>The backup could not be written.</summary>
    public const string Backup = "profile.import-backup";

    /// <summary>The backup failed verification before any target write.</summary>
    public const string Verify = "profile.import-verify";

    /// <summary>The import failed while staging or placing target files.</summary>
    public const string Import = "profile.import-failed";
}

/// <summary>A typed legacy-root import refusal.</summary>
public sealed class LegacyRootImportException(string code, string message) : Exception(message)
{
    /// <summary>The stable <see cref="LegacyRootImportErrorCodes"/> token.</summary>
    public string Code { get; } = code;
}

/// <summary>One regular file detected in a legacy root.</summary>
public sealed record LegacyRootFile(
    string RelativePath,
    long Bytes,
    string Sha256,
    bool Database);

/// <summary>The read-only inspection of an explicit legacy root before any write.</summary>
public sealed record LegacyRootPlan(
    string Source,
    string BackupDirectory,
    string ArchivePattern,
    int Files,
    long Bytes,
    IReadOnlyList<LegacyRootFile> FileList,
    bool HasDatabase,
    int? SchemaVersion,
    bool DatabaseNeedsUpgrade);

/// <summary>The outcome of one completed legacy-root import.</summary>
public sealed record LegacyRootImportResult(
    string Source,
    string Archive,
    string ChecksumPath,
    string ArchiveSha256,
    int Files,
    long Bytes,
    string? Schema,
    bool DatabaseStaged,
    string? PendingDatabase,
    IReadOnlyList<string> Warnings);

/// <summary>An explicit, non-automatic importer for one older launcher root. It never scans on
/// startup: the caller names the source directory, previews it without writing, takes a verified
/// deterministic backup of the old tree, then stages only the verified bytes under the active data
/// root. The old tree is read-only throughout; the target database is handed to the next launcher
/// start as <c>product.db.restore</c> through <see cref="ProductStoreRestore"/>.</summary>
public sealed class LegacyRootImporter(ProductPaths paths)
{
    internal const string BackupFormat = "rook-legacy-root-1";
    internal const int BackupVersion = 1;
    internal const string ManifestName = "backup-manifest.json";
    internal const string ArchivePattern = "legacy-root-<timestamp>.tar.gz";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private readonly ProductPaths _paths = paths ?? throw new ArgumentNullException(nameof(paths));

    /// <summary>Inspects the source and active target without creating or modifying anything.
    /// Refuses an invalid source, overlapping roots, an unsupported database shape and a non-empty
    /// current target.</summary>
    public LegacyRootPlan Inspect(string source, string? backupDirectory = null)
    {
        var full = ValidateSource(source);
        var backupDir = ResolveBackupDirectory(full, backupDirectory);
        EnsureTargetEmpty();
        var files = Scan(full);
        var database = InspectDatabase(full, files);
        return new LegacyRootPlan(
            full,
            backupDir,
            ArchivePattern,
            files.Count,
            files.Sum(file => file.Bytes),
            files,
            database.Exists,
            database.SchemaVersion,
            database.NeedsUpgrade);
    }

    /// <summary>Writes and verifies the backup, then stages and places the legacy data into the
    /// active target. The target is untouched until the backup verifies.</summary>
    public LegacyRootImportResult Import(
        string source,
        string? backupDirectory = null,
        CancellationToken ct = default)
    {
        var plan = Inspect(source, backupDirectory);
        ct.ThrowIfCancellationRequested();

        var backup = LegacyRootBackup.Write(plan, _paths, ct);
        var verified = LegacyRootBackup.Verify(backup.Archive, backup.ChecksumPath, ct);
        EnsureTargetEmpty();

        var stagingRoot = Path.Combine(
            Path.GetFullPath(_paths.Data), ".legacy-import-" + Guid.NewGuid().ToString("N"));
        var moved = new List<string>();
        var warnings = new List<string>();
        var pending = (string?)null;
        try
        {
            EnsureSafeDirectory(_paths.Data, LegacyRootImportErrorCodes.Import);
            EnsureSafeDirectory(stagingRoot, LegacyRootImportErrorCodes.Import);
            LegacyRootBackup.Extract(backup.Archive, verified, stagingRoot, ct);

            var stagedDatabase = Path.Combine(stagingRoot, "product.db");
            if (verified.Database)
            {
                if (!File.Exists(stagedDatabase))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Verify,
                        "The verified backup is missing product.db.");
                }
                if (plan.SchemaVersion == 0)
                    ConvertSchemaZeroToCurrent(stagedDatabase);
                ValidateStagedDatabase(stagedDatabase);
            }

            foreach (var file in verified.Files)
            {
                ct.ThrowIfCancellationRequested();
                if (file.Database)
                    continue;
                if (IsSqliteSidecar(file.Path))
                {
                    warnings.Add(
                        $"The SQLite sidecar '{file.Path}' was backed up but not copied; the "
                        + "database snapshot carries its committed state.");
                    continue;
                }

                var staged = ResolveWithin(stagingRoot, file.Path);
                var target = ResolveWithin(_paths.Data, file.Path);
                if (File.Exists(target) || Directory.Exists(target))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.TargetNotEmpty,
                        $"The active data root already contains '{file.Path}'; refusing to merge.");
                }
                EnsureSafeDirectory(Path.GetDirectoryName(target)!, LegacyRootImportErrorCodes.Import);
                var temporary = target + ".legacy-" + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(staged, temporary, overwrite: false);
                    File.Move(temporary, target, overwrite: false);
                    moved.Add(target);
                }
                finally
                {
                    TryDelete(temporary);
                }
            }

            if (verified.Database)
            {
                ct.ThrowIfCancellationRequested();
                ProductStoreRestore.Stage(stagedDatabase, _paths.Store);
                pending = _paths.Store + ProductStoreRestore.PendingSuffix;
            }

            return new LegacyRootImportResult(
                plan.Source,
                backup.Archive,
                backup.ChecksumPath,
                backup.ArchiveSha256,
                verified.Files.Count,
                verified.Files.Sum(file => file.Bytes),
                plan.SchemaVersion is { } schema ? schema.ToString(CultureInfo.InvariantCulture) : "none",
                verified.Database,
                pending,
                warnings);
        }
        catch (LegacyRootImportException)
        {
            RollbackMoved(moved, pending);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            RollbackMoved(moved, pending);
            throw new LegacyRootImportException(LegacyRootImportErrorCodes.Import, exception.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
        }
    }

    private string ValidateSource(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Source, "Pass --from with the legacy root directory.");
        }
        string full;
        try
        {
            full = Path.GetFullPath(source);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException or PathTooLongException)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Source, $"'{source}' is not a usable path.");
        }
        if (!Directory.Exists(full))
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Source,
                $"Legacy root '{full}' does not exist or is not a directory.");
        }
        if (IsLink(full))
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Source,
                $"Legacy root '{full}' is a symbolic link; name the real directory.");
        }

        var activeRoots = new List<string> { _paths.Data, _paths.Config, _paths.Cache };
        if (!string.IsNullOrWhiteSpace(_paths.ProfileRoot))
            activeRoots.Add(_paths.ProfileRoot);
        if (!string.IsNullOrWhiteSpace(_paths.PortableRoot))
            activeRoots.Add(_paths.PortableRoot);
        foreach (var root in activeRoots)
        {
            if (Overlaps(full, root))
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Overlap,
                    $"Legacy root '{full}' overlaps the active root '{root}'.");
            }
        }

        return full;
    }

    private string ResolveBackupDirectory(string source, string? backupDirectory)
    {
        string directory;
        if (string.IsNullOrWhiteSpace(backupDirectory))
        {
            var parent = Path.GetDirectoryName(source) ?? source;
            directory = Path.Combine(parent, "rook-legacy-backups");
        }
        else
        {
            try
            {
                directory = Path.GetFullPath(backupDirectory);
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException or PathTooLongException)
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Backup,
                    $"Backup directory '{backupDirectory}' is not a usable path.");
            }
        }

        if (Overlaps(source, directory))
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Overlap,
                $"Backup directory '{directory}' overlaps the legacy root '{source}'.");
        }
        return directory;
    }

    private void EnsureTargetEmpty()
    {
        var pending = _paths.Store + ProductStoreRestore.PendingSuffix;
        if (File.Exists(pending))
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.TargetNotEmpty,
                $"The active target already has a pending database restore at '{pending}'.");
        }
        if (Directory.Exists(_paths.UserModules)
            && Directory.EnumerateFileSystemEntries(_paths.UserModules).Any())
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.TargetNotEmpty,
                "The active target already has user-installed modules; refusing to merge.");
        }
        if (!File.Exists(_paths.Store))
            return;
        if (IsLink(_paths.Store))
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.TargetNotEmpty,
                $"The active database '{_paths.Store}' is a symbolic link.");
        }

        try
        {
            using var connection = OpenReadOnly(_paths.Store);
            var version = ScalarInt(connection, "PRAGMA user_version");
            if (version > 1)
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.TargetNotEmpty,
                    $"The active database uses schema {version}; refusing an older-root import.");
            }
            if (version == 0)
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.TargetNotEmpty,
                    "The active database has no schema version; move it aside before importing.");
            }
            ProbeComponents(connection);
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM components";
            var rows = Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (rows > 0)
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.TargetNotEmpty,
                    $"The active target already holds {rows} component(s); refusing to merge.");
            }
        }
        catch (LegacyRootImportException)
        {
            throw;
        }
        catch (SqliteException exception)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.TargetNotEmpty,
                $"The active database '{_paths.Store}' could not be read: {exception.Message}");
        }
    }

    private static List<LegacyRootFile> Scan(string source)
    {
        var files = new List<LegacyRootFile>();
        var pending = new Stack<string>();
        pending.Push(source);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if (IsLink(entry.FullName))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Source,
                        $"The legacy root contains a symbolic link at '{entry.FullName}'.");
                }
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Source,
                        $"The legacy root contains a reparse point at '{entry.FullName}'.");
                }
                if (entry is DirectoryInfo)
                {
                    pending.Push(entry.FullName);
                    continue;
                }
                var relative = Path.GetRelativePath(source, entry.FullName).Replace('\\', '/');
                if (!IsSafeRelative(relative))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Source,
                        $"The legacy root contains an unsafe relative path '{relative}'.");
                }
                var resolved = ResolveWithin(source, relative);
                var bytes = ((FileInfo)entry).Length;
                var hash = HashFile(resolved);
                files.Add(new LegacyRootFile(
                    relative, bytes, hash, string.Equals(relative, "product.db", StringComparison.Ordinal)));
            }
        }
        files.Sort((left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));
        return files;
    }

    private static (bool Exists, int? SchemaVersion, bool NeedsUpgrade) InspectDatabase(
        string source,
        IReadOnlyList<LegacyRootFile> files)
    {
        if (!files.Any(file => file.Database))
            return (false, null, false);

        var databasePath = Path.Combine(source, "product.db");
        try
        {
            using var connection = OpenReadOnly(databasePath);
            RequireQuickCheck(connection);
            var version = ScalarInt(connection, "PRAGMA user_version");
            if (version > 1)
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Schema,
                    $"Legacy database uses schema {version}, which is newer than supported schema 1.");
            }
            if (version is not (0 or 1))
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Schema,
                    $"Legacy database uses unknown schema {version}.");
            }
            if (version == 1)
            {
                ProbeComponents(connection);
                return (true, 1, false);
            }
            if (!HasComponentsColumns(connection))
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Schema,
                    "Legacy schema-0 database has no compatible components table.");
            }
            ProbeComponents(connection);
            return (true, 0, true);
        }
        catch (LegacyRootImportException)
        {
            throw;
        }
        catch (SqliteException exception)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Corrupt,
                $"Legacy database could not be read: {exception.Message}");
        }
    }

    internal static void ConvertSchemaZeroToCurrent(string stagedDatabase)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = stagedDatabase,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }
        catch (SqliteException exception)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Import,
                $"Legacy schema-0 database could not be upgraded in staging: {exception.Message}");
        }
    }

    private static void ValidateStagedDatabase(string stagedDatabase)
    {
        try
        {
            using var connection = OpenReadOnly(stagedDatabase);
            RequireQuickCheck(connection);
            var version = ScalarInt(connection, "PRAGMA user_version");
            if (version != 1)
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Verify,
                    $"Staged database uses schema {version}, not schema 1.");
            }
            ProbeComponents(connection);
        }
        catch (LegacyRootImportException)
        {
            throw;
        }
        catch (SqliteException exception)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Verify,
                $"Staged database failed validation: {exception.Message}");
        }
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void RequireQuickCheck(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        using var reader = command.ExecuteReader();
        var rows = 0;
        while (reader.Read())
        {
            rows++;
            var result = reader.GetString(0);
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Corrupt,
                    $"SQLite quick_check reported: {result}");
            }
        }
        if (rows == 0)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Corrupt,
                "SQLite quick_check returned no verdict.");
        }
    }

    private static int ScalarInt(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void ProbeComponents(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT kind, id, type, json, revision FROM components WHERE 0";
        command.ExecuteReader().Dispose();
    }

    private static bool HasComponentsColumns(SqliteConnection connection)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA table_info(components);";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                columns.Add(reader.GetString(1));
        }
        return columns.IsSupersetOf(["kind", "id", "type", "json", "revision"]);
    }

    internal static bool IsSafeRelative(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096)
            return false;
        var text = value.Replace('\\', '/');
        if (text.StartsWith('/') || text.StartsWith('~'))
            return false;
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':')
            return false;
        foreach (var segment in text.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
                return false;
            if (segment[^1] is ' ' or '.')
                return false;
            foreach (var character in segment)
            {
                if (character is ':' or '\0' or '*' or '?' or '"' or '<' or '>' or '|'
                    || char.IsControl(character))
                {
                    return false;
                }
            }
        }
        return true;
    }

    internal static string ResolveWithin(string root, string relative)
    {
        if (!IsSafeRelative(relative))
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Overlap,
                $"Relative path '{relative}' is unsafe.");
        }
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var target = Path.GetFullPath(Path.Combine(
            rootFull, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!SameOrWithin(rootFull, target))
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Overlap,
                $"Path '{relative}' escapes '{root}'.");
        }
        return target;
    }

    internal static void EnsureSafeDirectory(string directory, string code)
    {
        var full = Path.GetFullPath(directory);
        var missing = new Stack<string>();
        var current = full;
        while (!Directory.Exists(current))
        {
            if (File.Exists(current))
            {
                throw new LegacyRootImportException(
                    code, $"'{current}' exists as a file where a directory is required.");
            }
            missing.Push(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                break;
            current = parent;
        }
        if (Directory.Exists(current) && IsLink(current))
        {
            throw new LegacyRootImportException(
                code, $"Directory '{current}' is a symbolic link.");
        }
        while (missing.Count > 0)
        {
            var next = missing.Pop();
            Directory.CreateDirectory(next);
            if (IsLink(next))
            {
                throw new LegacyRootImportException(
                    code, $"Directory '{next}' is a symbolic link.");
            }
        }
    }

    private static bool IsSqliteSidecar(string path) =>
        string.Equals(path, "product.db-wal", StringComparison.OrdinalIgnoreCase)
        || string.Equals(path, "product.db-shm", StringComparison.OrdinalIgnoreCase);

    private static bool IsLink(string path)
    {
        if (File.Exists(path))
            return new FileInfo(path).LinkTarget is not null;
        if (Directory.Exists(path))
            return new DirectoryInfo(path).LinkTarget is not null;
        return false;
    }

    private static bool Overlaps(string left, string right) =>
        SameOrWithin(left, right) || SameOrWithin(right, left);

    internal static bool SameOrWithin(string root, string path)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var pathFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(rootFull, pathFull, comparison))
            return true;
        return pathFull.StartsWith(
            rootFull + Path.DirectorySeparatorChar, comparison);
    }

    internal static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void RollbackMoved(List<string> moved, string? pending)
    {
        foreach (var path in moved)
            TryDelete(path);
        if (pending is not null)
            TryDelete(pending);
    }
}

internal sealed record LegacyBackupManifest(
    string Format,
    int Version,
    string Source,
    bool Database,
    IReadOnlyList<LegacyBackupFile> Files);

internal sealed record LegacyBackupFile(
    string Path,
    long Bytes,
    string Sha256,
    bool Database)
{
    /// <summary>The same database flag under its short manifest name.</summary>
    public bool Db => Database;
}

internal sealed record LegacyBackupResult(
    string Archive,
    string ChecksumPath,
    string ArchiveSha256);

/// <summary>Deterministic tar.gz backup creation, verification and extraction for
/// <see cref="LegacyRootImporter"/>.</summary>
internal static class LegacyRootBackup
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    internal static LegacyBackupResult Write(
        LegacyRootPlan plan,
        ProductPaths paths,
        CancellationToken ct)
    {
        string? snapshot = null;
        string? temporaryArchive = null;
        string? temporarySidecar = null;
        try
        {
            LegacyRootImporter.EnsureSafeDirectory(
                plan.BackupDirectory, LegacyRootImportErrorCodes.Backup);
            var stamp = DateTimeOffset.UtcNow.ToString(
                "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var archive = UniqueArchive(plan.BackupDirectory, stamp);
            temporaryArchive = archive + ".tmp-" + Guid.NewGuid().ToString("N");

            var files = new List<LegacyBackupFile>();
            foreach (var file in plan.FileList)
            {
                if (file.RelativePath == "product.db")
                {
                    snapshot = Path.Combine(
                        Path.GetTempPath(), "rook-legacy-" + Guid.NewGuid().ToString("N") + ".db");
                    try
                    {
                        ProductStoreBackup.CreateSnapshot(
                            Path.Combine(plan.Source, "product.db"), snapshot);
                    }
                    catch (Exception exception) when (exception is SqliteException
                        or IOException or UnauthorizedAccessException)
                    {
                        throw new LegacyRootImportException(
                            LegacyRootImportErrorCodes.Backup,
                            $"Could not snapshot the legacy product database: {exception.Message}");
                    }
                    var info = new FileInfo(snapshot);
                    files.Add(new LegacyBackupFile(
                        "product.db", info.Length, LegacyRootImporter.HashFile(snapshot), true));
                }
                else
                {
                    var sourcePath = LegacyRootImporter.ResolveWithin(plan.Source, file.RelativePath);
                    var current = new FileInfo(sourcePath);
                    if (!current.Exists || current.Length != file.Bytes
                        || !string.Equals(
                            LegacyRootImporter.HashFile(sourcePath), file.Sha256,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new LegacyRootImportException(
                            LegacyRootImportErrorCodes.Backup,
                            $"Legacy file '{file.RelativePath}' changed while preparing the backup.");
                    }
                    files.Add(new LegacyBackupFile(
                        file.RelativePath, file.Bytes, file.Sha256, false));
                }
            }
            files.Sort((left, right) => string.CompareOrdinal(left.Path, right.Path));

            var manifest = new LegacyBackupManifest(
                LegacyRootImporter.BackupFormat,
                LegacyRootImporter.BackupVersion,
                plan.Source,
                files.Any(file => file.Database),
                files);
            var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);

            using (var file = new FileStream(
                       temporaryArchive, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
            {
                AddBytes(tar, LegacyRootImporter.ManifestName, manifestBytes);
                foreach (var item in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var sourcePath = item.Database
                        ? snapshot!
                        : LegacyRootImporter.ResolveWithin(plan.Source, item.Path);
                    AddFile(tar, "files/" + item.Path, sourcePath, item.Bytes);
                }
            }

            var hash = LegacyRootImporter.HashFile(temporaryArchive);
            var finalArchive = temporaryArchive;
            File.Move(finalArchive, archive, overwrite: false);
            temporaryArchive = null;
            var sidecar = archive + ".sha256";
            temporarySidecar = sidecar + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(
                temporarySidecar,
                $"{hash}  {Path.GetFileName(archive)}{Environment.NewLine}");
            File.Move(temporarySidecar, sidecar, overwrite: true);
            temporarySidecar = null;
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(
                    archive, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.SetUnixFileMode(
                    sidecar, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            return new LegacyBackupResult(archive, sidecar, hash);
        }
        catch (LegacyRootImportException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException or InvalidDataException or SqliteException)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Backup,
                $"Could not write the legacy backup: {exception.Message}");
        }
        finally
        {
            if (temporaryArchive is not null)
                LegacyRootImporter.TryDelete(temporaryArchive);
            if (temporarySidecar is not null)
                LegacyRootImporter.TryDelete(temporarySidecar);
            if (snapshot is not null)
                LegacyRootImporter.TryDelete(snapshot);
        }
    }

    internal static LegacyBackupManifest Verify(
        string archive,
        string checksumPath,
        CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(archive))
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Verify,
                    $"Backup archive '{archive}' is missing.");
            }
            if (!File.Exists(checksumPath))
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Verify,
                    $"Backup checksum sidecar '{checksumPath}' is missing.");
            }
            var declared = File.ReadAllText(checksumPath)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            if (declared is not { Length: 64 } || !declared.All(char.IsAsciiHexDigit))
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Verify,
                    "The backup checksum sidecar does not contain a SHA-256 digest.");
            }
            var actual = LegacyRootImporter.HashFile(archive);
            if (!string.Equals(actual, declared, StringComparison.OrdinalIgnoreCase))
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Verify,
                    $"Backup archive checksum mismatch: expected {declared}, actual {actual}.");
            }

            using var file = File.OpenRead(archive);
            var (expectedCrc, expectedSize) = ReadGZipTrailer(file);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var observed = new CrcObservationStream(gzip);
            using var tar = new TarReader(observed);
            LegacyBackupManifest? manifest = null;
            var specs = new Dictionary<string, LegacyBackupFile>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? databaseTemp = null;
            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = tar.GetNextEntry();
                    if (entry is null)
                        break;
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    {
                        throw new LegacyRootImportException(
                            LegacyRootImportErrorCodes.Verify,
                            $"Backup entry '{entry.Name}' is not a regular file.");
                    }
                    if (string.Equals(entry.Name, LegacyRootImporter.ManifestName, StringComparison.Ordinal))
                    {
                        if (manifest is not null)
                        {
                            throw new LegacyRootImportException(
                                LegacyRootImportErrorCodes.Verify,
                                "backup-manifest.json appears more than once.");
                        }
                        using var buffer = new MemoryStream();
                        entry.DataStream?.CopyTo(buffer);
                        if (buffer.Length > 64L * 1024 * 1024)
                        {
                            throw new LegacyRootImportException(
                                LegacyRootImportErrorCodes.Verify,
                                "backup-manifest.json is too large.");
                        }
                        manifest = JsonSerializer.Deserialize<LegacyBackupManifest>(
                            buffer.ToArray(), Json)
                            ?? throw new LegacyRootImportException(
                                LegacyRootImportErrorCodes.Verify,
                                "backup-manifest.json is empty or invalid.");
                        if (!string.Equals(
                                manifest.Format, LegacyRootImporter.BackupFormat, StringComparison.Ordinal)
                            || manifest.Version != LegacyRootImporter.BackupVersion
                            || manifest.Files is null)
                        {
                            throw new LegacyRootImportException(
                                LegacyRootImportErrorCodes.Verify,
                                $"Unsupported backup format '{manifest.Format}' v{manifest.Version}.");
                        }
                        foreach (var manifestSpec in manifest.Files)
                        {
                            if (manifestSpec is null
                                || !LegacyRootImporter.IsSafeRelative(manifestSpec.Path)
                                || manifestSpec.Bytes < 0
                                || manifestSpec.Sha256 is not { Length: 64 }
                                || !manifestSpec.Sha256.All(char.IsAsciiHexDigit)
                                || !specs.TryAdd(manifestSpec.Path, manifestSpec))
                            {
                                throw new LegacyRootImportException(
                                    LegacyRootImportErrorCodes.Verify,
                                    $"Backup manifest entry '{manifestSpec?.Path ?? "<null>"}' "
                                    + "is invalid or duplicated.");
                            }
                        }
                        if (manifest.Database
                            != specs.Values.Any(spec => spec.Database)
                            || specs.Values.Count(spec => spec.Database) > 1)
                        {
                            throw new LegacyRootImportException(
                                LegacyRootImportErrorCodes.Verify,
                                "Backup manifest database flag does not match its files.");
                        }
                        continue;
                    }
                    if (manifest is null)
                    {
                        throw new LegacyRootImportException(
                            LegacyRootImportErrorCodes.Verify,
                            "The backup must contain backup-manifest.json before its files.");
                    }
                    if (!entry.Name.StartsWith("files/", StringComparison.Ordinal))
                    {
                        throw new LegacyRootImportException(
                            LegacyRootImportErrorCodes.Verify,
                            $"Backup entry '{entry.Name}' has no files/ prefix.");
                    }
                    var relative = entry.Name["files/".Length..];
                    if (!LegacyRootImporter.IsSafeRelative(relative)
                        || !specs.TryGetValue(relative, out var spec)
                        || !seen.Add(relative))
                    {
                        throw new LegacyRootImportException(
                            LegacyRootImportErrorCodes.Verify,
                            $"Backup entry '{entry.Name}' has no matching manifest entry.");
                    }
                    var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long bytes = 0;
                    if (spec.Database)
                    {
                        databaseTemp = Path.Combine(
                            Path.GetTempPath(), "rook-legacy-verify-"
                            + Guid.NewGuid().ToString("N") + ".db");
                        using var output = new FileStream(
                            databaseTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        var buffer = new byte[81920];
                        int read;
                        while (entry.DataStream is not null
                            && (read = entry.DataStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            hasher.AppendData(buffer, 0, read);
                            output.Write(buffer, 0, read);
                            bytes += read;
                        }
                    }
                    else
                    {
                        var buffer = new byte[81920];
                        int read;
                        while (entry.DataStream is not null
                            && (read = entry.DataStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            hasher.AppendData(buffer, 0, read);
                            bytes += read;
                        }
                    }
                    var digest = Convert.ToHexStringLower(hasher.GetHashAndReset());
                    if (bytes != spec.Bytes
                        || !string.Equals(digest, spec.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new LegacyRootImportException(
                            LegacyRootImportErrorCodes.Verify,
                            $"Backup entry '{relative}' failed its size or SHA-256 check.");
                    }
                    if (spec.Database)
                        VerifyDatabaseQuickCheck(databaseTemp!);
                }
                // TarReader stops at the end-of-archive marker without reading the GZip trailer.
                // Drain the stream and verify the CRC/length trailer explicitly: the platform
                // GZipStream treats a missing trailer as a clean end of stream.
                observed.CopyTo(Stream.Null);
                if (!observed.Matches(expectedCrc, expectedSize))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Verify,
                        "The backup archive failed its gzip checksum or length check.");
                }

                if (manifest is null)
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Verify,
                        "The backup has no backup-manifest.json.");
                }
                if (seen.Count != specs.Count)
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Verify,
                        "The backup is missing one or more manifest files.");
                }
                return manifest;
            }
            finally
            {
                if (databaseTemp is not null)
                    LegacyRootImporter.TryDelete(databaseTemp);
            }
        }
        catch (LegacyRootImportException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException or InvalidDataException or JsonException
            or SqliteException)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Verify,
                $"Backup verification failed: {exception.Message}");
        }
    }

    private static (uint Crc, uint Size) ReadGZipTrailer(FileStream file)
    {
        if (file.Length < 18)
            throw new InvalidDataException("The backup archive is too short to be a gzip stream.");
        file.Seek(-8, SeekOrigin.End);
        Span<byte> trailer = stackalloc byte[8];
        file.ReadExactly(trailer);
        file.Seek(0, SeekOrigin.Begin);
        return (
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(trailer[..4]),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..]));
    }

    private sealed class CrcObservationStream(Stream inner) : Stream
    {
        private readonly System.IO.Hashing.Crc32 _crc = new();
        private long _length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public bool Matches(uint crc, uint size)
        {
            var hash = _crc.GetCurrentHash();
            var actual = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hash);
            return actual == crc && unchecked((uint)_length) == size;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            if (read > 0)
            {
                _crc.Append(buffer.AsSpan(offset, read));
                _length += read;
            }
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            if (read > 0)
            {
                _crc.Append(buffer[..read]);
                _length += read;
            }
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    internal static void Extract(
        string archive,
        LegacyBackupManifest manifest,
        string stagingRoot,
        CancellationToken ct)
    {
        var specs = manifest.Files.ToDictionary(file => file.Path, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var file = File.OpenRead(archive);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var entry = tar.GetNextEntry();
                if (entry is null)
                    break;
                if (string.Equals(entry.Name, LegacyRootImporter.ManifestName, StringComparison.Ordinal))
                    continue;
                // See Verify: draining below consumes the GZip trailer after the Tar end marker.
                if (!entry.Name.StartsWith("files/", StringComparison.Ordinal))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Verify,
                        $"Backup entry '{entry.Name}' is unexpected.");
                }
                var relative = entry.Name["files/".Length..];
                if (!specs.TryGetValue(relative, out var spec) || !seen.Add(relative))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Verify,
                        $"Backup entry '{relative}' has no manifest entry.");
                }
                var target = LegacyRootImporter.ResolveWithin(stagingRoot, relative);
                LegacyRootImporter.EnsureSafeDirectory(
                    Path.GetDirectoryName(target)!, LegacyRootImportErrorCodes.Verify);
                using var output = new FileStream(
                    target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long bytes = 0;
                int read;
                while (entry.DataStream is not null
                    && (read = entry.DataStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    hasher.AppendData(buffer, 0, read);
                    bytes += read;
                }
                var digest = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (bytes != spec.Bytes
                    || !string.Equals(digest, spec.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Verify,
                        $"Staged backup entry '{relative}' failed verification.");
                }
            }
            gzip.CopyTo(Stream.Null);
            if (seen.Count != specs.Count)
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Verify,
                    "The backup is missing files while staging.");
            }
        }
        catch (LegacyRootImportException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException or InvalidDataException)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Import,
                $"Could not stage the verified backup: {exception.Message}");
        }
    }

    private static void VerifyDatabaseQuickCheck(string path)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check;";
            using var reader = command.ExecuteReader();
            var rows = 0;
            while (reader.Read())
            {
                rows++;
                if (!string.Equals(reader.GetString(0), "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new LegacyRootImportException(
                        LegacyRootImportErrorCodes.Verify,
                        "The backed-up database failed SQLite quick_check.");
                }
            }
            if (rows == 0)
            {
                throw new LegacyRootImportException(
                    LegacyRootImportErrorCodes.Verify,
                    "The backed-up database quick_check returned no verdict.");
            }
        }
        catch (SqliteException exception)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Verify,
                $"The backed-up database could not be opened: {exception.Message}");
        }
    }

    private static string UniqueArchive(string directory, string stamp)
    {
        var path = Path.Combine(directory, $"legacy-root-{stamp}.tar.gz");
        for (var suffix = 2; File.Exists(path) || File.Exists(path + ".sha256"); suffix++)
            path = Path.Combine(directory, $"legacy-root-{stamp}-{suffix}.tar.gz");
        return path;
    }

    private static void AddBytes(TarWriter tar, string archivePath, byte[] content)
    {
        var entry = new PaxTarEntry(TarEntryType.RegularFile, archivePath)
        {
            DataStream = new MemoryStream(content, writable: false),
            ModificationTime = DateTimeOffset.UnixEpoch,
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
        };
        try
        {
            tar.WriteEntry(entry);
        }
        finally
        {
            entry.DataStream?.Dispose();
        }
    }

    private static void AddFile(TarWriter tar, string archivePath, string sourcePath, long bytes)
    {
        var info = new FileInfo(sourcePath);
        if (!info.Exists || info.Length != bytes)
        {
            throw new LegacyRootImportException(
                LegacyRootImportErrorCodes.Backup,
                $"Backup source '{sourcePath}' changed or disappeared.");
        }
        var entry = new PaxTarEntry(TarEntryType.RegularFile, archivePath)
        {
            DataStream = File.OpenRead(sourcePath),
            ModificationTime = DateTimeOffset.UnixEpoch,
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
        };
        try
        {
            tar.WriteEntry(entry);
        }
        finally
        {
            entry.DataStream?.Dispose();
        }
    }
}
