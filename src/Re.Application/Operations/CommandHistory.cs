namespace Re.Application.Operations;

/// <summary>One terminal command session as a durable history record: the summary a list needs, the
/// terminal error and exit code, and the bounded event frames a later attach replays. A frame list
/// is bounded by the session that recorded it, so a chatty command cannot grow product state without
/// limit.</summary>
public sealed record CommandHistoryEntry(
    string OperationId,
    string Title,
    OperationStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string Error,
    int ExitCode,
    IReadOnlyList<DaemonFrame> Frames);

/// <summary>The durable side of the command ledger. The daemon writes one record when a session
/// reaches any terminal and reads the newest records on startup, so Activity survives a restart and
/// an old operation remains attachable. Implementations bound their own history; a failed write must
/// never fail the command it describes.</summary>
public interface ICommandHistoryStore
{
    /// <summary>Stores or replaces one terminal session.</summary>
    Task SaveAsync(CommandHistoryEntry entry, CancellationToken ct);

    /// <summary>The newest terminal sessions, newest first, capped by the implementation.</summary>
    Task<IReadOnlyList<CommandHistoryEntry>> LoadAsync(CancellationToken ct);
}
