using Re.Abi;
using Re.Application.Operations;

namespace Re.Cli.App;

/// <summary>The durable row backing one in-flight operation. It carries only what names the
/// operation to a person after a restart — never the work itself, which the kernel journal already
/// holds. Present after a restart means the operation was interrupted; a clean end deletes it.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record DaemonOperationRecord
{
    public const string ComponentId = "re.daemon/operation";
    public const int SchemaVersion = 1;

    public string OperationId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public DateTimeOffset StartedAt { get; init; }
}

/// <summary>An <see cref="IOperationLedger"/> over the component store, so the in-flight set survives
/// a daemon crash. It reads and writes through <see cref="IStore"/> — the version-checking
/// ComponentStore, never the raw app store — under the daemon's own component, which
/// <see cref="DaemonProductPlugin"/> registers so the store will load it back.</summary>
internal sealed class StoreOperationLedger(IStore store) : IOperationLedger
{
    private static EntityRef Ref(string operationId) => new(DaemonOperationRecord.ComponentId, operationId);

    public Task RecordStartedAsync(
        string operationId, string title, DateTimeOffset startedAt, CancellationToken ct) =>
        store.SetAsync(
            Ref(operationId),
            new DaemonOperationRecord
            {
                OperationId = operationId,
                Title = title,
                StartedAt = startedAt,
            },
            ct);

    public Task RecordEndedAsync(string operationId, CancellationToken ct) =>
        store.DeleteAsync<DaemonOperationRecord>(Ref(operationId), ct);

    public async Task<IReadOnlyList<OperationLedgerEntry>> LoadInflightAsync(CancellationToken ct)
    {
        var entries = new List<OperationLedgerEntry>();
        await foreach (var (_, record) in store.QueryAsync<DaemonOperationRecord>(ct)
            .ConfigureAwait(false))
            entries.Add(new OperationLedgerEntry(record.OperationId, record.Title, record.StartedAt));
        return entries;
    }
}
