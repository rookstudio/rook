using Re.Abi;
using Re.Application;
using Re.Application.Operations;

namespace Re.LauncherHost;

/// <summary>One terminal command session in the product store. It carries the summary a list needs,
/// the terminal error and exit code, and the bounded frames an attach replays; it is written only
/// after the session ends, so its presence always means the command reached a terminal.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record DaemonCommandHistoryRecord
{
    public const string ComponentId = "re.daemon/command-history";
    public const int SchemaVersion = 1;

    public string OperationId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public OperationStatus Status { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public string Error { get; init; } = string.Empty;
    public int ExitCode { get; init; }
    public IReadOnlyList<DaemonFrame> Frames { get; init; } = [];
}

/// <summary>An <see cref="ICommandHistoryStore"/> over the component store. The newest
/// <see cref="MaxEntries"/> sessions survive a daemon restart; older rows are deleted on write, so
/// Activity has a durable past without growing product state without bound.</summary>
internal sealed class StoreCommandHistory(IStore store) : ICommandHistoryStore
{
    internal const int MaxEntries = 64;

    private static EntityRef Ref(string operationId) =>
        new(DaemonCommandHistoryRecord.ComponentId, operationId);

    public async Task SaveAsync(CommandHistoryEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await store.SetAsync(
            Ref(entry.OperationId),
            new DaemonCommandHistoryRecord
            {
                OperationId = entry.OperationId,
                Title = entry.Title,
                Status = entry.Status,
                StartedAt = entry.StartedAt,
                CompletedAt = entry.CompletedAt,
                Error = entry.Error,
                ExitCode = entry.ExitCode,
                Frames = entry.Frames,
            },
            ct).ConfigureAwait(false);
        await PruneAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CommandHistoryEntry>> LoadAsync(CancellationToken ct)
    {
        var records = new List<DaemonCommandHistoryRecord>();
        await foreach (var (_, record) in store.QueryAsync<DaemonCommandHistoryRecord>(ct)
            .ConfigureAwait(false))
            records.Add(record);
        records.Sort((left, right) => right.StartedAt.CompareTo(left.StartedAt));
        return records.Take(MaxEntries).Select(ToEntry).ToArray();
    }

    private async Task PruneAsync(CancellationToken ct)
    {
        var rows = new List<(EntityRef Entity, DaemonCommandHistoryRecord Record)>();
        await foreach (var row in store.QueryAsync<DaemonCommandHistoryRecord>(ct)
            .ConfigureAwait(false))
            rows.Add(row);
        if (rows.Count <= MaxEntries)
            return;
        rows.Sort((left, right) => left.Record.StartedAt.CompareTo(right.Record.StartedAt));
        foreach (var row in rows.Take(rows.Count - MaxEntries))
            await store.DeleteAsync<DaemonCommandHistoryRecord>(row.Entity, ct)
                .ConfigureAwait(false);
    }

    private static CommandHistoryEntry ToEntry(DaemonCommandHistoryRecord record) =>
        new(
            record.OperationId,
            record.Title,
            record.Status,
            record.StartedAt,
            record.CompletedAt,
            record.Error,
            record.ExitCode,
            record.Frames);
}
