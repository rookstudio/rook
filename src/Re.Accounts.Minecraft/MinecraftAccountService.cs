using Re.Abi;

namespace Re.Accounts.Minecraft;

/// <summary>Rotates provider credentials without returning plaintext from the vault callback.</summary>
public sealed class MinecraftAccountService(
    MinecraftAccountRepository accounts,
    ISecretVault vault)
{
    /// <summary>Stores Microsoft credentials before publishing their non-secret account metadata.</summary>
    public Task<MinecraftAccount> AddMicrosoftAsync(
        ProviderRefreshResult authentication,
        CancellationToken ct = default) =>
        AddAsync(MinecraftAccountProviders.Microsoft, authentication, ct);

    /// <summary>Stores one provider's credentials before publishing its non-secret account metadata.</summary>
    public async Task<MinecraftAccount> AddAsync(
        string provider,
        ProviderRefreshResult authentication,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentException.ThrowIfNullOrWhiteSpace(authentication.ProfileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(authentication.Username);

        var accountId = $"{provider}:{authentication.ProfileId.ToLowerInvariant()}";
        var existing = await accounts.GetAsync(accountId, ct);
        var credential = await vault.StoreAsync(
            MinecraftCredentialBundleCodec.Serialize(authentication.Credentials), ct);
        var account = new MinecraftAccount
        {
            Id = accountId,
            Provider = provider,
            ProfileId = authentication.ProfileId,
            Username = authentication.Username,
            ExpiryUtc = authentication.ExpiryUtc,
            CredentialHandle = credential.Value,
        };

        try
        {
            await accounts.SaveAsync(account, ct);
        }
        catch
        {
            await TryDeleteAsync(credential);
            throw;
        }

        if (existing?.CredentialHandle is { } oldHandle)
        {
            try
            {
                await vault.DeleteAsync(new SecretRef(oldHandle), ct);
            }
            catch
            {
                // Match refresh semantics: the published credential stays active and cleanup is recoverable.
            }
        }

        return account;
    }

    /// <summary>Refreshes and safely rotates one online account's credential bundle.</summary>
    public async Task<AccountRefreshResult> RefreshAsync(
        string accountId,
        IMinecraftAccountProviderAdapter provider,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var account = await accounts.GetAsync(accountId, ct)
            ?? throw new InvalidOperationException($"Minecraft account '{accountId}' does not exist.");
        if (!string.Equals(account.Provider, provider.Provider, StringComparison.Ordinal))
            throw new InvalidOperationException("The account provider does not match the refresh adapter.");
        if (account.CredentialHandle is not { } handle)
            throw new InvalidOperationException("The account has no refreshable credentials.");

        var oldReference = new SecretRef(handle);
        return await vault.UseAsync(oldReference, async serialized =>
        {
            var current = MinecraftCredentialBundleCodec.Deserialize(serialized);
            var refreshed = await provider.RefreshAsync(current, ct);
            var newReference = await vault.StoreAsync(
                MinecraftCredentialBundleCodec.Serialize(refreshed.Credentials), ct);
            var updated = account with
            {
                ProfileId = refreshed.ProfileId,
                Username = refreshed.Username,
                ExpiryUtc = refreshed.ExpiryUtc,
                CredentialHandle = newReference.Value,
            };

            try
            {
                await accounts.SaveAsync(updated, ct);
            }
            catch
            {
                await TryDeleteAsync(newReference);
                throw;
            }

            var cleanupPending = false;
            try
            {
                await vault.DeleteAsync(oldReference, ct);
            }
            catch
            {
                cleanupPending = true;
            }

            return new AccountRefreshResult(updated, CredentialsRotated: true)
            {
                OldCredentialCleanupPending = cleanupPending,
            };
        }, ct);
    }

    /// <summary>Deletes credentials before removing their account metadata.</summary>
    public async Task LogoutAsync(string accountId, CancellationToken ct = default)
    {
        var account = await accounts.GetAsync(accountId, ct);
        if (account is null)
            return;

        if (account.CredentialHandle is { } handle)
            await vault.DeleteAsync(new SecretRef(handle), ct);
        await accounts.DeleteAsync(accountId, ct);
    }

    private async Task TryDeleteAsync(SecretRef reference)
    {
        try
        {
            await vault.DeleteAsync(reference, CancellationToken.None);
        }
        catch
        {
            // The account still points to the old credential. Orphan cleanup is recoverable.
        }
    }
}
