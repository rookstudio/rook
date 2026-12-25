using System.Text;
using Re.Product;
using Re.Product.Api;

namespace Rook.Desktop.Core.Library;

/// <summary>One projected row together with precomputed deterministic search text.</summary>
internal sealed record LibraryIndexedRow(LibraryGameRow Row, string SearchText);

/// <summary>Immutable result of projecting installed cards, installed modules and signed game
/// offers into installed and available partitions in deterministic source order.</summary>
internal sealed record LibraryProjectionResult(
    IReadOnlyList<LibraryIndexedRow> Entries,
    IReadOnlyList<LibraryGameRow> AllRows,
    IReadOnlyList<LibraryGameRow> InstalledRows,
    IReadOnlyList<LibraryGameRow> AvailableRows);

/// <summary>Declared game contribution facts extracted from an installed module manifest without
/// naming module SDK types in Desktop Core.</summary>
internal sealed record LibraryContribution(
    string Id,
    string Name,
    IReadOnlyDictionary<string, string>? StoreIds,
    string? Executable,
    IReadOnlyList<string>? Roots,
    IReadOnlyList<string>? Tools);

/// <summary>Pure deterministic projection, search matching and trigger matching for the library
/// read model. Identifier mapping rule: exact ordinal equality ranks above case-insensitive
/// equality, which ranks above the documented <c>eco:</c> short/qualified alias from
/// <see cref="GameIdAliases"/>. An installed module maps to an overview card through a declared
/// contribution id first, then through its module id alias. A registry game offer maps to an
/// installed module when its id matches the module id or one of that module's game contribution
/// ids by the same ranking. If two candidates tie at the same best rank, the mapping fails closed
/// (no module or contribution is attached) rather than depending on inventory order. Offers that
/// map to an installed card or module are never repeated in the available section. Only game-kind
/// offers are projected and platform compatibility is the host's returned filter, not a local
/// recomputation. Trigger suggestions intersect offer triggers with active host trigger ids by
/// exact ordinal token; unknown or inactive triggers are ignored and never authorize
/// installation.</summary>
internal static class LibraryProjection
{
    /// <summary>Key prefix for rows backed by an installed overview game card.</summary>
    internal const string GameKeyPrefix = "game:";

    /// <summary>Key prefix for rows backed by a registry offer.</summary>
    internal const string OfferKeyPrefix = "offer:";

    private const int NoMatch = int.MaxValue;

    /// <summary>Projects the loaded sources into deterministic installed and available rows.
    /// Installed rows preserve overview card order followed by installed offer-only rows in
    /// registry page order; available rows preserve registry page order. Callers pass game-kind
    /// registry offers deduplicated by id in page order.</summary>
    internal static LibraryProjectionResult Project(
        IReadOnlyList<GameCard> cards,
        IReadOnlyList<ModuleInfo> modules,
        IReadOnlyList<ModuleOffer> gameOffers,
        IReadOnlySet<string> activeTriggers)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(gameOffers);
        ArgumentNullException.ThrowIfNull(activeTriggers);

        // Keep the full inventory for management, but do not synthesize playable cards
        // from an installed package that the host deliberately did not start.
        var inactive = modules.Where(module => module.Maintenance?.Active == false)
            .Select(module => module.Id).ToHashSet(StringComparer.Ordinal);
        if (inactive.Count != 0)
        {
            modules = modules.Where(module => !inactive.Contains(module.Id)).ToArray();
            gameOffers = gameOffers.Where(offer => !inactive.Contains(offer.Id)).ToArray();
        }

        var cardMatches = new (ModuleInfo Module, LibraryContribution? Contribution)?[cards.Count];
        var installedRows = new List<LibraryGameRow>(cards.Count);
        var matchedOffers = new bool[gameOffers.Count];

