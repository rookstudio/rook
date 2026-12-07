using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Re.Platform.Local;

/// <summary>A point-in-time SQLite snapshot of the product database, taken at most once per UTC day.
/// This is independent of schema migration: the current schema is already validated, and the backup
/// is the restore point for accidental deletion or a bad write by the launcher or a module.</summary>
internal static class ProductStoreBackup
{
    internal const int RetainedBackups = 7;

    private static readonly UnixFileMode PrivateDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly UnixFileMode PrivateFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Creates today's snapshot unless it already exists. Returns its path, or null when
    /// the source is absent or the snapshot could not be written. A backup failure never prevents
    /// the launcher from opening its own database.</summary>
    internal static string? CreateIfDue(
        string databasePath,
        SqliteConnection source,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(source);
        if (!File.Exists(databasePath))
            return null;

        var directory = databasePath + ".backups";
        var name = "product-"
            + now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            + ".db";
        var destination = Path.Combine(directory, name);
        if (File.Exists(destination))
            return destination;

        var temporary = destination + "." + Guid.NewGuid().ToString("n") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            RestrictDirectory(directory);
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder
                   {
                       DataSource = temporary,
                       Mode = SqliteOpenMode.ReadWriteCreate,
                       Pooling = false,
                   }.ToString()))
            {
                target.Open();
                source.BackupDatabase(target);
            }
            RestrictFile(temporary);
            File.Move(temporary, destination, overwrite: false);
            Prune(directory);
            return destination;
        }
        catch (Exception exception) when (exception is
            IOException or UnauthorizedAccessException or SqliteException)
        {
            TryDelete(temporary);
            return null;
        }
    }

    /// <summary>Writes a consistent SQLite snapshot to <paramref name="destination"/>. The caller
    /// owns the destination path and is responsible for its directory and mode.</summary>
    internal static void CreateSnapshot(string databasePath, string destination)
    {
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        source.Open();
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destination,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        target.Open();
        source.BackupDatabase(target);
    }

    private static void Prune(string directory)
    {
        var files = Directory.EnumerateFiles(directory, "product-*.db")
            .Where(path => Path.GetFileName(path).Length == "product-yyyyMMdd.db".Length)
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();
        foreach (var path in files.Take(Math.Max(0, files.Length - RetainedBackups)))
            TryDelete(path);
    }

    private static void RestrictDirectory(string path)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, PrivateDirectoryMode);
    }

    private static void RestrictFile(string path)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, PrivateFileMode);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary snapshot is harmless; the next run retries.
        }
    }
}
