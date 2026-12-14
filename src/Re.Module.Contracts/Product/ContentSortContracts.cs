namespace Re.Product;

/// <summary>Stable conflict kinds a neutral load-order plan can report.</summary>
public static class ContentSortConflictKinds
{
    /// <summary>A master entry the game does not have.</summary>
    public const string MissingMaster = "missing-master";

    /// <summary>An after/before reference the game does not have.</summary>
    public const string MissingReference = "missing-reference";

    /// <summary>The constraints cannot be ordered.</summary>
    public const string Cycle = "cycle";

    /// <summary>Two entries claim one id.</summary>
    public const string Duplicate = "duplicate";

    /// <summary>A required entry is absent from the active set.</summary>
    public const string Missing = "missing";

    /// <summary>Two entries declare incompatible requirements.</summary>
    public const string Incompatible = "incompatible";

    /// <summary>A conflict that does not fit a more specific kind.</summary>
    public const string Other = "other";

    /// <summary>True when <paramref name="kind"/> is one of the stable conflict kind tokens.</summary>
    public static bool IsKnown(string? kind) => kind is
        MissingMaster or MissingReference or Cycle or Duplicate or Missing or Incompatible or Other;
}

/// <summary>One entry's ordering constraints. <see cref="Masters"/> are hard prerequisites;
/// <see cref="After"/> and <see cref="Before"/> are softer ordered references. The planner is
/// game-neutral; a provider decides which facts become constraints.</summary>
public sealed record ContentSortEntry(
    string Id,
    IReadOnlyList<string>? Masters = null,
    IReadOnlyList<string>? After = null,
    IReadOnlyList<string>? Before = null,
    bool Enabled = true)
{
    /// <summary>Optional numeric tier; lower tiers sort before higher tiers when the provider
    /// assigns a tier meaning. Defaults to zero.</summary>
    public int Tier { get; init; }

    /// <summary>Entry ids that must sort after this entry even without an explicit master rule.</summary>
    public IReadOnlyList<string> ForceAfter { get; init; } = [];

    /// <summary>Entry ids that must sort before this entry even without an explicit master rule.</summary>
    public IReadOnlyList<string> ForceBefore { get; init; } = [];

    /// <summary>Entry ids that cannot coexist with this entry in one active set.</summary>
    public IReadOnlyList<string> IncompatibleWith { get; init; } = [];

    /// <summary>True when the entry is load-bearing infrastructure such as a framework or loader.</summary>
    public bool Framework { get; init; }
}

/// <summary>A typed load-order conflict. <see cref="EntryIds"/> names the involved entries in the
/// order the planner found them; messages are advisory.</summary>
public sealed record ContentSortConflict(
    string Kind,
    IReadOnlyList<string> EntryIds,
    string Message);

/// <summary>A read-only load-order plan. <see cref="CanApply"/> is false when any constraint is
/// missing or cyclic; a game may still choose to write only when true.</summary>
public sealed record ContentSortPlan(
    string InstanceId,
    IReadOnlyList<string> Order,
    IReadOnlyList<ContentSortConflict> Conflicts,
    IReadOnlyList<string> Warnings)
{
    /// <summary>True when the order satisfies every known constraint.</summary>
    public bool CanApply => Conflicts.Count == 0;
}

/// <summary>One requested neutral sort. The provider supplies entries and constraints; the
/// platform's planner returns an order, not a game-specific mutation.</summary>
public sealed record ContentSortProviderRequest(
    string InstanceId,
    IReadOnlyList<ContentSortEntry> Entries,
    bool Confirmed = false);

/// <summary>Optional LOOT-like capability on a game contribution. It computes a deterministic
/// order from masters and after/before rules; writing that order remains the game's own edit
/// surface, so a provider cannot mutate a target as a side effect of planning.</summary>
public interface IContentSortProvider
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Plans an order without writing the game's profile.</summary>
    Task<ContentSortPlan> PlanAsync(
        ContentSortProviderRequest request,
        CancellationToken ct = default);
}

/// <summary>The installed content-sort providers, seeded by the composition root. Registration is
/// mutable during module loading and read-only once commands execute.</summary>
public sealed class ContentSortProviderRegistry
{
    private readonly ProviderRegistry<string, IContentSortProvider> _providers =
        new(StringComparer.Ordinal, ProviderConflictPolicy.Reject);

    /// <summary>Adds one provider; a duplicate game id is a module composition error.</summary>
    public void Add(IContentSortProvider provider) => AddWithOwner(provider);

    /// <summary>Adds one provider and returns its lifecycle handle.</summary>
    public ProviderRegistration<string, IContentSortProvider> AddWithOwner(
        IContentSortProvider provider,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.GameId);
        return _providers.Register(provider.GameId, provider, owner: owner);
    }

    /// <summary>Removes one provider by game id. Returns false when no provider owns it.</summary>
    public bool Remove(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;
        return _providers.Remove(gameId);
    }

    /// <summary>Removes one provider only when the id still names <paramref name="provider"/>, so
    /// a stale generation cannot withdraw its replacement.</summary>
    public bool Remove(string? gameId, IContentSortProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (string.IsNullOrWhiteSpace(gameId)
            || !_providers.TryGet(gameId, out var current)
            || !ReferenceEquals(current, provider))
        {
            return false;
        }

        return _providers.Remove(gameId);
    }

    /// <summary>Removes every provider registered under one owner.</summary>
    public int RemoveOwner(string owner) => _providers.RemoveOwner(owner);

    /// <summary>Duplicate decisions recorded by the underlying registry.</summary>
    public IReadOnlyList<ProviderConflict<string>> Conflicts => _providers.Conflicts;

    /// <summary>Finds one provider by its stable game id, or null.</summary>
    public IContentSortProvider? Find(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return null;
        return _providers.Find(gameId);
    }

    /// <summary>Lists providers in stable game-id order.</summary>
    public IReadOnlyList<IContentSortProvider> List() =>
        [.. _providers.Entries()
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Provider)];
}
