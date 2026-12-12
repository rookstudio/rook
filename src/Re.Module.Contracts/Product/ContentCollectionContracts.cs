namespace Re.Product;

/// <summary>The stable collection schema version this platform understands.</summary>
public static class ContentCollectionSchemas
{
    /// <summary>Schema 3: ordered phases, optional entries, rules, choices and patches.</summary>
    public const int Current = 3;
}

/// <summary>Stable refusals a collection plan can carry.</summary>
public static class ContentCollectionErrorCodes
{
    /// <summary>The document uses another schema version.</summary>
    public const string UnsupportedSchema = "content.collection.unsupported-schema";

    /// <summary>A phase is missing or declared twice.</summary>
    public const string InvalidPhase = "content.collection.invalid-phase";

    /// <summary>An entry names a phase the collection does not declare.</summary>
    public const string UnknownPhase = "content.collection.unknown-phase";

    /// <summary>Two entries claim one id.</summary>
    public const string DuplicateEntry = "content.collection.duplicate-entry";

    /// <summary>A required dependency is absent or disabled.</summary>
    public const string MissingDependency = "content.collection.missing-dependency";

    /// <summary>Two selected entries declare a conflict.</summary>
    public const string EntryConflict = "content.collection.entry-conflict";

    /// <summary>A patch target or source is not a confined relative path.</summary>
    public const string PatchEscape = "content.collection.patch-escape";

    /// <summary>Two selected patches claim one target.</summary>
    public const string DuplicatePatch = "content.collection.duplicate-patch";

    /// <summary>The document is not valid collection JSON.</summary>
    public const string InvalidDocument = "content.collection.invalid-document";
}

/// <summary>One patch a collection applies after its entry is installed. A patch names a target
/// below the game instance; <see cref="Source"/> replaces it and <see cref="Remove"/> deletes it.
/// Both are data; the game's installer decides how to materialize the bytes.</summary>
public sealed record ContentCollectionPatch(
    string Target,
    string? Source = null,
    bool Remove = false);

/// <summary>One collection entry. <see cref="DependsOn"/> is a hard rule, <see cref="ConflictsWith"/>
/// a symmetric refusal; a missing/duplicate rule is a plan conflict, not a silent skip.</summary>
public sealed record ContentCollectionEntry(
    string Id,
    string Source,
    string? Version = null,
    string Phase = "install",
    bool Optional = false,
    IReadOnlyList<string>? DependsOn = null,
    IReadOnlyList<string>? ConflictsWith = null,
    IReadOnlyList<ContentCollectionPatch>? Patches = null,
    IReadOnlyDictionary<string, string>? Choices = null);

/// <summary>A portable collection document. <see cref="Phases"/> is ordered; an entry belongs to
/// exactly one phase and a phase barrier is explicit in the plan.</summary>
public sealed record ContentCollection(
    int SchemaVersion,
    string Id,
    string GameId,
    string Name,
    IReadOnlyList<string> Phases,
    IReadOnlyList<ContentCollectionEntry> Entries);

/// <summary>The selected entries for one phase, in the collection's order.</summary>
public sealed record ContentCollectionPhasePlan(
    string Phase,
    IReadOnlyList<string> EntryIds);

/// <summary>A read-only plan: which entries survive choices and rules, in which phase, plus every
/// conflict. It never resolves a provider or writes an instance.</summary>
public sealed record ContentCollectionPlan(
    string CollectionId,
    string GameId,
    bool CanApply,
    IReadOnlyList<ContentCollectionPhasePlan> Phases,
    IReadOnlyList<ContentFileConflict> Conflicts,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, string> Choices);

/// <summary>Headless optional-entry choices keyed by entry id. A value of <c>false</c>, <c>0</c> or
/// <c>no</c> omits an optional entry; any other value includes it. A required entry ignores the
/// key.</summary>
public sealed record ContentCollectionChoices(IReadOnlyDictionary<string, string>? Values = null)
{
    /// <summary>Reads one choice or null when absent.</summary>
    public string? Get(string entryId) =>
        Values is not null && Values.TryGetValue(entryId, out var value) ? value : null;

    /// <summary>True when an optional entry is selected by the caller.</summary>
    public bool Includes(string entryId)
    {
        var value = Get(entryId);
        if (value is null)
            return false;
        return value.Trim().ToLowerInvariant() is not ("false" or "0" or "no" or "off");
    }
}
