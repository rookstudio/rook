using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Re.Abi;

namespace Re.Platform.Local;

/// <summary>A durable SQLite component store isolated from the kernel effect journal.</summary>
public sealed class SqliteAppStore : IStore
{
    private const int SchemaVersion = 2;
    private const int BusyTimeoutMilliseconds = 5_000;
    private readonly string _connectionString;
    private readonly JsonSerializerOptions _json;

    /// <summary>Opens or creates a product-state database at <paramref name="path"/>.</summary>
    public SqliteAppStore(string path, JsonSerializerOptions? json = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
        _json = json is null ? new JsonSerializerOptions() : new JsonSerializerOptions(json);
        Initialize();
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
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = fullPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();
            Execute(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}");
            var version = ScalarInt(connection, "PRAGMA user_version");
            if (version > SchemaVersion)
                return ProductStoreHealth.SchemaUnsupported;

            // A schema at or below the supported version must still carry the components table this
            // build reads; a probe query that binds against it decides readability without reading a
            // row. Version 0 means a file exists but was never initialized, which is unreadable as a
            // product store rather than absent.
            if (version == 0)
                return ProductStoreHealth.Unreadable;

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT kind, id, type, json, revision FROM components WHERE 0";
            command.ExecuteReader().Dispose();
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

    private void Initialize()
    {
        using var connection = Open();
        var version = ScalarInt(connection, "PRAGMA user_version");
        if (version > SchemaVersion)
        {
            throw new InvalidOperationException(
                $"Product database schema {version} is newer than supported schema {SchemaVersion}.");
        }

        if (version == 0)
        {
            CreateSchema(connection);
            return;
        }

        ValidateSchema(connection);
        if (version < SchemaVersion)
            MigrateTypeNames(connection);
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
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
            PRAGMA user_version=1;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Schema 2 replaced assembly-qualified type keys with the stable full name. A key
    /// carrying an assembly version makes every stored account and instance invisible after an
    /// upgrade, so an old row is rewritten before the database is used.</summary>
    private static void MigrateTypeNames(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE components
            SET type = substr(type, 1, instr(type, ', ') - 1)
            WHERE instr(type, ', Version=') > 0 AND instr(type, ', ') > 0;
            PRAGMA user_version=2;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static void ValidateSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT kind, id, type, json, revision FROM components WHERE 0";
        try
        {
            command.ExecuteReader().Dispose();
        }
        catch (SqliteException ex)
        {
            throw new InvalidOperationException("Product database schema is invalid.", ex);
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        Configure(connection);
        return connection;
    }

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

    private static void Configure(SqliteConnection connection)
    {
        Execute(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}");
        Execute(connection, "PRAGMA journal_mode=WAL");
        Execute(connection, "PRAGMA synchronous=FULL");
    }

    private static async Task ConfigureAsync(SqliteConnection connection, CancellationToken ct)
    {
        await ExecuteAsync(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds}", ct);
        await ExecuteAsync(connection, "PRAGMA journal_mode=WAL", ct);
        await ExecuteAsync(connection, "PRAGMA synchronous=FULL", ct);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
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

    // A stable key: the full type name does not change when MinVer raises the assembly version.
    // An assembly-qualified name embeds Version/Culture/PublicKeyToken, so an upgraded binary reads
    // its own rows as a different component and every account or instance appears to vanish.
    private static string TypeName(Type type) =>
        type.FullName
        ?? throw new InvalidOperationException($"Stored type '{type}' has no full name.");
}