        for (var cardIndex = 0; cardIndex < cards.Count; cardIndex++)
        {
            var card = cards[cardIndex];
            var match = FindModuleForCard(card, modules);
            cardMatches[cardIndex] = match;
            var bestOfferIndex = -1;
            var bestRank = NoMatch;
            for (var offerIndex = 0; offerIndex < gameOffers.Count; offerIndex++)
            {
                var rank = OfferMatchRank(
                    gameOffers[offerIndex],
                    card,
                    match?.Module,
                    match?.Contribution);
                if (rank < bestRank)
                {
                    bestRank = rank;
                    bestOfferIndex = offerIndex;
                }
            }

            ModuleOffer? primaryOffer = null;
            if (bestOfferIndex >= 0)
            {
                primaryOffer = gameOffers[bestOfferIndex];
                matchedOffers[bestOfferIndex] = true;
            }

            installedRows.Add(BuildInstalledCardRow(
                card,
                match?.Module,
                match?.Contribution,
                primaryOffer,
                activeTriggers));
        }

        var availableRows = new List<LibraryGameRow>();
        for (var offerIndex = 0; offerIndex < gameOffers.Count; offerIndex++)
        {
            if (matchedOffers[offerIndex])
                continue;
            var offer = gameOffers[offerIndex];
            if (MatchesAnyInstalledCard(offer, cards, cardMatches))
                continue;
            var moduleMatch = FindModuleForOffer(offer, modules);
            if (offer.Installed || moduleMatch is not null)
            {
                installedRows.Add(BuildInstalledOfferRow(
                    offer,
                    moduleMatch?.Module,
                    moduleMatch?.Contribution,
                    activeTriggers));
                continue;
            }

            availableRows.Add(BuildAvailableRow(offer, activeTriggers));
        }

        var entries = new List<LibraryIndexedRow>(installedRows.Count + availableRows.Count);
        var allRows = new LibraryGameRow[installedRows.Count + availableRows.Count];
        for (var index = 0; index < installedRows.Count; index++)
        {
            var row = installedRows[index];
            entries.Add(new LibraryIndexedRow(row, BuildSearchText(row)));
            allRows[index] = row;
        }

        for (var index = 0; index < availableRows.Count; index++)
        {
            var row = availableRows[index];
            entries.Add(new LibraryIndexedRow(row, BuildSearchText(row)));
            allRows[installedRows.Count + index] = row;
        }

