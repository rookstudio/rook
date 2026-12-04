using System.Runtime.CompilerServices;
using Re.Abi;

namespace Re.Accounts;

/// <summary>Persists non-secret account metadata and per-consumer selectors independently from
/// credential values.</summary>
public sealed class AccountRepository(IStore store) : IAccountDirectory
{
    private const string AccountKind = "account";

    // One process-local gate per store instance, so every repository around the same store
    // serializes its read-modify-write fallback even when the store itself is not atomic.
    private static readonly ConditionalWeakTable<IStore, SemaphoreSlim> Gates = new();

    /// <summary>Reads one account by launcher identifier.</summary>
    public Task<Account?> GetAsync(string accountId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        return store.GetAsync<Account>(Entity(accountId), ct);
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

    /// <summary>Inserts a new account without replacing an existing record. Uses the store's
    /// transaction when available and a process-local gate otherwise.</summary>
    internal async Task<StoreWriteResult<Account>> TryAddAsync(
        Account account,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        Validate(account);
        var entity = Entity(account.Id);
        if (store is IStoreAtomic atomic)
            return await atomic.TryAddAsync(entity, account, ct);

        var gate = Gate;
        await gate.WaitAsync(ct);
        try
        {
            // A non-atomic store cannot distinguish an absent address from one holding another
            // type; the caller sees the same missing/occupied refusal either way.
            if (await store.GetAsync<Account>(entity, ct) is not null)
                return new StoreWriteResult<Account>(StoreWriteStatus.AlreadyExists, 0, null);
            await store.SetAsync(entity, account, ct);
            return new StoreWriteResult<Account>(StoreWriteStatus.Written, 0, account);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Applies <paramref name="update"/> to the current account as one atomic mutation,
    /// so a concurrent writer cannot be overwritten with a stale copy.</summary>
    internal async Task<Account> UpdateAsync(
        string accountId,
        Func<Account, Account> update,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(update);
        var entity = Entity(accountId);

        Account Apply(Account current) => Mutate(accountId, current, update);

        if (store is IStoreAtomic atomic)
            return Unwrap(accountId, await atomic.UpdateAsync<Account>(entity, Apply, ct));

        var gate = Gate;
        await gate.WaitAsync(ct);
        try
        {
            var current = await store.GetAsync<Account>(entity, ct)
                ?? throw Missing(accountId);
            var next = Apply(current);
            await store.SetAsync(entity, next, ct);
            return next;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Lists accounts in stable identifier order.</summary>
    public async Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default)
    {
        var accounts = new List<Account>();
        await foreach (var (_, account) in store.QueryAsync<Account>(ct))
            accounts.Add(account);
        return [.. accounts.OrderBy(account => account.Id, StringComparer.Ordinal)];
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

    /// <summary>Resolves the selected account for a consumer, falling back to the default binding.</summary>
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

        return null;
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
        foreach (var binding in await ListBindingsAsync(ct))
        {
            if (string.Equals(binding.AccountId, accountId, StringComparison.Ordinal))
                await store.DeleteAsync<AccountBinding>(BindingEntity(binding.ConsumerId), ct);
        }

        return deleted;
    }

    internal static EntityRef Entity(string id) => new(AccountKind, id);

    private SemaphoreSlim Gate => Gates.GetValue(store, _ => new SemaphoreSlim(1, 1));

    private static Account Mutate(
        string accountId,
        Account current,
        Func<Account, Account> update)
    {
        var next = update(current);
        ArgumentNullException.ThrowIfNull(next);
        if (!string.Equals(next.Id, accountId, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"An account update changed the identifier '{accountId}'.");
        Validate(next);
        return next;
    }

    private static Account Unwrap(string accountId, StoreWriteResult<Account> result) =>
        result.Status switch
        {
            StoreWriteStatus.Written when result.Value is not null => result.Value,
            StoreWriteStatus.TypeMismatch => throw Occupied(accountId),
            _ => throw Missing(accountId),
        };

    private static InvalidOperationException Missing(string accountId) =>
        new($"Account '{accountId}' does not exist.");

    private static InvalidOperationException Occupied(string accountId) =>
        new($"The stored entity for account '{accountId}' is not account metadata.");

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
