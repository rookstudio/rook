using Re.Abi;

namespace Re.Accounts.Minecraft;

/// <summary>Persists non-secret account metadata independently from credential values.</summary>
public sealed class MinecraftAccountRepository(IStore store)
{
    private const string AccountKind = "account:minecraft";
    private static readonly EntityRef Selection = new("account:minecraft-selection", "default");

    /// <summary>Reads one account by launcher identifier.</summary>
    public Task<MinecraftAccount?> GetAsync(string accountId, CancellationToken ct = default)
        => store.GetAsync<MinecraftAccount>(Entity(accountId), ct);

    /// <summary>Resolves an account by its launcher id, or failing that by a unique, case-insensitive
    /// username -- so a person can name an account the way <c>account list</c> shows it. Returns null
    /// when nothing matches; throws when a username is ambiguous across accounts.</summary>
    public async Task<MinecraftAccount?> ResolveAsync(string reference, CancellationToken ct = default)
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
    public Task SaveAsync(MinecraftAccount account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        Validate(account);
        return store.SetAsync(Entity(account.Id), account, ct);
    }

    /// <summary>Lists accounts in stable identifier order.</summary>
    public async Task<IReadOnlyList<MinecraftAccount>> ListAsync(
        CancellationToken ct = default)
    {
        var accounts = new List<MinecraftAccount>();
        await foreach (var (entity, account) in store.QueryAsync<MinecraftAccount>(ct))
        {
            if (entity.Kind == AccountKind)
                accounts.Add(account);
        }

        return accounts.OrderBy(account => account.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Selects an existing account as the product default.</summary>
    public async Task SelectAsync(string accountId, CancellationToken ct = default)
    {
        if (await GetAsync(accountId, ct) is null)
            throw new InvalidOperationException($"Minecraft account '{accountId}' does not exist.");

        await store.SetAsync(Selection, new SelectedMinecraftAccount(accountId), ct);
    }

    /// <summary>Resolves the selected account, or null when none is selected.</summary>
    public async Task<MinecraftAccount?> GetSelectedAsync(CancellationToken ct = default)
    {
        var selected = await store.GetAsync<SelectedMinecraftAccount>(Selection, ct);
        return selected?.AccountId is { } id ? await GetAsync(id, ct) : null;
    }

    /// <summary>Deletes account metadata and clears its selection.</summary>
    public async Task<bool> DeleteAsync(string accountId, CancellationToken ct = default)
    {
        var deleted = await store.DeleteAsync<MinecraftAccount>(Entity(accountId), ct);
        var selected = await store.GetAsync<SelectedMinecraftAccount>(Selection, ct);
        if (selected?.AccountId == accountId)
            await store.SetAsync(Selection, new SelectedMinecraftAccount(null), ct);
        return deleted;
    }

    private static EntityRef Entity(string id) => new(AccountKind, id);

    private static void Validate(MinecraftAccount account)
    {
        if (account.SchemaVersion != MinecraftAccount.CurrentSchemaVersion)
            throw new ArgumentException("Unsupported Minecraft account schema version.", nameof(account));
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.ProfileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Username);
        if (account.IsOffline && account.CredentialHandle is not null)
            throw new ArgumentException("Offline accounts cannot have credentials.", nameof(account));
    }
}
