using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Re.Abi;

namespace Re.Platform.Local;

/// <summary>A durable SQLite component store isolated from the kernel effect journal.</summary>
public sealed class SqliteAppStore : IStore, IStoreAtomic
{
    private const int BusyTimeoutMilliseconds = 5_000;

    // The one product-database schema this build writes. Existing files must already use it;
    // there is no migration path.
    private const int SchemaVersion = 1;

    private static readonly UnixFileMode PrivateDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly UnixFileMode PrivateFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _connectionString;
    private readonly string _path;
    private readonly bool _backupEligible;
    private readonly JsonSerializerOptions _json;
    private readonly Lock _backupGate = new();
    private bool _backupChecked;

    /// <summary>Opens or creates a product-state database at <paramref name="path"/>.</summary>
    public SqliteAppStore(string path, JsonSerializerOptions? json = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        CreatePrivateDirectory(Path.GetDirectoryName(fullPath)!);

        // SQLite opens the final path verbatim. A link here would format, chmod or rewrite the
        // file it names outside the product data root; the store owns a regular file, not a link.
        var existing = new FileInfo(fullPath);
        if (existing.LinkTarget is not null
            || (existing.Exists && (existing.Attributes & FileAttributes.ReparsePoint) != 0))
        {
            throw new InvalidOperationException(
                $"Product database '{fullPath}' is a symbolic link or reparse point; replace it "
                + "with a regular file.");
        }

        var existed = File.Exists(fullPath);
        _path = fullPath;
        _backupEligible = existed;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
        _json = json is null ? new JsonSerializerOptions() : new JsonSerializerOptions(json);
        Initialize(fullPath, existed);
        RestrictFile(fullPath);
    }

