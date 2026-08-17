namespace Re.Abi;

/// <summary>Policy governing a single extension point.</summary>
public sealed record ExtensionPointPolicy(
    Cardinality Cardinality = Cardinality.Many,
    Ordering Ordering = Ordering.Priority,
    OnConflict Conflict = OnConflict.AllHonored,
    TrustLevel MinimumTrust = TrustLevel.Unsigned,
    WireMode Wire = WireMode.Serializable);

/// <summary>How many honored contributions an extension point accepts.</summary>
public enum Cardinality
{
    /// <summary>At most one honored contribution.</summary>
    One,

    /// <summary>Any number of honored contributions.</summary>
    Many
}

/// <summary>How contributions are ordered.</summary>
public enum Ordering
{
    /// <summary>By <see cref="ContributionMeta.Priority"/> descending.</summary>
    Priority,

    /// <summary>By declaration order.</summary>
    DeclarationOrder
}

/// <summary>What to do when a <see cref="Cardinality.One"/> point receives several candidates.</summary>
public enum OnConflict
{
    /// <summary>All candidates are conflicted; the point yields nothing.</summary>
    Fail,

    /// <summary>Ask the user to pick. Without a UI layer this degrades to <see cref="Fail"/>.</summary>
    AskUser,

    /// <summary>First candidate wins; the rest are superseded.</summary>
    AllHonored
}

/// <summary>Whether a contribution may cross a process boundary.</summary>
public enum WireMode
{
    /// <summary>In-process only; no serialization contract.</summary>
    InProcessOnly,

    /// <summary>Must be serializable (wire-safe records).</summary>
    Serializable
}

/// <summary>Optional metadata carried by a contribution.</summary>
public sealed record ContributionMeta(int Priority = 0, string? Description = null);

/// <summary>A contribution: a value, its source plugin and its metadata.</summary>
public sealed record Contribution<TContribution>(
    TContribution Value, PluginId Source, ContributionMeta Meta);

/// <summary>Live, resolved view of a single extension point.</summary>
public interface IExtensionPoint<TContribution>
{
    /// <summary>This point's stable id.</summary>
    ExtensionPointId Id { get; }

    /// <summary>Already filtered by trust and ordered by the point's policy.</summary>
    IReadOnlyList<Contribution<TContribution>> Contributions { get; }

    /// <summary>For <see cref="Cardinality.One"/>. False if there are no contributions or an
    /// unresolved conflict.</summary>
    bool TryGetSingle(out Contribution<TContribution>? only);
}