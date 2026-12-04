using System.Runtime.CompilerServices;
using Re.Abi;

[assembly: InternalsVisibleTo("Re.Module.Accounts")]

namespace Re.Accounts;

/// <summary>The single offline-name rule, shared by the account module's provider and the
/// identity CRUD so validation cannot drift from what the provider accepts.</summary>
internal static class OfflineIdentityNames
{
    /// <summary>An offline display name is 3-16 ASCII letters, digits or underscores.</summary>
    internal static bool IsValid(string? name) =>
        name is { Length: >= 3 and <= 16 }
        && name.All(character => character is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '_');
}

/// <summary>Offline identity CRUD over provider-neutral account metadata. The per-consumer UUID
/// lives in <see cref="Account.Profiles"/> so it survives a display-name change and is never
/// re-derived from the name by a game.</summary>
public sealed class OfflineIdentities(AccountRepository accounts, IStore store) : IOfflineIdentities
{
    /// <summary>The consumer whose UUID and selection a consumer-less read uses.</summary>
    private const string DefaultConsumer = "default";

    /// <inheritdoc />
    public async Task<OfflineIdentity?> GetAsync(
        string accountId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        var account = await accounts.GetAsync(accountId, ct).ConfigureAwait(false);
        if (account is null || !account.IsOffline)
            return null;
        return await ProjectAsync(account, DefaultConsumer, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OfflineIdentity>> ListAsync(
        string? consumerId = null,
        CancellationToken ct = default)
    {
        var consumer = string.IsNullOrWhiteSpace(consumerId) ? DefaultConsumer : consumerId;
        var binding = await accounts.GetBindingAsync(consumer, ct).ConfigureAwait(false);
        var identities = new List<OfflineIdentity>();
        foreach (var account in await accounts.ListAsync(ct).ConfigureAwait(false))
        {
            if (!account.IsOffline)
                continue;
            // A consumer-scoped listing is that consumer's profile set: an identity without a
            // stored UUID for it has never been adopted by that game.
            if (!string.IsNullOrWhiteSpace(consumerId) && !HasUuid(account, consumer))
                continue;
            identities.Add(ToIdentity(account, consumer, binding?.AccountId));
        }

        return identities;
    }

    /// <inheritdoc />
    public async Task<OfflineIdentity> EnsureAsync(
        string name,
        string? uuid = null,
        string consumerId = "default",
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerId);
        if (!OfflineIdentityNames.IsValid(name))
        {
            throw new AccountProviderException(
                "invalid-name",
                "Offline name must contain 3-16 ASCII letters, digits, or underscores.");
        }

        var storedUuid = NormalizeUuid(uuid);
        var accountId = $"offline:{name.ToLowerInvariant()}";
        var initial = new Account
        {
            Id = accountId,
            Provider = AccountProviders.Offline,
            Username = name,
            Profiles = storedUuid is null
                ? null
                : new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [consumerId] = storedUuid,
                },
        };

        Account account;
        if (store is IStoreAtomic atomic)
        {
            account = await EnsureAtomicAsync(atomic, initial, consumerId, storedUuid, ct)
                .ConfigureAwait(false);
        }
        else
        {
            account = await EnsureGatedAsync(initial, consumerId, storedUuid, ct)
                .ConfigureAwait(false);
        }

        if (!account.IsOffline)
        {
            throw new InvalidOperationException(
                $"Account '{accountId}' is not an offline identity.");
        }

        await accounts.SelectAsync(account.Id, consumerId, ct).ConfigureAwait(false);
        if (!string.Equals(consumerId, DefaultConsumer, StringComparison.Ordinal)
            && await accounts.GetSelectedAsync(DefaultConsumer, ct).ConfigureAwait(false) is null)
        {
            await accounts.SelectAsync(account.Id, DefaultConsumer, ct).ConfigureAwait(false);
        }

        return ToIdentity(account, consumerId, account.Id);
    }

