using Re.Abi;

namespace Re.Accounts;

/// <summary>Persists non-secret account metadata and per-consumer selectors independently from
/// credential values.</summary>
public sealed class AccountRepository(IStore store) : IAccountDirectory
{
    private const string AccountKind = "account";
    private const string LegacyAccountKind = "account:minecraft";
    private static readonly EntityRef LegacySelection =
        new("account:minecraft-selection", "default");

    /// <summary>Reads one account by launcher identifier, including records written by the former
    /// Minecraft-only account surface.</summary>
    public async Task<Account?> GetAsync(string accountId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        if (await store.GetAsync<Account>(Entity(accountId), ct) is { } current)
            return current;
        return await store.GetAsync<Account>(LegacyEntity(accountId), ct);
    }

    /// <summary>Resolves an account by id, then by a unique case-insensitive display name.</summary>
    public async Task<Account?> ResolveAsync(string reference, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        if (await GetAsync(reference, ct) is { } byId)
            return byId;

        var matches = (await ListAsync(ct))
            .Where(account => string.Equals(
                account.Username, reference, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException(
                $"'{reference}' matches {matches.Length} accounts; use the account id instead: "
                + string.Join(", ", matches.Select(account => account.Id)) + ".");
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>Upserts validated non-secret account metadata.</summary>
    public Task SaveAsync(Account account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        Validate(account);
        return store.SetAsync(Entity(account.Id), account, ct);
    }

    /// <summary>Lists accounts in stable identifier order, migrating legacy reads in memory and
    /// de-duplicating an account present under both entity kinds.</summary>
    public async Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default)
    {
        var accounts = new Dictionary<string, Account>(StringComparer.Ordinal);
        await foreach (var (entity, account) in store.QueryAsync<Account>(ct))
        {
            if (entity.Kind is not (AccountKind or LegacyAccountKind))
                continue;
            if (entity.Kind == AccountKind || !accounts.ContainsKey(account.Id))
                accounts[account.Id] = account;
        }

        return [.. accounts.Values.OrderBy(account => account.Id, StringComparer.Ordinal)];
    }

    /// <summary>Selects an existing account for one consumer. The default consumer is the
    /// launcher-wide fallback; a game module uses its own id.</summary>
    public async Task SelectAsync(
        string accountId,
        string consumerId = "default",
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerId);
        if (await GetAsync(accountId, ct) is null)
            throw new InvalidOperationException($"Account '{accountId}' does not exist.");

        await store.SetAsync(
            BindingEntity(consumerId),
            new AccountBinding(consumerId, accountId),
            ct);
    }

    /// <summary>Resolves the selected account for a consumer, falling back to the default consumer
    /// and then the former Minecraft selection.</summary>
    public async Task<Account?> GetSelectedAsync(
        string consumerId = "default",
        CancellationToken ct = default)
    {
        var binding = await store.GetAsync<AccountBinding>(BindingEntity(consumerId), ct);
        if (binding?.AccountId is { } selected)
            return await GetAsync(selected, ct);

        if (!string.Equals(consumerId, "default", StringComparison.Ordinal))
        {
            binding = await store.GetAsync<AccountBinding>(BindingEntity("default"), ct);
            if (binding?.AccountId is { } fallback)
                return await GetAsync(fallback, ct);
        }

        var legacy = await store.GetAsync<LegacySelectedAccount>(LegacySelection, ct);
        return legacy?.AccountId is { } legacyId ? await GetAsync(legacyId, ct) : null;
    }

    /// <summary>Returns the explicit binding for a consumer, without falling back.</summary>
    public async Task<AccountBinding?> GetBindingAsync(
        string consumerId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerId);
        return await store.GetAsync<AccountBinding>(BindingEntity(consumerId), ct);
    }

    /// <summary>Lists explicit bindings in stable consumer order.</summary>
    public async Task<IReadOnlyList<AccountBinding>> ListBindingsAsync(
        CancellationToken ct = default)
    {
        var bindings = new List<AccountBinding>();
        await foreach (var (entity, binding) in store.QueryAsync<AccountBinding>(ct))
        {
            if (entity.Kind == "account:binding")
                bindings.Add(binding);
        }

        return [.. bindings.OrderBy(binding => binding.ConsumerId, StringComparer.Ordinal)];
    }

    /// <summary>Deletes account metadata and every selector that points at it.</summary>
    public async Task<bool> DeleteAsync(string accountId, CancellationToken ct = default)
    {
        var deleted = await store.DeleteAsync<Account>(Entity(accountId), ct);
        var legacyDeleted = await store.DeleteAsync<Account>(LegacyEntity(accountId), ct);
        foreach (var binding in await ListBindingsAsync(ct))
        {
            if (string.Equals(binding.AccountId, accountId, StringComparison.Ordinal))
                await store.DeleteAsync<AccountBinding>(BindingEntity(binding.ConsumerId), ct);
        }

        var legacy = await store.GetAsync<LegacySelectedAccount>(LegacySelection, ct);
        if (string.Equals(legacy?.AccountId, accountId, StringComparison.Ordinal))
            await store.SetAsync(LegacySelection, new LegacySelectedAccount(null), ct);
        return deleted || legacyDeleted;
    }

    private static EntityRef Entity(string id) => new(AccountKind, id);

    private static EntityRef LegacyEntity(string id) => new(LegacyAccountKind, id);

    private static EntityRef BindingEntity(string consumerId) =>
        new("account:binding", consumerId);

    private static void Validate(Account account)
    {
        if (account.SchemaVersion != Account.CurrentSchemaVersion)
            throw new ArgumentException("Unsupported account schema version.", nameof(account));
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Username);
        if (account.IsOffline && account.CredentialHandle is not null)
            throw new ArgumentException("Offline accounts cannot have credentials.", nameof(account));
    }
}
