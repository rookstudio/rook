using Re.Abi;

namespace Re.Application.Operations;

/// <summary>Who owns the work behind a ledger row. Recovery routes the row back to the host that
/// can list and attach it: the kernel operation host or the command session host. Internal because
/// only recovery and the store-backed implementation interpret it.</summary>
internal enum OperationKind
{
    /// <summary>The row belongs to a kernel operation hosted by <see cref="OperationSessionHost"/>.</summary>
    Kernel,

    /// <summary>The row belongs to a command session hosted by <see cref="CommandSessionHost"/>.</summary>
    Command,
}

/// <summary>One operation the ledger still holds in flight: enough to name it to a person after a
/// restart, never the work itself.</summary>
public sealed record OperationLedgerEntry(
    string OperationId,
    string Title,
    DateTimeOffset StartedAt)
{
    /// <summary>Which host owns the row. Internal so the public in-flight entry shape stays the
    /// three fields external callers already construct.</summary>
    internal OperationKind Kind { get; init; } = OperationKind.Kernel;
}

/// <summary>A durable set of the operations a daemon is currently running. The session host is
/// otherwise purely in-memory, so a crash erases every live operation object; this ledger is the
/// one thing that survives, and its whole contract is a set difference: an id recorded on start and
/// removed on end, so whatever remains after a restart is exactly what the previous daemon never
/// finished. It never records terminal outcomes — a clean end deletes the row — so it cannot grow
/// without bound and "present" always means "interrupted". Rows carry a kind marker for their owner
/// so recovery can seed command sessions back into their own host rather than the kernel's.</summary>
public interface IOperationLedger
{
    /// <summary>Records that an operation is now in flight, before its work touches the world.</summary>
    Task RecordStartedAsync(
        string operationId, string title, DateTimeOffset startedAt, CancellationToken ct);

    /// <summary>Removes an operation from the in-flight set when it reaches any terminal.</summary>
    Task RecordEndedAsync(string operationId, CancellationToken ct);

    /// <summary>Every operation still recorded in flight — after a restart, exactly those a crash
    /// interrupted.</summary>
    Task<IReadOnlyList<OperationLedgerEntry>> LoadInflightAsync(CancellationToken ct);
}

/// <summary>A ledger that distinguishes a command session's row from the kernel's. The command host
/// records through <see cref="RecordCommandStartedAsync"/> and removes through the inherited
/// <see cref="IOperationLedger.RecordEndedAsync"/>, sharing one durable set with kernel
/// operations. Internal: the daemon composition root is already a friend of this assembly.</summary>
internal interface ICommandOperationLedger : IOperationLedger
{
    /// <summary>Records that a command session is now in flight.</summary>
    Task RecordCommandStartedAsync(
        string operationId, string title, DateTimeOffset startedAt, CancellationToken ct);
}

/// <summary>The durable row backing one in-flight operation. It carries only what names the
/// operation to a person after a restart — never the work itself, which the kernel journal already
/// holds. Present after a restart means the operation was interrupted; a clean end deletes it.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record DaemonOperationRecord
{
    /// <summary>The stable component id the daemon registers and reads this row under.</summary>
    public const string ComponentId = "re.daemon/operation";

    /// <summary>The row shape this host writes and loads.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The operation id the session host uses to list and attach.</summary>
    public string OperationId { get; init; } = string.Empty;

    /// <summary>The human-facing title of the interrupted operation.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>When the operation started, so a recovered row sorts naturally.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Which host owns the row, so recovery seeds the right one.</summary>
    public OperationKind Kind { get; init; } = OperationKind.Kernel;
}

/// <summary>An <see cref="IOperationLedger"/> over the component store, so the in-flight set survives
/// a daemon crash. It reads and writes through <see cref="IStore"/> — the version-checking
/// ComponentStore, never the raw app store — under the daemon's own component, which the daemon
/// product plugin registers so the store will load it back.</summary>
internal sealed class StoreOperationLedger(IStore store) : ICommandOperationLedger
{
    private static EntityRef Ref(string operationId) =>
        new(DaemonOperationRecord.ComponentId, operationId);

    /// <summary>Records a kernel operation in flight.</summary>
    public Task RecordStartedAsync(
        string operationId, string title, DateTimeOffset startedAt, CancellationToken ct) =>
        RecordAsync(operationId, title, startedAt, OperationKind.Kernel, ct);

    /// <summary>Records a command session in flight under the same durable set.</summary>
    public Task RecordCommandStartedAsync(
        string operationId, string title, DateTimeOffset startedAt, CancellationToken ct) =>
        RecordAsync(operationId, title, startedAt, OperationKind.Command, ct);

    /// <summary>Drops the in-flight row when the operation reaches any terminal.</summary>
    public Task RecordEndedAsync(string operationId, CancellationToken ct) =>
        store.DeleteAsync<DaemonOperationRecord>(Ref(operationId), ct);

    /// <summary>Loads every still-in-flight row, with the host that owns it.</summary>
    public async Task<IReadOnlyList<OperationLedgerEntry>> LoadInflightAsync(CancellationToken ct)
    {
        var entries = new List<OperationLedgerEntry>();
        await foreach (var (_, record) in store.QueryAsync<DaemonOperationRecord>(ct)
            .ConfigureAwait(false))
            entries.Add(new OperationLedgerEntry(
                record.OperationId, record.Title, record.StartedAt)
            {
                Kind = record.Kind,
            });
        return entries;
    }

    private Task RecordAsync(
        string operationId,
        string title,
        DateTimeOffset startedAt,
        OperationKind kind,
        CancellationToken ct) =>
        store.SetAsync(
            Ref(operationId),
            new DaemonOperationRecord
            {
                OperationId = operationId,
                Title = title,
                StartedAt = startedAt,
                Kind = kind,
            },
            ct);
}
