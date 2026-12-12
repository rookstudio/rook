using Re.Accounts;
using Re.Product.Sharing;

namespace Re.Modules;

/// <summary>Applies the contribution lists a loader returns to the live registries one entry at a
/// time. A rejected duplicate or invalid entry must not hide every later module's contribution,
/// so the caller gets one diagnostic per refusal and keeps applying the rest.</summary>
public static class ModuleContributionApplication
{
    /// <summary>Registers every account provider, returning one message per refusal.</summary>
    public static IReadOnlyList<string> ApplyAccountProviders(
        AccountProviderRegistry registry,
        IEnumerable<IAccountProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(providers);
        var errors = new List<string>();
        foreach (var provider in providers)
        {
            try
            {
                registry.Register(provider);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                errors.Add($"account provider '{provider.Id}' rejected: {exception.Message}");
            }
        }
        return errors;
    }

    /// <summary>Registers every share adapter, returning one message per refusal.</summary>
    public static IReadOnlyList<string> ApplyShareGames(
        ShareGameRegistry registry,
        IEnumerable<IShareGame> games)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(games);
        var errors = new List<string>();
        foreach (var game in games)
        {
            try
            {
                registry.Add(game);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                errors.Add($"share adapter '{game.GameId}' rejected: {exception.Message}");
            }
        }
        return errors;
    }
}
