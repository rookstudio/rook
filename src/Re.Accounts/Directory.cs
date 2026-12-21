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

/// <summary>Receives credentials for one account using a capability the provider advertised.
/// Instances are broker-issued: the credential reference and source vault stay private so a
/// consumer can only read a projection of its own session.</summary>
public sealed class AccountSession
{
    private readonly ISecretVault _source;
    private readonly SecretRef _credential;

    internal AccountSession(
        Account account,
        string capability,
        string provider,
        SecretRef credential,
        DateTimeOffset? expiryUtc,
        ISecretVault source)
    {
        Account = account;
        Capability = capability;
        Provider = provider;
        _credential = credential;
        ExpiryUtc = expiryUtc;
        _source = source;
    }

    /// <summary>The account this session belongs to.</summary>
    public Account Account { get; }

    /// <summary>The capability the provider admitted.</summary>
    public string Capability { get; }

    /// <summary>The account provider id.</summary>
    public string Provider { get; }

    /// <summary>Access credential expiry, when known.</summary>
    public DateTimeOffset? ExpiryUtc { get; }

    /// <summary>Whether this session carries a stored credential.</summary>
    public bool HasCredential => !string.IsNullOrWhiteSpace(_credential.Value);

    /// <summary>Projects only this session's access token into a read-only, account-bound vault.
    /// The caller cannot use the projection to read another account's credential.</summary>
    public AccountCredentialProjection ProjectCredential() =>
        AccountCredentialCodec.ProjectAccessToken(_source, _credential);

    internal SecretRef Credential => _credential;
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

    /// <summary>Resolves the selected account for <paramref name="capability"/> without
    /// revealing credentials. A broker that owns selection checks the preferred consumer's
    /// explicit selection, then the launcher-wide default selection, then other consumer
    /// selections in deterministic order, skipping accounts whose provider does not advertise
    /// the capability or that are offline. The default returns no account.</summary>
    Task<Account?> GetSelectedForCapabilityAsync(
        string capability,
        string? preferredConsumerId = null,
        CancellationToken ct = default) =>
        Task.FromResult<Account?>(null);

    /// <summary>Reads the access token through the account's vault reference.</summary>
    Task<string> ReadAccessTokenAsync(AccountSession session, CancellationToken ct = default);

    /// <summary>Derives operation-scoped material from the account session. The returned lease
    /// owns the values and removes them when disposed; the caller maps the material names to its
    /// own process-boundary placeholders.</summary>
    Task<AccountSessionLease> AcquireMaterialAsync(
        Account account,
        string capability,
        IReadOnlyDictionary<string, string>? parameters = null,
        CancellationToken ct = default);

    /// <summary>Reports conservative account health without refreshing or revealing a credential.
    /// The default treats offline accounts as offline, accounts without a credential handle as
    /// needing sign-in, and every other account as fresh and refreshable; a provider-aware broker
    /// overrides it with expiry and capability checks.</summary>
    AccountHealth GetHealth(Account account, string? capability = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.IsOffline)
            return new AccountHealth(AccountHealthStates.Offline, account.ExpiryUtc, CanRefresh: false);
        if (string.IsNullOrWhiteSpace(account.CredentialHandle))
        {
            return new AccountHealth(
                AccountHealthStates.NeedsSignIn,
                account.ExpiryUtc,
                CanRefresh: false,
                Next: $"rl account login {account.Provider}");
        }

        return new AccountHealth(AccountHealthStates.Fresh, account.ExpiryUtc, CanRefresh: true);
    }
}