    /// <inheritdoc />
    public async Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
        where T : class
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT json FROM components WHERE kind = $kind AND id = $id AND type = $type";
        command.Parameters.AddWithValue("$kind", entity.Kind);
        command.Parameters.AddWithValue("$id", entity.Id);
        command.Parameters.AddWithValue("$type", TypeName(typeof(T)));
        var json = (string?)await command.ExecuteScalarAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<T>(json, _json);
    }

    /// <inheritdoc />
    public async Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        var json = JsonSerializer.Serialize(value, _json);
        await using var connection = await OpenAsync(ct);
        await PrepareWriteAsync(connection, ct);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO components(kind, id, type, json, revision)
            VALUES($kind, $id, $type, $json, 1)
            ON CONFLICT(kind, id) DO UPDATE SET
                type = excluded.type,
                json = excluded.json,
                revision = components.revision + 1
            """;
        command.Parameters.AddWithValue("$kind", entity.Kind);
        command.Parameters.AddWithValue("$id", entity.Id);
        command.Parameters.AddWithValue("$type", TypeName(typeof(T)));
        command.Parameters.AddWithValue("$json", json);
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
        where T : class
    {
        await using var connection = await OpenAsync(ct);
        await PrepareWriteAsync(connection, ct);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM components WHERE kind = $kind AND id = $id";
        command.Parameters.AddWithValue("$kind", entity.Kind);
        command.Parameters.AddWithValue("$id", entity.Id);
        var changed = await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return changed != 0;
    }

    /// <inheritdoc />
    public async Task<StoreWriteResult<T>> TryAddAsync<T>(
        EntityRef entity,
        T value,
        CancellationToken ct = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        var json = JsonSerializer.Serialize(value, _json);
        await using var connection = await OpenAsync(ct);
        await PrepareWriteAsync(connection, ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO components(kind, id, type, json, revision)
            VALUES($kind, $id, $type, $json, 1)
            ON CONFLICT(kind, id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$kind", entity.Kind);
        command.Parameters.AddWithValue("$id", entity.Id);
        command.Parameters.AddWithValue("$type", TypeName(typeof(T)));
        command.Parameters.AddWithValue("$json", json);
        var changed = await command.ExecuteNonQueryAsync(ct);
        return changed == 1
            ? new StoreWriteResult<T>(StoreWriteStatus.Written, 1, value)
            : new StoreWriteResult<T>(StoreWriteStatus.AlreadyExists, 0, null);
    }

    /// <inheritdoc />
    public async Task<StoreWriteResult<T>> UpdateAsync<T>(
        EntityRef entity,
        Func<T, T> update,
        CancellationToken ct = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(update);
        await using var connection = await OpenAsync(ct);
        await PrepareWriteAsync(connection, ct);
        // The read and the write share one immediate transaction: two CLI processes cannot both
        // read the same revision and then overwrite each other's result.
        using var transaction = connection.BeginTransaction(deferred: false);
        var type = TypeName(typeof(T));
        string? json;
        long revision;
        await using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText =
                "SELECT type, json, revision FROM components WHERE kind = $kind AND id = $id";
            read.Parameters.AddWithValue("$kind", entity.Kind);
            read.Parameters.AddWithValue("$id", entity.Id);
            await using var reader = await read.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                transaction.Rollback();
                return new StoreWriteResult<T>(StoreWriteStatus.Missing, 0, null);
            }

            if (!string.Equals(reader.GetString(0), type, StringComparison.Ordinal))
            {
                transaction.Rollback();
                return new StoreWriteResult<T>(StoreWriteStatus.TypeMismatch, 0, null);
            }

            json = reader.GetString(1);
            revision = reader.GetInt64(2);
        }

        var current = JsonSerializer.Deserialize<T>(json, _json);
        if (current is null)
        {
            transaction.Rollback();
            return new StoreWriteResult<T>(StoreWriteStatus.TypeMismatch, 0, null);
        }

        var next = update(current);
        ArgumentNullException.ThrowIfNull(next);
        var nextJson = JsonSerializer.Serialize(next, _json);
        await using (var write = connection.CreateCommand())
        {
            write.Transaction = transaction;
            write.CommandText =
                """
                UPDATE components
                SET json = $json, revision = revision + 1
                WHERE kind = $kind AND id = $id
                """;
            write.Parameters.AddWithValue("$kind", entity.Kind);
            write.Parameters.AddWithValue("$id", entity.Id);
            write.Parameters.AddWithValue("$json", nextJson);
            var changed = await write.ExecuteNonQueryAsync(ct);
            if (changed != 1)
            {
                transaction.Rollback();
                return new StoreWriteResult<T>(StoreWriteStatus.Missing, 0, null);
            }
        }

        await transaction.CommitAsync(ct);
        return new StoreWriteResult<T>(StoreWriteStatus.Written, revision + 1, next);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
        [EnumeratorCancellation] CancellationToken ct = default) where T : class
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT kind, id, json FROM components
            WHERE type = $type
            ORDER BY kind, id
            """;
        command.Parameters.AddWithValue("$type", TypeName(typeof(T)));
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var value = JsonSerializer.Deserialize<T>(reader.GetString(2), _json);
            if (value is not null)
                yield return (new EntityRef(reader.GetString(0), reader.GetString(1)), value);
        }
    }

    /// <summary>Reads database presence and schema support at <paramref name="path"/> without
    /// creating it, opening it read-write, or reading any stored component. A doctor calls this to
    /// classify durable product state without the side effects of the read-write constructor.</summary>
    public static ProductStoreHealth InspectHealth(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            return ProductStoreHealth.Absent;

        try
        {
            using var connection = OpenReadOnly(fullPath);
            var version = ScalarInt(connection, "PRAGMA user_version");
            if (version > SchemaVersion)
                return ProductStoreHealth.SchemaUnsupported;

            // A schema at or below the supported version must still carry the components table this
            // build reads; a probe query that binds against it decides readability without reading a
            // row. Version 0 means a file exists but was never initialized, which is unreadable as a
            // product store rather than absent.
            if (version == 0)
                return ProductStoreHealth.Unreadable;

            ProbeSchema(connection);
            return ProductStoreHealth.Ok;
        }
        catch (SqliteException)
        {
            return ProductStoreHealth.Unreadable;
        }
        catch (IOException)
        {
            return ProductStoreHealth.Unreadable;
        }
        catch (UnauthorizedAccessException)
        {
            return ProductStoreHealth.Unreadable;
        }
    }

    /// <summary>Inspects durable product state at <paramref name="path"/> without creating or
    /// modifying the file. Reports presence, the stored schema version, the version this build
    /// supports, an integrity verdict, and a message naming the next action.</summary>
    public static ProductStoreInspection Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            return new ProductStoreInspection(
                Exists: false,
                UserVersion: null,
                SupportedVersion: SchemaVersion,
                Integrity: ProductStoreIntegrity.NotChecked,
                Message: $"No product database at '{fullPath}' yet; it is created on first run.");
        }

        try
        {
            using var connection = OpenReadOnly(fullPath);
            var version = ScalarInt(connection, "PRAGMA user_version");
            var (integrity, detail) = CheckIntegrity(connection);
            return new ProductStoreInspection(
                Exists: true,
                UserVersion: version,
                SupportedVersion: SchemaVersion,
                Integrity: integrity,
                Message: DescribeState(fullPath, version, integrity, detail));
        }
        catch (SqliteException ex)
        {
            return Unreadable(fullPath, ex.Message);
        }
        catch (IOException ex)
        {
            return Unreadable(fullPath, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unreadable(fullPath, ex.Message);
        }
    }

    private void Initialize(string fullPath, bool existed)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        Execute(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}");

        // Read the version before any pragma that writes the file, so an unsupported schema is
        // refused with the file byte-for-byte untouched.
        var version = ScalarInt(connection, "PRAGMA user_version");
        if (version > SchemaVersion)
            throw NewerSchemaRefusal(fullPath, version);

        if (version == 0)
        {
            if (existed)
                throw new InvalidOperationException(
                    $"Product database '{fullPath}' has no schema version. This build does not "
                    + "migrate old databases; move it aside to let rl create a current one.");

            Configure(connection);
            using var transaction = connection.BeginTransaction();
            CreateComponentSchema(connection, transaction);
            Execute(transaction, $"PRAGMA user_version={SchemaVersion}");
            transaction.Commit();
        }

        ValidateSchema(connection);
    }

    /// <summary>Takes the once-per-day restore point immediately before the first write, not when a
    /// read-only command opens the database. The snapshot still precedes every mutation it is meant
    /// to protect; a fresh database has no prior state to copy.</summary>
    private void EnsureBackupBeforeWrite(SqliteConnection connection)
    {
        if (!_backupEligible || _backupChecked)
            return;
        lock (_backupGate)
        {
            if (_backupChecked)
                return;
            ProductStoreBackup.CreateIfDue(_path, connection, DateTimeOffset.UtcNow);
            _backupChecked = true;
        }
    }

    private static void CreateComponentSchema(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            CREATE TABLE components(
                kind     TEXT NOT NULL,
                id       TEXT NOT NULL,
                type     TEXT NOT NULL,
                json     TEXT NOT NULL,
                revision INTEGER NOT NULL CHECK(revision > 0),
                PRIMARY KEY(kind, id)) WITHOUT ROWID;
            CREATE INDEX components_type ON components(type, kind, id);
            """;
        command.ExecuteNonQuery();
    }

    private static void ValidateSchema(SqliteConnection connection)
    {
        try
        {
            ProbeSchema(connection);
        }
        catch (SqliteException ex)
        {
            throw new InvalidOperationException("Product database schema is invalid.", ex);
        }
    }

    private static void ProbeSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT kind, id, type, json, revision FROM components WHERE 0";
        command.ExecuteReader().Dispose();
    }

    private static (ProductStoreIntegrity Verdict, string? Detail) CheckIntegrity(
        SqliteConnection connection)
    {
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check";
            using var reader = command.ExecuteReader();
            var rows = 0;
            string? problem = null;
            while (reader.Read())
            {
                rows++;
                var result = reader.GetString(0);
                if (problem is null && !string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    problem = result;
            }

            if (rows == 0)
                return (ProductStoreIntegrity.Unreadable, "quick_check returned no verdict");
            return problem is null
                ? (ProductStoreIntegrity.Ok, null)
                : (ProductStoreIntegrity.Failed, problem);
        }
        catch (SqliteException ex)
        {
            return (ProductStoreIntegrity.Unreadable, ex.Message);
        }
    }

    private static string DescribeState(
        string fullPath, int version, ProductStoreIntegrity integrity, string? detail)
    {
        if (version > SchemaVersion)
            return NewerSchemaMessage(fullPath, version);

        if (integrity == ProductStoreIntegrity.Failed)
        {
            return $"Product database '{fullPath}' is damaged ({detail}). The schema version is "
                + $"{version} of {SchemaVersion}. Move the file aside and let rl recreate it: "
                + $"mv '{fullPath}' '{fullPath}.corrupt'";
        }

        if (integrity == ProductStoreIntegrity.Unreadable)
            return UnreadableMessage(fullPath, detail ?? "the integrity check could not run");

        if (version == 0)
        {
            return $"Product database '{fullPath}' exists without a schema version. This build does "
                + "not migrate old databases; move the file aside and let rl recreate it.";
        }

        return $"Product database '{fullPath}' uses schema {version} of {SchemaVersion} and passed an "
            + "integrity check.";
    }

    private static ProductStoreInspection Unreadable(string fullPath, string detail) =>
        new(
            Exists: true,
            UserVersion: null,
            SupportedVersion: SchemaVersion,
            Integrity: ProductStoreIntegrity.Unreadable,
            Message: UnreadableMessage(fullPath, detail));

    private static string UnreadableMessage(string fullPath, string detail) =>
        $"Product database '{fullPath}' could not be read ({detail}). The file may be corrupt or "
        + $"its permissions may deny access. Move it aside and let rl recreate it: "
        + $"mv '{fullPath}' '{fullPath}.corrupt'";

    private static InvalidOperationException NewerSchemaRefusal(string fullPath, int found) =>
        new(NewerSchemaMessage(fullPath, found));

    private static string NewerSchemaMessage(string fullPath, int found) =>
        $"Product database '{fullPath}' uses schema {found}, which is newer than supported schema "
        + $"{SchemaVersion}. Your data is intact and was not modified. Install a newer rl release to "
        + $"open it, or move it aside to let this build start fresh: mv '{fullPath}' "
        + $"'{fullPath}.bak-v{found}'";

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct);
            await ConfigureAsync(connection, ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static SqliteConnection OpenReadOnly(string fullPath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        Execute(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}");
        return connection;
    }

    private static void Configure(SqliteConnection connection)
    {
        Execute(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}");
        Execute(connection, "PRAGMA journal_mode=WAL");
        Execute(connection, "PRAGMA synchronous=FULL");
    }

    private async Task PrepareWriteAsync(SqliteConnection connection, CancellationToken ct)
    {
        EnsureBackupBeforeWrite(connection);
        // journal_mode is persistent in the file; synchronous is per connection. A read must not
        // pay a file-locking pragma, while a write keeps the same WAL + FULL durability as before.
        await ExecuteAsync(connection, "PRAGMA journal_mode=WAL", ct);
        await ExecuteAsync(connection, "PRAGMA synchronous=FULL", ct);
    }

    private static async Task ConfigureAsync(SqliteConnection connection, CancellationToken ct)
    {
        await ExecuteAsync(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}", ct);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteTransaction transaction, string sql)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static int ScalarInt(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void CreatePrivateDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsLinux())
            return;
        // An existing data root must still be repaired, but the common read path must not issue a
        // chmod syscall (and metadata write) on every command.
        if (File.GetUnixFileMode(directory) != PrivateDirectoryMode)
            File.SetUnixFileMode(directory, PrivateDirectoryMode);
    }

    private static void RestrictFile(string path)
    {
        if (OperatingSystem.IsLinux() && File.GetUnixFileMode(path) != PrivateFileMode)
            File.SetUnixFileMode(path, PrivateFileMode);
    }

    // A stable key: the full type name does not change when the assembly version changes.
    // An assembly-qualified name embeds Version/Culture/PublicKeyToken, so an upgraded binary reads
    // its own rows as a different component and every account or instance appears to vanish.
    private static string TypeName(Type type) =>
        type.FullName
        ?? throw new InvalidOperationException($"Stored type '{type}' has no full name.");
}
