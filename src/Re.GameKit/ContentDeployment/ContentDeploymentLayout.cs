using Re.Product;

namespace Re.GameKit;

/// <summary>Where a deployment may write and how it prefers to place files. Roots are absolute and
/// normalized by the engine; a target that resolves outside its root is refused, never clamped.
/// <see cref="IgnoredPrefixes"/> are relative paths a game owns for itself (saves, logs, config):
/// the engine neither scans, tracks nor removes files below them. <see cref="CaseInsensitive"/>
/// defaults to the host filesystem rules; a game may override it for a case-sensitive volume.
/// <see cref="FileConflictPolicy"/> selects how several desired entries for one target are
/// treated and defaults to <see cref="ContentDeploymentConflictPolicies.Strict"/>.</summary>
public sealed record ContentDeploymentLayout(
    IReadOnlyList<ContentRoot> Roots,
    IReadOnlyList<ContentFileTarget> IgnoredPrefixes,
    bool? CaseInsensitive = null,
    string DefaultMethod = ContentDeploymentMethods.Auto)
{
    /// <summary>How duplicate desired targets are resolved. Defaults to strict, which refuses the
    /// plan; set <see cref="ContentDeploymentConflictPolicies.HighestPriorityWins"/> to keep the
    /// deterministic winner instead.</summary>
    public string FileConflictPolicy { get; init; } = ContentDeploymentConflictPolicies.Strict;
}

/// <summary>Bounded evidence gathering. The hash budget keeps inspection cheap on a large client;
/// a file over the single-file or total budget keeps only its size and last-write time.</summary>
internal sealed record ContentDeploymentLimits
{
    public long MaxHashedFileBytes { get; init; } = 8L * 1024 * 1024;

    public long MaxHashedBytes { get; init; } = 512L * 1024 * 1024;

    public int MaxUntracked { get; init; } = 10_000;

    /// <summary>Upper bound on files a deep scan will hash. Past it the scan keeps listing files
    /// but stops hashing, so a hostile or enormous tree cannot turn a verify into an unbounded run.</summary>
    public int MaxHashedFiles { get; init; } = 200_000;

    public TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(30);
}
