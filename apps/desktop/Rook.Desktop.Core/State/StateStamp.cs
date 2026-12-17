using Re.Product.Api;

namespace Rook.Desktop.Core.State;

/// <summary>Identity of one host state snapshot: catalog generation, monotonic revision and daemon
/// boot epoch. A cached value belongs to exactly one stamp; an epoch change invalidates cursors
/// even when generation and revision happen to match.</summary>
public readonly record struct StateStamp(string CatalogGeneration, long Revision, string DaemonEpoch)
{
    /// <summary>Builds a stamp from the host-issued state cursor.</summary>
    public static StateStamp From(StateCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        return new StateStamp(cursor.CatalogGeneration, cursor.Revision, cursor.DaemonEpoch);
    }

    /// <summary>Builds a stamp from a host paged result envelope.</summary>
    public static StateStamp From<T>(Page<T> page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new StateStamp(page.Generation, page.StateRevision, page.DaemonEpoch);
    }

    /// <summary>Whether two stamps share the same catalog generation and daemon epoch. Revisions
    /// within one epoch are monotonic, so a lower revision is stale and a higher one invalidates
    /// cursors bound to the older revision.</summary>
    public bool SameEpoch(StateStamp other) =>
        string.Equals(CatalogGeneration, other.CatalogGeneration, StringComparison.Ordinal)
        && string.Equals(DaemonEpoch, other.DaemonEpoch, StringComparison.Ordinal);
}