    /// <inheritdoc />
    public async Task<OfflineIdentity> SelectAsync(
        string accountIdOrName,
        string consumerId = "default",
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountIdOrName);
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerId);
        var account = await ResolveAsync(accountIdOrName, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Offline identity '{accountIdOrName}' does not exist.");
        if (!account.IsOffline)
        {
            throw new InvalidOperationException(
                $"Account '{account.Id}' is not an offline identity.");
        }

        await accounts.SelectAsync(account.Id, consumerId, ct).ConfigureAwait(false);
        return ToIdentity(account, consumerId, account.Id);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(
        string accountId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        var account = await accounts.GetAsync(accountId, ct).ConfigureAwait(false);
        if (account is null || !account.IsOffline)
            return false;
        return await accounts.DeleteAsync(account.Id, ct).ConfigureAwait(false);
    }

    private static async Task<Account> EnsureAtomicAsync(
        IStoreAtomic atomic,
        Account initial,
        string consumerId,
        string? uuid,
        CancellationToken ct)
    {
        var entity = AccountRepository.Entity(initial.Id);
        var added = await atomic.TryAddAsync(entity, initial, ct).ConfigureAwait(false);
        if (added.Status == StoreWriteStatus.TypeMismatch)
            throw Occupied(initial.Id);
        if (added.Written)
            return added.Value ?? initial;

        var updated = await atomic.UpdateAsync<Account>(
            entity,
            existing => Merge(existing, consumerId, uuid),
            ct).ConfigureAwait(false);
        if (updated.Status == StoreWriteStatus.TypeMismatch)
            throw Occupied(initial.Id);
        if (updated.Status == StoreWriteStatus.Missing || updated.Value is null)
            throw new InvalidOperationException(
                $"Offline identity '{initial.Id}' disappeared while it was being stored.");
        return updated.Value;
    }

    /// <summary>Fallback for a store without atomic RMW. The repository gate only serializes
    /// writers in this process; a host with several CLI processes must expose
    /// <see cref="IStoreAtomic"/>.</summary>
    private async Task<Account> EnsureGatedAsync(
        Account initial,
        string consumerId,
        string? uuid,
        CancellationToken ct)
    {
        var added = await accounts.TryAddAsync(initial, ct).ConfigureAwait(false);
        if (added.Status == StoreWriteStatus.TypeMismatch)
            throw Occupied(initial.Id);
        if (added.Written)
            return added.Value ?? initial;

        return await accounts.UpdateAsync(
            initial.Id,
            existing => Merge(existing, consumerId, uuid),
            ct).ConfigureAwait(false);
    }

    private static Account Merge(Account account, string consumerId, string? uuid)
    {
        if (uuid is null || HasUuid(account, consumerId))
            return account;

        var profiles = account.Profiles is { Count: > 0 } current
            ? new Dictionary<string, string>(current, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        profiles[consumerId] = uuid;
        return account with { Profiles = profiles };
    }

    private static bool HasUuid(Account account, string consumerId) =>
        account.Profiles is { } profiles
        && profiles.TryGetValue(consumerId, out var value)
        && !string.IsNullOrWhiteSpace(value);

    private async Task<Account?> ResolveAsync(string reference, CancellationToken ct)
    {
        if (await accounts.GetAsync(reference, ct).ConfigureAwait(false) is { } byId)
            return byId;

        var matches = (await accounts.ListAsync(ct).ConfigureAwait(false))
            .Where(account => account.IsOffline
                && string.Equals(account.Username, reference, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidOperationException(
                $"'{reference}' matches {matches.Length} offline identities; use the account id: "
                + string.Join(", ", matches.Select(account => account.Id)) + "."),
        };
    }

    private async Task<OfflineIdentity> ProjectAsync(
        Account account,
        string consumerId,
        CancellationToken ct)
    {
        var binding = await accounts.GetBindingAsync(consumerId, ct).ConfigureAwait(false);
        return ToIdentity(account, consumerId, binding?.AccountId);
    }

    private static OfflineIdentity ToIdentity(
        Account account,
        string consumerId,
        string? selectedAccountId) =>
        new(
            account.Id,
            account.Username,
            account.Profiles is { } profiles
                && profiles.TryGetValue(consumerId, out var uuid)
                && !string.IsNullOrWhiteSpace(uuid)
                ? uuid
                : string.Empty,
            consumerId,
            string.Equals(selectedAccountId, account.Id, StringComparison.Ordinal));

    private static string? NormalizeUuid(string? uuid)
    {
        if (uuid is null)
            return null;
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);
        return uuid.Trim();
    }

    private static InvalidOperationException Occupied(string accountId) =>
        new($"The stored entity for account '{accountId}' is not account metadata.");
}
