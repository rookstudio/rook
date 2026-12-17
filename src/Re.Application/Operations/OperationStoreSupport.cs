using Re.Product.Api;

namespace Re.Application.Operations;

/// <summary>Shared ordering/filtering rules so the in-memory and component-store ledgers agree on
/// query order, retention eviction and terminal sealing.</summary>
internal static class OperationStoreSupport
{
    public static IReadOnlyList<OperationRecord> FilterAndSort(
        IEnumerable<OperationRecord> records, OperationsQuery query)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(query);
        var rows = new List<OperationRecord>();
        foreach (var record in records)
        {
            if (!query.IncludeFinished && record.IsTerminal)
                continue;
            if (query.Status is { } status && record.Status != status)
                continue;
            if (!string.IsNullOrWhiteSpace(query.GameId)
                && !string.Equals(record.GameId, query.GameId, StringComparison.Ordinal))
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(query.ModuleId)
                && !string.Equals(record.ModuleId, query.ModuleId, StringComparison.Ordinal))
            {
                continue;
            }
            rows.Add(record);
        }
        rows.Sort((left, right) =>
        {
            var time = right.StartedAt.CompareTo(left.StartedAt);
            return time != 0 ? time : StringComparer.Ordinal.Compare(left.OperationId, right.OperationId);
        });
        return rows;
    }

    /// <summary>Oldest finished operations first; ties break deterministically on id.</summary>
    public static IReadOnlyList<OperationRecord> EvictionOrder(IEnumerable<OperationRecord> records) =>
        records
            .Where(record => record.IsTerminal)
            .OrderBy(record => record.CompletedAt ?? DateTimeOffset.MinValue)
            .ThenBy(record => record.StartedAt)
            .ThenBy(record => record.OperationId, StringComparer.Ordinal)
            .ToArray();

    public static void ValidateStart(OperationRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.OperationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.RequestFingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Title);
        if (record.IsTerminal)
            throw new InvalidOperationException("A start record must not already be terminal.");
        if (record.LastSequence != 0)
            throw new InvalidOperationException("A start record starts at sequence zero.");
    }

    public static void ValidateEvent(OperationRecord record, OperationEvent evt, OperationRecord existing)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (existing.IsTerminal)
            throw new InvalidOperationException("A terminal operation cannot accept new events.");
        if (evt is OperationFinishedEvent)
            throw new InvalidOperationException("Terminal events must be committed through CompleteAsync.");
        if (!string.Equals(evt.OperationId, record.OperationId, StringComparison.Ordinal)
            || !string.Equals(evt.OperationId, existing.OperationId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The event belongs to another operation.");
        }
        if (evt.Sequence != record.LastSequence
            || evt.Sequence <= existing.LastSequence)
        {
            throw new InvalidOperationException(
                "Operation event sequences must increase monotonically and match the record.");
        }
        if (record.IsTerminal)
            throw new InvalidOperationException("Non-terminal events cannot update a terminal record.");
    }

    public static void ValidateComplete(
        OperationRecord record,
        IReadOnlyList<OperationEvent> history,
        OperationFinishedEvent terminal,
        OperationRecord existing)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(terminal);
        if (existing.IsTerminal)
            throw new InvalidOperationException("The operation already reached a terminal state.");
        if (!record.IsTerminal)
            throw new InvalidOperationException("A terminal commit requires a terminal record.");
        if (!string.Equals(record.OperationId, existing.OperationId, StringComparison.Ordinal))
            throw new InvalidOperationException("The terminal record names another operation.");
        if (terminal.Sequence != record.LastSequence
            || terminal.Sequence <= existing.LastSequence)
        {
            throw new InvalidOperationException(
                "The terminal event sequence must be the next monotonic sequence.");
        }
        if (!string.Equals(terminal.OperationId, record.OperationId, StringComparison.Ordinal))
            throw new InvalidOperationException("The terminal event belongs to another operation.");
        if (history.Count == 0
            || history[^1] is not OperationFinishedEvent last
            || last.Sequence != terminal.Sequence)
        {
            throw new InvalidOperationException(
                "The terminal commit history must end with the terminal event.");
        }
    }
}
