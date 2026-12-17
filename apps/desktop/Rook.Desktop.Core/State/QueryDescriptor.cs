using Re.Product.Api;

namespace Rook.Desktop.Core.State;

/// <summary>Logical cache key: a query name plus a fingerprint of its inputs.</summary>
public readonly record struct QueryKey(string Name, string Fingerprint);

/// <summary>Describes which host domains and optional game/instance scope a cached query read so
/// domain events can invalidate precisely without comparing values.</summary>
public sealed record QueryDescriptor(
    QueryKey Key,
    IReadOnlyList<string> Domains,
    string? GameId = null,
    string? InstanceId = null,
    bool AllDomains = false)
{
    /// <summary>Whether a domain change event invalidates this query.</summary>
    public bool Matches(DomainChangedEvent change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!AllDomains && !Domains.Contains(change.Domain, StringComparer.Ordinal))
            return false;
        if (GameId is not null
            && change.GameId is not null
            && !string.Equals(GameId, change.GameId, StringComparison.Ordinal))
        {
            return false;
        }
        if (InstanceId is not null
            && change.InstanceId is not null
            && !string.Equals(InstanceId, change.InstanceId, StringComparison.Ordinal))
        {
            return false;
        }
        return true;
    }
}
