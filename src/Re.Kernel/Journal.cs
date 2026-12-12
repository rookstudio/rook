using System.Text.Json;
using Microsoft.Data.Sqlite;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>What a journal row says happened.</summary>
public enum JournalKind
{
    /// <summary>An intention to act, written and made durable BEFORE the effect.</summary>
    Intent,

    /// <summary>What actually happened, written after the post-check passed.</summary>
    Outcome
}

/// <summary>One journal row.</summary>
/// <param name="Sequence">Monotonic position; also the opaque reference a diagnostic points at.</param>
/// <param name="Operation">The operation this row belongs to.</param>
/// <param name="Step">The step this row is about.</param>
/// <param name="Kind">Intent or outcome.</param>
/// <param name="Effects">The step's declared effects, as written at intent time.</param>
/// <param name="Expected">Fingerprints the step promised to produce, by effect target.</param>
public sealed record JournalEntry(
    long Sequence,
    OperationId Operation,
    StepId Step,
    JournalKind Kind,
    IReadOnlyList<Effect> Effects,
    IReadOnlyDictionary<string, string> Expected)
{
    /// <summary>Which declared realm root the step's targets are relative to, or null for the
    /// session's default root. An init-only member so a journal written before roots existed still
    /// reads as the single-root world it was written for.</summary>
    public string? Root { get; init; }
}

/// <summary>The authoritative write-ahead journal: an intent is durable before the first external byte of its barrier; it records intentions, not previous data, so it is not a backup.</summary>
public interface IJournal : IAsyncDisposable
{
    /// <summary>Makes every step's intent in the barrier durable in one commit, before any of its effects; the barrier is the unit of both atomicity and fsync, and replay after a crash covers at most one barrier.</summary>
    Task WriteIntentsAsync(
        OperationId operation,
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
        CancellationToken ct);

    /// <summary>Records the outcome of every step in the barrier in one commit, after their post-checks passed.</summary>
    Task WriteOutcomesAsync(
        OperationId operation,
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
        CancellationToken ct);

    /// <summary>Every intent not closed by an outcome recorded after it (the set recovery works from); "after" matters because a re-application's new intent must not be closed by the old outcome.</summary>
    Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct);

    /// <summary>Reads the whole journal, oldest first. For audit surfaces and postmortems.</summary>
    Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct);
}

/// <summary>A journal on SQLite in WAL mode with full synchronization; the single authoritative writer, so a proven engine over a clever one.</summary>
public sealed class SqliteJournal : IJournal
{
    private readonly SqliteConnection _connection;

    /// <summary>Opens (creating if needed) a journal at <paramref name="path"/>.</summary>
    public SqliteJournal(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        _connection.Open();

        // WAL: readers never block the writer. FULL: an intent not durable before the effect is not
        // an intent. The cost is paid per barrier, not per step.
        Execute("PRAGMA journal_mode=WAL");
        Execute("PRAGMA synchronous=FULL");
        // The journal records every effect and the paths it touched; it is owner-only like the
        // product store. SQLite creates the -wal/-shm sidecars with the database's mode.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Execute("""
            CREATE TABLE IF NOT EXISTS journal(
                seq       INTEGER PRIMARY KEY AUTOINCREMENT,
                operation TEXT NOT NULL,
                step      TEXT NOT NULL,
                kind      INTEGER NOT NULL,
                effects   TEXT NOT NULL,
                expected  TEXT NOT NULL,
                root      TEXT NULL)
            """);
        // A journal written before realm roots existed has no root column. Adding it in place keeps
        // every old row readable (its null root is the single world it was written for) and costs
        // one ALTER on the first open of an existing workspace.
        if (!HasColumn("root"))
            Execute("ALTER TABLE journal ADD COLUMN root TEXT");
        Execute("CREATE INDEX IF NOT EXISTS journal_step ON journal(step, kind)");
    }

    /// <inheritdoc />
    public Task WriteIntentsAsync(
        OperationId operation,
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
        CancellationToken ct) => WriteBatchAsync(operation, steps, JournalKind.Intent, ct);

    /// <inheritdoc />
    public Task WriteOutcomesAsync(
        OperationId operation,
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
        CancellationToken ct) => WriteBatchAsync(operation, steps, JournalKind.Outcome, ct);

    private async Task WriteBatchAsync(
        OperationId operation,
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
        JournalKind kind,
        CancellationToken ct)
    {
        if (steps.Count == 0)
            return;

        // A barrier is a set of distinct intentions. Two steps sharing one id would make the
        // outcome ambiguous: recovery could not say which intent a later row closed, so the
        // duplicate is refused before any row is written rather than guessed about after a crash.
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (step, _) in steps)
        {
            if (!ids.Add(step.Id.Value))
                throw new ArgumentException(
                    $"barrier contains the duplicate step id '{step.Id.Value}'", nameof(steps));
        }

        // ONE transaction for the whole barrier: one fsync, not one per step.
        await using var transaction = (SqliteTransaction)await _connection.BeginTransactionAsync(ct);
        await using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO journal(operation, step, kind, effects, expected, root) " +
            "VALUES($o,$s,$k,$e,$x,$r)";
        var o = command.Parameters.Add("$o", SqliteType.Text);
        var s = command.Parameters.Add("$s", SqliteType.Text);
        var k = command.Parameters.Add("$k", SqliteType.Integer);
        var e = command.Parameters.Add("$e", SqliteType.Text);
        var x = command.Parameters.Add("$x", SqliteType.Text);
        var r = command.Parameters.Add("$r", SqliteType.Text);

        foreach (var (step, expected) in steps)
        {
            o.Value = operation.Value;
            s.Value = step.Id.Value;
            k.Value = (int)kind;
            e.Value = JsonSerializer.Serialize(step.Effects);
            x.Value = JsonSerializer.Serialize(expected);
            // The root map is part of the operation's durable record: recovery needs to know which
            // directory a relative target was written against, and a null root is the default world.
            r.Value = (object?)step.Root ?? DBNull.Value;
            await command.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct) =>
        await QueryAsync(
            """
            SELECT seq, operation, step, kind, effects, expected, root FROM journal i
            WHERE i.kind = 0
              AND NOT EXISTS (
                  SELECT 1 FROM journal o
                  WHERE o.step = i.step AND o.kind = 1 AND o.seq > i.seq)
            ORDER BY seq
            """, ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct) =>
        await QueryAsync(
            "SELECT seq, operation, step, kind, effects, expected, root FROM journal ORDER BY seq",
            ct);

    private async Task<IReadOnlyList<JournalEntry>> QueryAsync(string sql, CancellationToken ct)
    {
        var rows = new List<JournalEntry>();
        await using var command = _connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new JournalEntry(
                reader.GetInt64(0),
                new OperationId(reader.GetString(1)),
                new StepId(reader.GetString(2)),
                (JournalKind)reader.GetInt32(3),
                JsonSerializer.Deserialize<List<Effect>>(reader.GetString(4)) ?? new List<Effect>(),
                JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(5))
                    ?? new Dictionary<string, string>())
            {
                Root = reader.IsDBNull(6) ? null : reader.GetString(6),
            });
        return rows;
    }

    private bool HasColumn(string name)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(journal)";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), name, StringComparison.Ordinal))
                return true;
        return false;
    }

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        SqliteConnection.ClearAllPools();
    }
}
