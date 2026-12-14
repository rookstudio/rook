using Re.Accounts;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Modules;

/// <summary>Applies the contribution lists a loader returns to the live registries one entry at a
/// time. A rejected duplicate or invalid entry must not hide every later module's contribution,
/// so the caller gets one diagnostic per refusal and keeps applying the rest.</summary>
public static class ModuleContributionApplication
{
    /// <summary>Registers every account provider, returning one message per refusal. Each accepted
    /// registration is handed to <paramref name="track"/>, so the caller can withdraw exactly the
    /// entries one module generation owns.</summary>
    public static IReadOnlyList<string> ApplyAccountProviders(
        AccountProviderRegistry registry,
        IEnumerable<IAccountProvider> providers,
        Action<IDisposable>? track = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(providers);
        var errors = new List<string>();
        foreach (var provider in providers)
        {
            ProviderRegistration<string, IAccountProvider> registration;
            try
            {
                registration = registry.RegisterWithOwner(provider);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                errors.Add($"account provider '{provider.Id}' rejected: {exception.Message}");
                continue;
            }
            track?.Invoke(registration);
        }
        return errors;
    }

    /// <summary>Registers every share adapter, returning one message per refusal. Each accepted
    /// registration is handed to <paramref name="track"/>, so the caller can withdraw exactly the
    /// entries one module generation owns.</summary>
    public static IReadOnlyList<string> ApplyShareGames(
        ShareGameRegistry registry,
        IEnumerable<IShareGame> games,
        Action<IDisposable>? track = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(games);
        var errors = new List<string>();
        foreach (var game in games)
        {
            ProviderRegistration<string, IShareGame> registration;
            try
            {
                registration = registry.AddWithOwner(game);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                errors.Add($"share adapter '{game.GameId}' rejected: {exception.Message}");
                continue;
            }
            track?.Invoke(registration);
        }
        return errors;
    }

    /// <summary>Registers every neutral content-sort provider, returning one message per refusal.
    /// Each accepted registration is handed to <paramref name="track"/>, so the caller can
    /// withdraw exactly the entries one module generation owns.</summary>
    public static IReadOnlyList<string> ApplyContentSortProviders(
        ContentSortProviderRegistry registry,
        IEnumerable<IContentSortProvider> providers,
        Action<IDisposable>? track = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(providers);
        var errors = new List<string>();
        foreach (var provider in providers)
        {
            ProviderRegistration<string, IContentSortProvider> registration;
            try
            {
                registration = registry.AddWithOwner(provider);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                errors.Add($"content sort provider '{provider.GameId}' rejected: {exception.Message}");
                continue;
            }
            track?.Invoke(registration);
        }
        return errors;
    }
}
