using Re.Abi;

namespace Re.Accounts;

/// <summary>Read/write access to provider-neutral account metadata and per-consumer selection,
/// without exposing credentials.</summary>
public interface IAccountDirectory
{
    /// <summary>Reads one account by its launcher id.</summary>
    Task<Account?> GetAsync(string accountId, CancellationToken ct = default);

    /// <summary>Resolves an account by id, then by a unique display name.</summary>
    Task<Account?> ResolveAsync(string reference, CancellationToken ct = default);

    /// <summary>Lists every stored account.</summary>
    Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default);

    /// <summary>Resolves the selected account for a consumer.</summary>
    Task<Account?> GetSelectedAsync(string consumerId = "default", CancellationToken ct = default);

    /// <summary>Selects an account for a consumer.</summary>
    Task SelectAsync(
        string accountId,
        string consumerId = "default",
        CancellationToken ct = default);

    /// <summary>Returns the explicit binding for a consumer.</summary>
    Task<AccountBinding?> GetBindingAsync(string consumerId, CancellationToken ct = default);

    /// <summary>Lists explicit consumer bindings.</summary>
    Task<IReadOnlyList<AccountBinding>> ListBindingsAsync(CancellationToken ct = default);
}

/// <summary>Optional bridge for rows written by the former Minecraft-owned account repository.
/// Its CLR type name is part of the SQLite key, so only that old assembly can read its own rows.</summary>
public interface IAccountLegacyReader
{
    /// <summary>Reads one legacy account by id.</summary>
    Task<Account?> GetAsync(string accountId, CancellationToken ct = default);

    /// <summary>Lists legacy accounts.</summary>
    Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default);

    /// <summary>Reads the former default selection.</summary>
    Task<Account?> GetSelectedAsync(CancellationToken ct = default);

    /// <summary>Deletes one legacy account and clears its former selection.</summary>
    Task<bool> DeleteAsync(string accountId, CancellationToken ct = default);
}

/// <summary>Receives credentials for one account using a capability the provider advertised.</summary>
public sealed record AccountSession(
    Account Account,
    string Capability,
    string Provider,
    SecretRef Credential,
    DateTimeOffset? ExpiryUtc,
    ISecretVault Vault)
{
    /// <summary>Whether this session carries a stored credential.</summary>
    public bool HasCredential => !string.IsNullOrWhiteSpace(Credential.Value);
}

/// <summary>Acquires and refreshes capability sessions without exposing provider types to a game.</summary>
public interface IAccountSessionBroker
{
    /// <summary>Returns a live session for <paramref name="account"/> and the first
    /// <paramref name="capabilities"/> its provider admits, refreshing an expiring credential
    /// first. A game that accepts several session formats asks once instead of inspecting a
    /// provider id.</summary>
    Task<AccountSession> AcquireAsync(
        Account account,
        IReadOnlyCollection<string> capabilities,
        CancellationToken ct = default);

    /// <summary>Convenience overload for a single capability.</summary>
    Task<AccountSession> AcquireAsync(
        Account account,
        string capability,
        CancellationToken ct = default) =>
        AcquireAsync(account, [capability], ct);

    /// <summary>Whether the account's installed provider advertises a capability, without
    /// refreshing or revealing a credential.</summary>
    bool Supports(Account account, string capability);

    /// <summary>Reads the access token through the account's vault reference.</summary>
    Task<string> ReadAccessTokenAsync(AccountSession session, CancellationToken ct = default);
}
