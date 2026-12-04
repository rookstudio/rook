namespace Re.Accounts;

/// <summary>The provider-neutral write side of the account store. A game or provider adapter uses
/// this instead of casting the account module's concrete repository or service.</summary>
public interface IAccountRegistrar
{
    /// <summary>Stores one provider login result and publishes its non-secret account metadata.
    /// Repeating a login for the same provider/display name updates that account in place.</summary>
    Task<Account> AddAsync(
        string providerId,
        AccountLoginResult result,
        CancellationToken ct = default);

    /// <summary>Refreshes one account's credential and metadata through its installed provider.</summary>
    Task<AccountRefreshResult> RefreshAsync(
        string accountId,
        CancellationToken ct = default);

    /// <summary>Deletes the account metadata and its credential.</summary>
    Task LogoutAsync(string accountId, CancellationToken ct = default);
}
