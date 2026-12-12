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
}

/// <summary>One entry's ordering constraints. <see cref="Masters"/> are hard prerequisites;
/// <see cref="After"/> and <see cref="Before"/> are softer ordered references. The planner is
/// game-neutral; a provider decides which facts become constraints.</summary>
public sealed record ContentSortEntry(
    string Id,
    IReadOnlyList<string>? Masters = null,
    IReadOnlyList<string>? After = null,
    IReadOnlyList<string>? Before = null,
    bool Enabled = true);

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