        return new LibraryProjectionResult(
            entries,
            allRows,
            installedRows.ToArray(),
            availableRows.ToArray());
    }

    /// <summary>Splits a search expression into whitespace-separated terms. Every term must match
    /// the projection text case-insensitively.</summary>
    internal static IReadOnlyList<string> ParseSearchTerms(string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
            return [];
        return searchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Whether every search term occurs in the row's precomputed text using
    /// case-insensitive ordinal substring matching.</summary>
    internal static bool Matches(LibraryIndexedRow entry, IReadOnlyList<string> terms)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(terms);
        foreach (var term in terms)
        {
            if (!entry.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static int BaseMatchRank(string? candidate, string? target)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(target))
            return NoMatch;
        if (string.Equals(candidate, target, StringComparison.Ordinal))
            return 0;
        if (string.Equals(candidate, target, StringComparison.OrdinalIgnoreCase))
            return 1;
        return GameIdAliases.Matches(candidate, target) ? 2 : NoMatch;
    }

    private static LibraryContribution ToContribution(
        string id,
        string name,
        IReadOnlyDictionary<string, string>? storeIds,
        string? executable,
        IReadOnlyList<string>? roots,
        IReadOnlyList<string>? tools) =>
        new(id, name, storeIds, executable, roots, tools);

    private static (ModuleInfo Module, LibraryContribution? Contribution)? FindModuleForCard(
        GameCard card,
        IReadOnlyList<ModuleInfo> modules)
    {
        ModuleInfo? bestModule = null;
        LibraryContribution? bestContribution = null;
        var bestRank = NoMatch;
        var ambiguous = false;

        void Consider(ModuleInfo module, LibraryContribution? contribution, int rank)
        {
            if (rank == NoMatch)
                return;
            if (rank < bestRank)
            {
                bestRank = rank;
                bestModule = module;
                bestContribution = contribution;
                ambiguous = false;
                return;
            }
            if (rank != bestRank)
                return;
            if (!ReferenceEquals(bestModule, module)
                || (bestContribution is null) != (contribution is null)
                || !string.Equals(bestContribution?.Id, contribution?.Id, StringComparison.Ordinal))
            {
                ambiguous = true;
            }
        }

        foreach (var module in modules)
        {
            foreach (var game in module.Games)
            {
                var baseRank = BaseMatchRank(game.Id, card.GameId);
                if (baseRank != NoMatch)
                {
                    Consider(
                        module,
                        ToContribution(
                            game.Id,
                            game.Name,
                            game.StoreIds,
                            game.Executable,
                            game.Roots,
                            game.Tools),
                        baseRank * 2);
                }
            }
            var moduleRank = BaseMatchRank(module.Id, card.GameId);
            if (moduleRank != NoMatch)
                Consider(module, null, moduleRank * 2 + 1);
        }

        return ambiguous || bestModule is null ? null : (bestModule, bestContribution);
    }

    private static (ModuleInfo Module, LibraryContribution? Contribution)? FindModuleForOffer(
        ModuleOffer offer,
        IReadOnlyList<ModuleInfo> modules)
    {
        ModuleInfo? bestModule = null;
        LibraryContribution? bestContribution = null;
        var bestRank = NoMatch;
        var ambiguous = false;

        void Consider(ModuleInfo module, LibraryContribution? contribution, int rank)
        {
            if (rank == NoMatch)
                return;
            if (rank < bestRank)
            {
                bestRank = rank;
                bestModule = module;
                bestContribution = contribution;
                ambiguous = false;
                return;
            }
            if (rank != bestRank)
                return;
            if (!ReferenceEquals(bestModule, module)
                || (bestContribution is null) != (contribution is null)
                || !string.Equals(bestContribution?.Id, contribution?.Id, StringComparison.Ordinal))
            {
                ambiguous = true;
            }
        }

        foreach (var module in modules)
        {
            var moduleRank = BaseMatchRank(module.Id, offer.Id);
            if (moduleRank != NoMatch)
                Consider(module, null, moduleRank * 2);
            foreach (var game in module.Games)
            {
                var contributionRank = BaseMatchRank(game.Id, offer.Id);
                if (contributionRank == NoMatch)
                    continue;
                Consider(
                    module,
                    ToContribution(
                        game.Id,
                        game.Name,
                        game.StoreIds,
                        game.Executable,
                        game.Roots,
                        game.Tools),
                    contributionRank * 2 + 1);
            }
        }

        if (ambiguous || bestModule is null)
            return null;
        if (bestContribution is not null)
            return (bestModule, bestContribution);

        LibraryContribution? selected = null;
        var selectedRank = NoMatch;
        var contributionAmbiguous = false;
        foreach (var game in bestModule.Games)
        {
            var contributionRank = BaseMatchRank(game.Id, offer.Id);
            if (contributionRank == NoMatch)
                continue;
            var rank = contributionRank * 2 + 1;
            if (rank < selectedRank)
            {
                selectedRank = rank;
                selected = ToContribution(
                    game.Id,
                    game.Name,
                    game.StoreIds,
                    game.Executable,
                    game.Roots,
                    game.Tools);
                contributionAmbiguous = false;
            }
            else if (rank == selectedRank)
            {
                contributionAmbiguous = true;
            }
        }
        if (selectedRank != NoMatch)
            return (bestModule, contributionAmbiguous ? null : selected);
        if (bestModule.Games.Count == 1)
        {
            var game = bestModule.Games[0];
            return (
                bestModule,
                ToContribution(
                    game.Id,
                    game.Name,
                    game.StoreIds,
                    game.Executable,
                    game.Roots,
                    game.Tools));
        }
        return (bestModule, null);
    }

    private static bool MatchesAnyInstalledCard(
        ModuleOffer offer,
        IReadOnlyList<GameCard> cards,
        (ModuleInfo Module, LibraryContribution? Contribution)?[] matches)
    {
        for (var index = 0; index < cards.Count; index++)
        {
            var match = matches[index];
            if (OfferMatchesCard(offer, cards[index], match?.Module, match?.Contribution))
                return true;
        }
        return false;
    }

    private static bool OfferMatchesCard(
        ModuleOffer offer,
        GameCard card,
        ModuleInfo? module,
        LibraryContribution? contribution) =>
        OfferMatchRank(offer, card, module, contribution) != NoMatch;

    private static int OfferMatchRank(
        ModuleOffer offer,
        GameCard card,
        ModuleInfo? module,
        LibraryContribution? contribution)
    {
        var best = NoMatch;
        void Consider(int baseRank, int offset)
        {
            if (baseRank == NoMatch)
                return;
            var rank = baseRank * 2 + offset;
            if (rank < best)
                best = rank;
        }

        if (module is not null)
        {
            Consider(BaseMatchRank(offer.Id, module.Id), 0);
            foreach (var game in module.Games)
                Consider(BaseMatchRank(offer.Id, game.Id), 1);
        }
        if (contribution is not null)
            Consider(BaseMatchRank(offer.Id, contribution.Id), 1);
        Consider(BaseMatchRank(offer.Id, card.GameId), 6);
        return best;
    }

    private static LibraryGameRow BuildInstalledCardRow(
        GameCard card,
        ModuleInfo? module,
        LibraryContribution? contribution,
        ModuleOffer? offer,
        IReadOnlySet<string> activeTriggers)
    {
        var key = GameKeyPrefix + card.GameId;
        var (suggested, matchedTriggers) = MatchTriggers(offer, activeTriggers);
        return new LibraryGameRow(
            key,
            LibraryGameSection.Installed,
            card.GameId,
            module?.Id ?? offer?.Id,
            offer?.Id,
            FirstNonBlank(
                card.DisplayName,
                offer?.DisplayName,
                contribution?.Name,
                module?.Id,
                card.GameId,
                key),
            FirstNonBlankOrNull(card.Summary, offer?.Summary),
            offer?.UpdateAvailable ?? false,
            suggested,
            matchedTriggers,
            CopyTags(offer),
            BuildContributionFacts(card.Facts, module, contribution, offer),
            card,
            module,
            offer);
    }

    private static LibraryGameRow BuildInstalledOfferRow(
        ModuleOffer offer,
        ModuleInfo? module,
        LibraryContribution? contribution,
        IReadOnlySet<string> activeTriggers)
    {
        var key = OfferKeyPrefix + offer.Id;
        var (suggested, matchedTriggers) = MatchTriggers(offer, activeTriggers);
        return new LibraryGameRow(
            key,
            LibraryGameSection.Installed,
            contribution?.Id,
            module?.Id ?? offer.Id,
            offer.Id,
            FirstNonBlank(offer.DisplayName, contribution?.Name, module?.Id, offer.Id, key),
            FirstNonBlankOrNull(offer.Summary, contribution?.Name),
            offer.UpdateAvailable,
            suggested,
            matchedTriggers,
            CopyTags(offer),
            BuildContributionFacts(null, module, contribution, offer),
            null,
            module,
            offer);
    }

    private static LibraryGameRow BuildAvailableRow(
        ModuleOffer offer,
        IReadOnlySet<string> activeTriggers)
    {
        var key = OfferKeyPrefix + offer.Id;
        var (suggested, matchedTriggers) = MatchTriggers(offer, activeTriggers);
        return new LibraryGameRow(
            key,
            LibraryGameSection.Available,
            null,
            offer.Id,
            offer.Id,
            FirstNonBlank(offer.DisplayName, offer.Id, key),
            FirstNonBlankOrNull(offer.Summary),
            offer.UpdateAvailable,
            suggested,
            matchedTriggers,
            CopyTags(offer),
            BuildContributionFacts(null, null, null, offer),
            null,
            null,
            offer);
    }

    private static (bool Suggested, IReadOnlyList<string> Matched) MatchTriggers(
        ModuleOffer? offer,
        IReadOnlySet<string> activeTriggers)
    {
        if (offer is null
            || offer.Triggers is not { Count: > 0 }
            || activeTriggers.Count == 0)
        {
            return (false, []);
        }

        List<string>? matched = null;
        foreach (var trigger in offer.Triggers)
        {
            if (string.IsNullOrWhiteSpace(trigger) || !activeTriggers.Contains(trigger))
                continue;
            matched ??= [];
            if (!matched.Contains(trigger, StringComparer.Ordinal))
                matched.Add(trigger);
        }
        return matched is null ? (false, []) : (true, matched.ToArray());
    }

    private static IReadOnlyList<string> CopyTags(ModuleOffer? offer) =>
        offer?.Tags is { Count: > 0 } tags ? tags.ToArray() : [];

    private static IReadOnlyDictionary<string, string> BuildContributionFacts(
        IReadOnlyDictionary<string, string>? cardFacts,
        ModuleInfo? module,
        LibraryContribution? contribution,
        ModuleOffer? offer)
    {
        var facts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (cardFacts is not null)
        {
            foreach (var pair in cardFacts)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key))
                    facts[pair.Key] = pair.Value;
            }
        }
        if (module is not null)
        {
            facts["module.id"] = module.Id;
            if (!string.IsNullOrWhiteSpace(module.Version))
                facts["module.version"] = module.Version;
        }
        if (contribution is not null)
        {
            facts["game.id"] = contribution.Id;
            if (!string.IsNullOrWhiteSpace(contribution.Name))
                facts["game.name"] = contribution.Name;
            if (contribution.StoreIds is not null)
            {
                foreach (var pair in contribution.StoreIds)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Key))
                        facts["store." + pair.Key] = pair.Value;
                }
            }
            if (!string.IsNullOrWhiteSpace(contribution.Executable))
                facts["executable"] = contribution.Executable;
            if (contribution.Roots is { Count: > 0 })
                facts["roots"] = string.Join(" ", contribution.Roots);
            if (contribution.Tools is { Count: > 0 })
                facts["tools"] = string.Join(" ", contribution.Tools);
        }
        if (offer is not null)
        {
            if (!string.IsNullOrWhiteSpace(offer.Group))
                facts["offer.group"] = offer.Group.Trim();
            if (offer.Platforms is { Count: > 0 })
                facts["offer.platforms"] = string.Join(" ", offer.Platforms);
            if (!string.IsNullOrWhiteSpace(offer.Source))
                facts["offer.source"] = offer.Source;
            if (offer.Dependencies is not null)
            {
                foreach (var dependency in offer.Dependencies)
                {
                    if (!string.IsNullOrWhiteSpace(dependency.Id))
                        facts["offer.dependency." + dependency.Id] = dependency.Range;
                }
            }
        }
        return facts;
    }

    private static string BuildSearchText(LibraryGameRow row)
    {
        var builder = new StringBuilder();
        AppendField(builder, row.Key);
        AppendField(builder, row.GameId);
        AppendField(builder, row.ModuleId);
        AppendField(builder, row.OfferId);
        AppendField(builder, row.DisplayName);
        AppendField(builder, row.Summary);
        foreach (var tag in row.Tags)
            AppendField(builder, tag);
        foreach (var pair in row.ContributionFacts)
        {
            AppendField(builder, pair.Key);
            AppendField(builder, pair.Value);
        }
        return builder.ToString();
    }

    private static void AppendField(StringBuilder builder, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        builder.Append(value).Append('\n');
    }

    private static string FirstNonBlank(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return string.Empty;
    }

    private static string? FirstNonBlankOrNull(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }
}
