using System.Text.Json;
using Microsoft.Data.Sqlite;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Read-only access to unfinished effects in a kernel workspace.</summary>
public interface IEffectJournalInspection
{
    /// <summary>Reads intents not closed by a later outcome.</summary>
    Task<IReadOnlyList<JournalEntry>> ReadUnclosedAsync(CancellationToken ct);
}

/// <summary>Read-only access to storage capacity for a kernel workspace.</summary>
public interface IStorageCapacityInspection
{
    /// <summary>Reads available bytes, or null when the platform cannot answer.</summary>
    Task<long?> ReadCapacityAsync(CancellationToken ct);
}

/// <summary>Inspects an existing workspace without opening an effect session or creating the
/// workspace when it is absent.</summary>
public sealed class KernelWorkspaceInspection : IEffectJournalInspection, IStorageCapacityInspection
{
    private readonly string _root;
    private readonly string _journal;

    /// <summary>Creates an inspector for the exact workspace selected by composition.</summary>
    public KernelWorkspaceInspection(KernelWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _root = Path.GetFullPath(workspace.Root);
        _journal = Path.GetFullPath(workspace.Journal);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JournalEntry>> ReadUnclosedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(_journal))
            return Array.Empty<JournalEntry>();

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _journal,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT seq, operation, step, kind, effects, expected FROM journal i
            WHERE i.kind = 0
              AND NOT EXISTS (
                  SELECT 1 FROM journal o
                  WHERE o.step = i.step AND o.kind = 1 AND o.seq > i.seq)
            ORDER BY seq
            """;

        var rows = new List<JournalEntry>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new JournalEntry(
                reader.GetInt64(0),
                new OperationId(reader.GetString(1)),
                new StepId(reader.GetString(2)),
                (JournalKind)reader.GetInt32(3),
                JsonSerializer.Deserialize<List<Effect>>(reader.GetString(4)) ?? [],
                JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(5)) ?? []));
        }

        return rows;
    }

    /// <inheritdoc />
    public Task<long?> ReadCapacityAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult<long?>(
                new DriveInfo(Path.GetPathRoot(_root)!).AvailableFreeSpace);
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException)
        {
            return Task.FromResult<long?>(null);
        }
    }
}
