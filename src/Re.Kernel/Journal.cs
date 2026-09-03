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
    IReadOnlyDictionary<string, string> Expected);

/// <summary>The write-ahead journal: the only authoritative record of what the platform intended and
/// what it achieved. An intent is durable before the first external byte of its barrier, which is
/// what makes an interrupted operation recoverable instead of mysterious.
///
/// <para>It records INTENTIONS, not data. It is not a backup: it says "I was about to put this
/// content at this target", never what the previous bytes were.</para></summary>
public interface IJournal : IAsyncDisposable
{
    /// <summary>Records the intent of every step in a barrier and makes them durable in ONE commit,
    /// before any of the barrier's effects run.
    ///
    /// <para>The barrier is simultaneously the unit of atomicity and the unit of fsync, and that is
    /// not an optimization but a condition of working at all: one honest fsync per step measures at
    /// ~247 steps/s against a hardware ceiling of ~511 fsync/s, which would make a 100 000-step plan
    /// spend about 407 seconds in journalling alone. Batched at 128 the same plan spends 3.3
    /// seconds. Replay after a crash covers at most one barrier, which is safe because steps are
    /// idempotent.</para></summary>
    /// <param name="operation">The operation these steps belong to.</param>
    /// <param name="steps">The barrier's steps, with the fingerprints each promises to produce.</param>
    /// <param name="ct">Cancellation.</param>
    Task WriteIntentsAsync(
        OperationId operation,
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
        CancellationToken ct);

    /// <summary>Records the outcome of every step in a barrier in one commit, after their
    /// post-checks passed.</summary>
    /// <param name="operation">The operation these steps belong to.</param>
    /// <param name="steps">The steps that completed.</param>
    /// <param name="ct">Cancellation.</param>
    Task WriteOutcomesAsync(
        OperationId operation,
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
        CancellationToken ct);

    /// <summary>Every intent not closed by an outcome recorded after it. This is what recovery works
    /// from: the set of steps the platform was in the middle of when it stopped existing.
    ///
    /// <para>"After" is load-bearing: a re-application of a step that already completed writes a new
    /// intent for the same step id, and the old outcome — recorded before this intent existed —
    /// must not close it. Matching on the step id alone would make every interrupted re-application
    /// invisible to recovery, which is the one case the journal exists to catch.</para></summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The unclosed intents, oldest first.</returns>
    Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct);

    /// <summary>Reads the whole journal, oldest first. For audit surfaces and postmortems.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Every row.</returns>
    Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct);
}

/// <summary>A journal on SQLite in WAL mode with full synchronization. Deliberately boring: this file
/// is the single authoritative writer, so its corruption is a total platform failure, and that argues
/// for a proven engine over a clever one.</summary>
public sealed class SqliteJournal : IJournal
{
    private readonly SqliteConnection _connection;

    /// <summary>Opens (creating if needed) a journal at <paramref name="path"/>.</summary>
    /// <param name="path">File path for the journal database.</param>
    public SqliteJournal(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        _connection.Open();

        // WAL so readers never block the writer; FULL because an intent that is not durable before
        // the effect is not an intent at all. The cost is paid per BARRIER, not per step.
        Execute("PRAGMA journal_mode=WAL");
        Execute("PRAGMA synchronous=FULL");
        Execute("""
            CREATE TABLE IF NOT EXISTS journal(
                seq       INTEGER PRIMARY KEY AUTOINCREMENT,
                operation TEXT NOT NULL,
                step      TEXT NOT NULL,
                kind      INTEGER NOT NULL,
                effects   TEXT NOT NULL,
                expected  TEXT NOT NULL)
            """);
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

        // ONE transaction for the whole barrier: one fsync, not one per step.
        await using var transaction = (SqliteTransaction)await _connection.BeginTransactionAsync(ct);
        await using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO journal(operation, step, kind, effects, expected) VALUES($o,$s,$k,$e,$x)";
        var o = command.Parameters.Add("$o", SqliteType.Text);
        var s = command.Parameters.Add("$s", SqliteType.Text);
        var k = command.Parameters.Add("$k", SqliteType.Integer);
        var e = command.Parameters.Add("$e", SqliteType.Text);
        var x = command.Parameters.Add("$x", SqliteType.Text);

        foreach (var (step, expected) in steps)
        {
            o.Value = operation.Value;
            s.Value = step.Id.Value;
            k.Value = (int)kind;
            e.Value = JsonSerializer.Serialize(step.Effects);
            x.Value = JsonSerializer.Serialize(expected);
            await command.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct) =>
        await QueryAsync(
            """
            SELECT seq, operation, step, kind, effects, expected FROM journal i
            WHERE i.kind = 0
              AND NOT EXISTS (
                  SELECT 1 FROM journal o
                  WHERE o.step = i.step AND o.kind = 1 AND o.seq > i.seq)
            ORDER BY seq
            """, ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct) =>
        await QueryAsync(
            "SELECT seq, operation, step, kind, effects, expected FROM journal ORDER BY seq", ct);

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
                    ?? new Dictionary<string, string>()));
        return rows;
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
