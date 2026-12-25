using Re.Product;
using Re.Product.Api;

namespace Rook.Desktop.Core.Modules;

/// <summary>Discovery over one verified catalog snapshot. Links are advisory: only the host
/// resolves version ranges, dependencies, permissions and activation at install time.</summary>
public sealed class ModuleCatalog
{
    private readonly Dictionary<string, ModuleOffer> _offers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ModuleOffer>> _tags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ModuleOffer>> _dependents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _owners = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _gameIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _installed = new(StringComparer.Ordinal);

    public ModuleCatalog(IEnumerable<ModuleOffer> offers, IEnumerable<ModuleInfo> inventory)
    {
        foreach (var module in inventory)
        {
            _installed.Add(module.Id);
            foreach (var game in module.Games)
                Add(_owners, GameIdAliases.Qualify(game.Id), module.Id);
        }
        foreach (var offer in offers)
        {
            if (!_offers.TryAdd(offer.Id, offer)) continue;
            if (offer.Installed) _installed.Add(offer.Id);
            if (offer.Kind == "game") _gameIds.TryAdd(offer.Id, offer.Id);
            if (offer.Kind == "assets") continue;
            foreach (var tag in offer.Tags) Add(_tags, tag, offer);
            foreach (var dependency in offer.Dependencies) Add(_dependents, dependency.Id, offer);
        }
    }

    private static void Add<T>(Dictionary<string, List<T>> index, string key, T value)
    {
        if (!index.TryGetValue(key, out var items)) index.Add(key, items = []);
        items.Add(value);
    }

    public ModuleOffer? Find(string id) => _offers.GetValueOrDefault(id);
    public string Name(string id) => Find(id)?.DisplayName is { Length: > 0 } name ? name : id;

    /// <summary>Direct requirements only. Missing offers may be bundled or unavailable.</summary>
    public IEnumerable<string> MissingRequirements(ModuleOffer offer) => offer.Dependencies
        .Where(d => !_installed.Contains(d.Id)).Select(d => Name(d.Id));

    public IReadOnlyList<ModuleOffer> Dependents(string id) => _dependents.GetValueOrDefault(id) ?? [];

    /// <summary>Dependencies point towards the required module. Optional contributions instead
    /// match a declared target or a shared capability; common dependencies imply no affinity.</summary>
    public IEnumerable<ModuleOffer> AddOns(string id)
    {
        foreach (var dependent in Dependents(id))
            if (dependent.Kind == "extension") yield return dependent;
        if (_tags.TryGetValue("game." + id, out var targeted))
            foreach (var offer in targeted)
                if (offer.Kind == "extension") yield return offer;
        if (Find(id) is not { } owner) yield break;
        foreach (var tag in owner.Tags)
            if (tag.StartsWith("accepts.", StringComparison.Ordinal) && tag.Length > 8
                && _tags.TryGetValue("provides." + tag[8..], out var providers))
                foreach (var provider in providers)
                    if (provider.Kind == "extension" && provider.Id != id) yield return provider;
    }

    /// <summary>Store identities must match exactly. A declared owner takes precedence over
    /// short-id inference, which is never used for a store or local executable.</summary>
    public IReadOnlyList<ModuleOffer> ForGame(GameCard game)
    {
        List<string>? owners = null;
        if (game.Source == GameCardSources.Module)
        {
            if (!_owners.TryGetValue(GameIdAliases.Qualify(game.GameId), out owners)
                && GameIdAliases.Short(game.GameId) is { } key && _gameIds.TryGetValue(key, out var id))
                owners = [id];
        }
        var matches = game.ExternalIdentity is { } identity
            ? _tags.GetValueOrDefault($"{identity.Kind}.{identity.Value}") : null;
        if (owners is null && matches is null) return [];
        var result = new List<ModuleOffer>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Include(ModuleOffer offer)
        {
            if (seen.Add(offer.Id)) result.Add(offer);
        }
        if (owners is not null)
            foreach (var owner in owners)
                if (Find(owner) is { } offer) Include(offer);
        if (matches is not null)
            foreach (var offer in matches)
                if (offer.Kind == "game") Include(offer);
        if (owners is not null)
            foreach (var owner in owners)
                foreach (var addon in AddOns(owner)) Include(addon);
        if (matches is not null)
            foreach (var offer in matches)
            {
                if (offer.Kind == "extension") Include(offer);
                else if (owners?.Contains(offer.Id) != true)
                    foreach (var addon in AddOns(offer.Id)) Include(addon);
            }
        return result;
    }

    /// <summary>Reverse index for the manager: one offer can serve several library games.</summary>
    public IReadOnlyDictionary<string, List<string>> GamesForOffers(IEnumerable<GameCard> games)
    {
        var names = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var game in games)
            foreach (var offer in ForGame(game))
                Add(names, offer.Id, game.DisplayName);
        return names;
    }
}
