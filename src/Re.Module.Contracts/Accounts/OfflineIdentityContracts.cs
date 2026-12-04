namespace Re.Accounts;

/// <summary>A local identity projected from a provider-neutral account. The UUID is stored per
/// consumer in <see cref="Account.Profiles"/>; it survives account renames and never depends on a
/// game recomputing it from the display name.</summary>
public sealed record OfflineIdentity(
    string AccountId,
    string Name,
    string Uuid,
    string ConsumerId,
    bool Selected);

/// <summary>Crud over local offline identities. It replaces the create-only
/// <c>IOfflineAccounts</c> seam: a game can list, select and delete without owning a second profile
/// store, and can ask for a stable UUID instead of re-deriving one from a name.</summary>
public interface IOfflineIdentities
{
    /// <summary>Reads one offline identity by its launcher account id.</summary>
    Task<OfflineIdentity?> GetAsync(string accountId, CancellationToken ct = default);

    /// <summary>Lists offline identities, optionally filtered by the consumer selection.</summary>
    Task<IReadOnlyList<OfflineIdentity>> ListAsync(
        string? consumerId = null,
        CancellationToken ct = default);

    /// <summary>Creates or finds the named offline identity, stores <paramref name="uuid"/> for the
    /// consumer when supplied, and optionally selects it. An existing UUID is never regenerated.</summary>
    Task<OfflineIdentity> EnsureAsync(
        string name,
        string? uuid = null,
        string consumerId = "default",
        CancellationToken ct = default);

    /// <summary>Selects an existing offline identity for one consumer.</summary>
    Task<OfflineIdentity> SelectAsync(
        string accountIdOrName,
        string consumerId = "default",
        CancellationToken ct = default);

    /// <summary>Deletes an offline account and every consumer binding that points at it.</summary>
    Task<bool> DeleteAsync(string accountId, CancellationToken ct = default);
}
