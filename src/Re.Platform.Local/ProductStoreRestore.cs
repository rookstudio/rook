using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Re.Platform.Local;

/// <summary>Hands a restored product database to the next launcher start without replacing the
/// open database underneath the running process. The restore command validates the staged copy
/// and writes <c>product.db.restore</c>; startup adopts it before any store is opened.</summary>
public static class ProductStoreRestore
{
    /// <summary>The sibling file the restore command writes.</summary>
    public const string PendingSuffix = ".restore";

    /// <summary>Validates and atomically stages a database for the next start.</summary>
    public static void Stage(string source, string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (!File.Exists(source))
            throw new InvalidOperationException($"Restored database '{source}' is missing.");
        if (new FileInfo(source).LinkTarget is not null)
            throw new InvalidOperationException(
                $"Restored database '{source}' is a symbolic link; restore a regular file.");
        Validate(source);

        var pending = databasePath + PendingSuffix;
        // A unique temporary name cannot be pre-planted as a link, and SQLite's backup API carries
        // committed WAL rows that a plain copy of the main file would lose.
        var temporary = pending + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ProductStoreBackup.CreateSnapshot(source, temporary);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, pending, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
            TryDelete(temporary + "-wal");
            TryDelete(temporary + "-shm");
        }
    }

    /// <summary>Adopts a pending restore before the current process opens the store. The previous
    /// database and its sidecars are kept beside it as <c>product.db.pre-restore-*</c>.</summary>
    public static void AdoptPending(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var pending = databasePath + PendingSuffix;
        if (!File.Exists(pending))
            return;
        if (new FileInfo(pending).LinkTarget is not null)
            throw new InvalidOperationException(
                $"Pending restore '{pending}' is a symbolic link; refusing to adopt it.");
        if (new FileInfo(databasePath).LinkTarget is not null)
            throw new InvalidOperationException(
                $"Database '{databasePath}' is a symbolic link; refusing to replace it.");
        Validate(pending);

        // A read-only validation can leave empty WAL sidecars beside a WAL-mode database.
        // The staged snapshot carries its committed state; these sidecars are not part of it.
        TryDelete(pending + "-wal");
        TryDelete(pending + "-shm");

        var stamp = DateTimeOffset.UtcNow.ToString(
            "yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var previous = databasePath + ".pre-restore-" + stamp;
        if (File.Exists(databasePath))
            File.Move(databasePath, previous);
        MoveIfExists(databasePath + "-wal", previous + "-wal");
        MoveIfExists(databasePath + "-shm", previous + "-shm");
        File.Move(pending, databasePath);
    }

    private static void Validate(string path)
    {
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            };
            using var connection = new SqliteConnection(builder.ToString());
            connection.Open();
            using var check = connection.CreateCommand();
            check.CommandText = "PRAGMA quick_check;";
            if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Restored database '{path}' failed SQLite quick_check.");
            }

            using var version = connection.CreateCommand();
            version.CommandText = "PRAGMA user_version;";
            var schema = Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (schema != 1)
            {
                throw new InvalidOperationException(
                    $"Restored database '{path}' uses schema {schema}; this launcher opens schema 1.");
            }

            // The version number is not the schema: a schema-1 file can lack the table the store
            // actually queries. Probe it before the working database is moved aside.
            using var components = connection.CreateCommand();
            components.CommandText =
                "SELECT kind, id, type, json, revision FROM components WHERE 0";
            components.ExecuteReader().Dispose();
        }
        catch (SqliteException exception)
        {
            throw new InvalidOperationException(
                $"Restored database '{path}' cannot be opened: {exception.Message}", exception);
        }
    }

    private static void MoveIfExists(string source, string destination)
    {
        if (File.Exists(source))
            File.Move(source, destination);
    }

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
}
