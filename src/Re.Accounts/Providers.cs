namespace Re.Accounts;

/// <summary>The installed provider set. Providers are trusted startup modules; the registry is
/// mutable during module loading and read-only once commands execute.</summary>
public sealed class AccountProviderRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, IAccountProvider> _providers = new(StringComparer.Ordinal);

    /// <summary>Adds one provider; a duplicate id is a module composition error.</summary>
    public void Register(IAccountProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.Id);
        lock (_gate)
        {
            if (!_providers.TryAdd(provider.Id, provider))
                throw new InvalidOperationException(
                    $"Account provider '{provider.Id}' is registered twice.");
        }
    }

    /// <summary>Finds a provider by its persisted id.</summary>
    public IAccountProvider? Find(string providerId)
    {
        lock (_gate)
            return _providers.GetValueOrDefault(providerId);
    }

    /// <summary>Finds a provider or names the missing module in the refusal.</summary>
    public IAccountProvider Require(string providerId) =>
        Find(providerId)
        ?? throw new AccountProviderException(
            "provider-unavailable",
            $"Account provider '{providerId}' is not installed.");

    /// <summary>Lists providers in stable id order.</summary>
    public IReadOnlyList<IAccountProvider> List()
    {
        lock (_gate)
            return [.. _providers.Values.OrderBy(provider => provider.Id, StringComparer.Ordinal)];
    }
}
