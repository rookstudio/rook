using Re.Abi;
using System.Collections.Concurrent;

namespace Re.Accounts;

/// <summary>Owns account metadata, credential rotation and capability sessions. Provider modules
/// supply authentication; this service never depends on a provider implementation.</summary>
public sealed class AccountService(
    AccountRepository accounts,
    AccountProviderRegistry providers,
    Func<ISecretVault> vault)
    : IAccountSessionBroker, IAccountRegistrar
{
    private static readonly TimeSpan ExpirySkew = TimeSpan.FromMinutes(2);

    // A vault delete can fail after the new credential is already active. The old handle is opaque
    // and safe to retain; the next account operation retries it instead of leaking the secret.
    private readonly ConcurrentQueue<SecretRef> _pendingCleanup = new();

    /// <summary>Stores a provider login result and publishes its non-secret account metadata.</summary>
    public async Task<Account> AddAsync(
        string providerId,
        AccountLoginResult result,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (result?.Draft is null)
        {
            throw new AccountProviderException(
                "login-incomplete",
                $"Account provider '{providerId}' returned no account profile.");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(result.Draft.DisplayName);
        await DrainPendingCleanupAsync(ct).ConfigureAwait(false);

        var existing = await FindByNameAsync(providerId, result.Draft.DisplayName, ct);
        var providerAccountId = string.IsNullOrWhiteSpace(result.Draft.ProviderAccountId)
            ? result.Draft.DisplayName
            : result.Draft.ProviderAccountId;
        var accountId = existing?.Id ?? $"{providerId}:{providerAccountId.ToLowerInvariant()}";

        SecretRef? freshCredential = null;
        if (result.Credential is { } credential)
        {
            freshCredential = await vault().StoreAsync(
                AccountCredentialCodec.Serialize(credential),
                ct);
        }

        var initial = new Account
        {
            Id = accountId,
            Provider = providerId,
            Username = result.Draft.DisplayName,
            ProfileId = result.Draft.ProfileId,
            Profiles = result.Draft.Profiles,
            ExpiryUtc = result.Draft.ExpiryUtc,
            CredentialHandle = freshCredential?.Value,
        };

        Account account;
        string? replacedHandle = null;
        try
        {
            var added = await accounts.TryAddAsync(initial, ct);
            if (added.Status == StoreWriteStatus.TypeMismatch)
                throw Occupied(accountId);
            account = added.Written
                ? added.Value ?? initial
                : await accounts.UpdateAsync(
                    accountId,
                    current =>
                    {
                        replacedHandle = current.CredentialHandle;
                        return current with
                        {
                            Username = result.Draft.DisplayName,
                            ProfileId = result.Draft.ProfileId,
                            // The login owns only the profile keys it publishes; consumer-only
                            // UUIDs stored through OfflineIdentities must survive the merge.
                            Profiles = MergeProfiles(current.Profiles, result.Draft.Profiles),
                            ExpiryUtc = result.Draft.ExpiryUtc,
                            CredentialHandle = freshCredential?.Value,
                        };
                    },
                    ct);
        }
        catch
        {
            if (freshCredential is { } fresh)
                await TryDeleteAsync(fresh);
            throw;
        }

        if (replacedHandle is { } oldHandle
            && !await TryDeleteAsync(new SecretRef(oldHandle), ct).ConfigureAwait(false))
        {
            // The published credential is already active; retry the orphaned secret on the next
            // login or refresh instead of losing its only reference.
            _pendingCleanup.Enqueue(new SecretRef(oldHandle));
        }

        return account;
    }

    /// <summary>Refreshes and safely rotates one account credential.</summary>
    public async Task<AccountRefreshResult> RefreshAsync(
        string accountId,
        CancellationToken ct = default)
    {
        var account = await accounts.GetAsync(accountId, ct)
            ?? throw new AccountProviderException(
                "not-found", $"Account '{accountId}' does not exist.");
        return await RefreshAsync(account, ct);
    }

    /// <summary>Refreshes and safely rotates one account credential.</summary>
    public async Task<AccountRefreshResult> RefreshAsync(
        Account account,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        await DrainPendingCleanupAsync(ct).ConfigureAwait(false);
        var provider = providers.Require(account.Provider);
        if (account.CredentialHandle is not { } handle)
            throw new AccountProviderException(
                "refresh-unavailable", "The account has no refreshable credentials.");

        var oldReference = new SecretRef(handle);
        return await vault().UseAsync(oldReference, async serialized =>
        {
            var current = AccountCredentialCodec.Deserialize(serialized);
            var refreshed = await provider.RefreshAsync(account, current, ct);
            if (refreshed?.Draft is null)
            {
                throw new AccountProviderException(
                    "refresh-incomplete",
                    $"{provider.DisplayName} returned no refreshed profile.");
            }
            if (refreshed.Credential is not { } credential)
                throw new AccountProviderException(
                    "refresh-unavailable",
                    $"{provider.DisplayName} did not return a refreshed credential.");
            if (string.IsNullOrWhiteSpace(refreshed.Draft.ProviderAccountId)
                || string.IsNullOrWhiteSpace(refreshed.Draft.DisplayName))
            {
                throw new AccountProviderException(
                    "refresh-incomplete",
                    $"{provider.DisplayName} returned an incomplete profile. Sign in again.");
            }

            // A refresh may update a username, but it must not silently rotate the account onto a
            // different provider profile. Consumers bind saves and sessions to this identity.
            var incomingProfile = string.IsNullOrWhiteSpace(refreshed.Draft.ProfileId)
                ? refreshed.Draft.ProviderAccountId
                : refreshed.Draft.ProfileId;
            if (account.ProfileId is { Length: > 0 } storedProfile
                && !SameProfile(storedProfile, incomingProfile))
            {
                throw new AccountProviderException(
                    "identity-mismatch",
                    $"{provider.DisplayName} returned profile '{incomingProfile}', but account "
                    + $"'{account.Id}' is bound to '{storedProfile}'. Sign in again.");
            }

            var newReference = await vault().StoreAsync(
                AccountCredentialCodec.Serialize(credential), ct);
            Account updated;
            try
            {
                updated = await accounts.UpdateAsync(
                    account.Id,
                    stored => stored with
                    {
                        Username = refreshed.Draft.DisplayName,
                        ProfileId = refreshed.Draft.ProfileId,
                        // A refresh knows only the provider profiles it returns; consumer UUIDs
                        // stored for other capabilities must not be dropped.
                        Profiles = MergeProfiles(stored.Profiles, refreshed.Draft.Profiles),
                        ExpiryUtc = refreshed.Draft.ExpiryUtc,
                        CredentialHandle = newReference.Value,
                    },
                    ct);
            }
            catch
            {
                await TryDeleteAsync(newReference);
                throw;
            }

            var cleanupPending = false;
            if (!await TryDeleteAsync(oldReference, ct).ConfigureAwait(false))
            {
                _pendingCleanup.Enqueue(oldReference);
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
        {
            var reference = new SecretRef(handle);
            try
            {
                await vault().DeleteAsync(reference, ct).ConfigureAwait(false);
            }
            catch (KeyNotFoundException)
            {
                // A keyring reset or a previous partial logout already removed it.
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Metadata removal must not depend on credential cleanup: keep the reference for
                // a later retry instead of making the account permanently undeletable.
                _pendingCleanup.Enqueue(reference);
            }
        }
        await accounts.DeleteAsync(accountId, ct);
    }

    /// <inheritdoc />
    public async Task<AccountSession> AcquireAsync(
        Account account,
        IReadOnlyCollection<string> capabilities,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(capabilities);
        var provider = providers.Require(account.Provider);
        var advertised = provider.Capabilities ?? [];
        var capability = capabilities.FirstOrDefault(requested =>
            advertised.Contains(requested, StringComparer.Ordinal));
        if (capability is null)
        {
            throw new AccountProviderException(
                "capability-unavailable",
                $"Account '{account.Username}' ({provider.DisplayName}) cannot provide any of: "
                + string.Join(", ", capabilities) + ".");
        }

        if (account.ExpiryUtc is { } expiry
            && expiry <= DateTimeOffset.UtcNow.Add(ExpirySkew)
            && account.CredentialHandle is not null)
        {
            account = (await RefreshAsync(account, ct)).Account;
        }

        if (account.CredentialHandle is not { } handle)
        {
            throw new AccountProviderException(
                "credential-missing",
                $"Account '{account.Username}' has no credential. Sign in again.");
        }

        return new AccountSession(
            account,
            capability,
            account.Provider,
            new SecretRef(handle),
            account.ExpiryUtc,
            vault());
    }

    /// <summary>Convenience overload for a single capability.</summary>
    public Task<AccountSession> AcquireAsync(
        Account account,
        string capability,
        CancellationToken ct = default) =>
        AcquireAsync(account, [capability], ct);

    /// <inheritdoc />
    public bool Supports(Account account, string capability)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        return providers.Find(account.Provider)?.Capabilities?.Contains(
            capability,
            StringComparer.Ordinal) == true;
    }

    /// <inheritdoc />
    public async Task<Account?> GetSelectedForCapabilityAsync(
        string capability,
        string? preferredConsumerId = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        ct.ThrowIfCancellationRequested();
        var checkedAccountIds = new HashSet<string>(StringComparer.Ordinal);

        // 1. The caller's own explicit selection, when it names a different consumer.
        if (!string.IsNullOrWhiteSpace(preferredConsumerId)
            && !string.Equals(preferredConsumerId, "default", StringComparison.Ordinal))
        {
            var preferred = await accounts.GetBindingAsync(preferredConsumerId, ct)
                .ConfigureAwait(false);
            if (preferred?.AccountId is { Length: > 0 } preferredAccountId)
            {
                var account = await accounts.GetAsync(preferredAccountId, ct).ConfigureAwait(false);
                if (IsCapable(account, capability))
                    return account;
                checkedAccountIds.Add(preferredAccountId);
            }
        }

        // 2. The launcher-wide default selection.
        var defaultBinding = await accounts.GetBindingAsync("default", ct).ConfigureAwait(false);
        if (defaultBinding?.AccountId is { Length: > 0 } defaultAccountId
            && checkedAccountIds.Add(defaultAccountId))
        {
            var account = await accounts.GetAsync(defaultAccountId, ct).ConfigureAwait(false);
            if (IsCapable(account, capability))
                return account;
        }

        // 3. Any other consumer selection, in stable consumer order.
        foreach (var binding in await accounts.ListBindingsAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (binding.AccountId is not { Length: > 0 } accountId
                || !checkedAccountIds.Add(accountId))
            {
                continue;
            }
            var account = await accounts.GetAsync(accountId, ct).ConfigureAwait(false);
            if (IsCapable(account, capability))
                return account;
        }

        return null;
    }

    private bool IsCapable(Account? account, string capability) =>
        account is not null
        && !account.IsOffline
        && Supports(account, capability);

    /// <inheritdoc />
    public AccountHealth GetHealth(Account account, string? capability = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.IsOffline)
        {
            return new AccountHealth(
                AccountHealthStates.Offline, account.ExpiryUtc, CanRefresh: false);
        }

        var provider = providers.Find(account.Provider);
        if (provider is null)
        {
            return new AccountHealth(
                AccountHealthStates.ProviderUnavailable,
                account.ExpiryUtc,
                CanRefresh: false,
                Next: $"rl account login {account.Provider}");
        }

        if (!string.IsNullOrWhiteSpace(capability)
            && !(provider.Capabilities?.Contains(capability, StringComparer.Ordinal) == true))
        {
            return new AccountHealth(
                AccountHealthStates.CapabilityUnavailable,
                account.ExpiryUtc,
                CanRefresh: false);
        }

        if (string.IsNullOrWhiteSpace(account.CredentialHandle))
        {
            return new AccountHealth(
                AccountHealthStates.NeedsSignIn,
                account.ExpiryUtc,
                CanRefresh: false,
                Next: $"rl account login {account.Provider}");
        }

        if (account.ExpiryUtc is { } expiry)
        {
            var now = DateTimeOffset.UtcNow;
            if (expiry <= now)
            {
                return new AccountHealth(
                    AccountHealthStates.Expired,
                    account.ExpiryUtc,
                    CanRefresh: true,
                    Next: $"rl account refresh {account.Id}");
            }
            if (expiry <= now.Add(ExpirySkew))
            {
                return new AccountHealth(
                    AccountHealthStates.Expiring,
                    account.ExpiryUtc,
                    CanRefresh: true,
                    Next: $"rl account refresh {account.Id}");
            }
        }

        return new AccountHealth(
            AccountHealthStates.Fresh, account.ExpiryUtc, CanRefresh: true);
    }

    /// <inheritdoc />
    public Task<string> ReadAccessTokenAsync(
        AccountSession session,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.HasCredential)
            throw new AccountProviderException(
                "credential-missing", "This session has no stored credential.");
        return vault().UseAsync(
            session.Credential,
            serialized => Task.FromResult(AccountCredentialCodec.Deserialize(serialized).AccessToken),
            ct);
    }

    /// <inheritdoc />
    public async Task<AccountSessionLease> AcquireMaterialAsync(
        Account account,
        string capability,
        IReadOnlyDictionary<string, string>? parameters = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);

        var session = await AcquireAsync(account, capability, ct).ConfigureAwait(false);
        var current = session.Account;
        var provider = providers.Require(current.Provider);
        if (provider is not IAccountSessionProvider materialProvider)
        {
            throw new AccountProviderException(
                "capability-unavailable",
                $"{provider.DisplayName} does not derive '{capability}' material.");
        }

        var accessToken = await ReadAccessTokenAsync(session, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new AccountProviderException(
                "credential-missing", "The account has no access token. Sign in again.");
        }

        var result = await materialProvider
            .CreateSessionAsync(
                current,
                accessToken,
                new AccountSessionRequest(capability, parameters),
                ct)
            .ConfigureAwait(false);
        if (result is null || result.Values is not { Count: > 0 } values)
        {
            throw new AccountProviderException(
                "session-incomplete", "The provider returned no session material.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (value is null
                || string.IsNullOrWhiteSpace(value.Name)
                || string.IsNullOrWhiteSpace(value.Value)
                || !names.Add(value.Name))
            {
                throw new AccountProviderException(
                    "session-incomplete",
                    "The provider returned an invalid or duplicate session material name.");
            }
        }

        var source = new SessionSecretVault(vault());
        var materials = new List<AccountSecretMaterial>(values.Count);
        try
        {
            foreach (var value in values)
            {
                var reference = await source.StoreAsync(value.Value, ct).ConfigureAwait(false);
                materials.Add(new AccountSecretMaterial(
                    new PluginId(provider.Id),
                    source,
                    reference,
                    value.Name,
                    result.ExpiryUtc,
                    value.Secret));
            }
            return new AccountSessionLease(
                source,
                materials,
                Earliest(session.ExpiryUtc, result.ExpiryUtc));
        }
        catch
        {
            await source.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static DateTimeOffset? Earliest(DateTimeOffset? left, DateTimeOffset? right) =>
        left is null ? right : right is null ? left : left <= right ? left : right;

    private static IReadOnlyDictionary<string, string>? MergeProfiles(
        IReadOnlyDictionary<string, string>? current,
        IReadOnlyDictionary<string, string>? incoming)
    {
        if (incoming is not { Count: > 0 })
            return current;
        if (current is not { Count: > 0 })
            return new Dictionary<string, string>(incoming, StringComparer.Ordinal);

        var merged = new Dictionary<string, string>(current, StringComparer.Ordinal);
        foreach (var (key, value) in incoming)
            merged[key] = value;
        return merged;
    }

    private static bool SameProfile(string left, string right)
    {
        var a = left.Trim();
        var b = right.Trim();
        return Guid.TryParse(a, out var leftId) && Guid.TryParse(b, out var rightId)
            ? leftId == rightId
            : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static InvalidOperationException Occupied(string accountId) =>
        new($"The stored entity for account '{accountId}' is not account metadata.");

    private async Task<Account?> FindByNameAsync(
        string providerId,
        string displayName,
        CancellationToken ct)
    {
        var matches = (await accounts.ListAsync(ct))
            .Where(account => string.Equals(account.Provider, providerId, StringComparison.Ordinal)
                && string.Equals(
                    account.Username, displayName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length == 0 ? null : matches[0];
    }

    private async Task<bool> TryDeleteAsync(
        SecretRef reference,
        CancellationToken ct = default)
    {
        try
        {
            await vault().DeleteAsync(reference, ct);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task DrainPendingCleanupAsync(CancellationToken ct)
    {
        var attempts = _pendingCleanup.Count;
        for (var index = 0; index < attempts && _pendingCleanup.TryDequeue(out var reference); index++)
        {
            ct.ThrowIfCancellationRequested();
            if (!await TryDeleteAsync(reference).ConfigureAwait(false))
                _pendingCleanup.Enqueue(reference);
        }
    }
}
