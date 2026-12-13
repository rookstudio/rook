using Re.Product;

namespace Re.Accounts;

/// <summary>The installed provider set. Providers are trusted startup modules; the registry is
/// mutable during module loading and read-only once commands execute.</summary>
public sealed class AccountProviderRegistry
{
    private readonly ProviderRegistry<string, IAccountProvider> _providers =
        new(StringComparer.Ordinal, ProviderConflictPolicy.Reject);

    /// <summary>Adds one provider; a duplicate id is a module composition error. The handle
    /// removes exactly this registration and an owner lets a module generation withdraw its set.</summary>
    public void Register(IAccountProvider provider) => RegisterWithOwner(provider);

    /// <summary>Adds one provider and returns its lifecycle handle. The owner is host-assigned;
    /// a caller that only needs the legacy registration uses <see cref="Register"/>.</summary>
    public ProviderRegistration<string, IAccountProvider> RegisterWithOwner(
        IAccountProvider provider, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.Id);
        return _providers.Register(provider.Id, provider, owner: owner);
    }

    /// <summary>Finds a provider by its persisted id.</summary>
    public IAccountProvider? Find(string providerId) => _providers.Find(providerId);

    /// <summary>Finds a provider or names the missing module in the refusal.</summary>
    public IAccountProvider Require(string providerId) =>
        Find(providerId)
        ?? throw new AccountProviderException(
            "provider-unavailable",
            $"Account provider '{providerId}' is not installed.");

    /// <summary>Lists providers in stable id order.</summary>
    public IReadOnlyList<IAccountProvider> List() =>
        [.. _providers.Entries()
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Provider)];

    /// <summary>Removes one provider by id. False when no provider owns it.</summary>
    public bool Remove(string providerId) => _providers.Remove(providerId);

    /// <summary>Removes every provider registered under one owner.</summary>
    public int RemoveOwner(string owner) => _providers.RemoveOwner(owner);

    /// <summary>Duplicate decisions recorded by the underlying registry.</summary>
    public IReadOnlyList<ProviderConflict<string>> Conflicts => _providers.Conflicts;
}
