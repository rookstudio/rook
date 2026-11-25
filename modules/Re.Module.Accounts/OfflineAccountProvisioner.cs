using Re.Accounts;

namespace Re.Module.Accounts;

/// <summary>Implements the provider-neutral offline provisioner over the account module's own
/// provider and service. Games call the contract; only this module knows how a local identity is
/// validated, stored and selected.</summary>
internal sealed class OfflineAccountProvisioner(
    AccountRepository accounts,
    AccountService service,
    AccountProviderRegistry providers) : IOfflineAccounts
{
    /// <inheritdoc />
    public bool IsValidName(string name) => OfflineAccountProvider.IsValidName(name);

    /// <inheritdoc />
    public async Task<Account> EnsureAsync(
        string name,
        string consumerId = "default",
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerId);
        var provider = providers.Require(AccountProviders.Offline);
        var login = await provider.LoginAsync(
            new AccountLoginRequest(
                static (_, _, _) => Task.CompletedTask,
                name),
            ct).ConfigureAwait(false);
        var account = await service.AddAsync(provider.Id, login, ct).ConfigureAwait(false);

        await accounts.SelectAsync(account.Id, consumerId, ct).ConfigureAwait(false);
        // Keep the launcher-wide selection useful too: `account list` marks it and a game without
        // its own binding still resolves the account the player just created.
        if (!string.Equals(consumerId, "default", StringComparison.Ordinal)
            && await accounts.GetSelectedAsync("default", ct).ConfigureAwait(false) is null)
        {
            await accounts.SelectAsync(account.Id, "default", ct).ConfigureAwait(false);
        }

        return account;
    }
}
