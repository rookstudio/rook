using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>What a storage area can honestly do; the platform's deduplication, activation and rollback promises are computed from these, so overstatement turns honest degradation into silent breakage.</summary>
/// <param name="AtomicSwap">Replacing a committed target is atomic, so readers never see a half write; without it a commit needs a declared fallback.</param>
/// <param name="Reflink">Copy-on-write clones share extents; this flag is the difference between deduplication being real and nominal.</param>
/// <param name="Hardlink">Links share one inode, so a write through one is visible through all.</param>
/// <param name="CaseSensitive">Two targets differing only in case are two targets.</param>
/// <param name="Reserve">Space can be claimed before it is written, so a stage can refuse to begin
/// instead of failing halfway.</param>
/// <param name="SameVolume">The store and world are observed on one volume; false means every
/// materialization is a copy and effect plans that write must be refused or explicitly accepted.</param>
public readonly record struct RealmFeatures(
    bool AtomicSwap,
    bool Reflink,
    bool Hardlink,
    bool CaseSensitive,
    bool Reserve,
    bool SameVolume = true);

/// <summary>How bytes were put in place; recorded in the journal because a hardlinked target is shared and a copied one is not.</summary>
public enum Materialization
{
    /// <summary>Extents shared copy-on-write.</summary>
    Reflink,

    /// <summary>One inode, many names; a write is visible through every name.</summary>
    Hardlink,

    /// <summary>Independent bytes.</summary>
    Copy
}

/// <summary>A place bytes can live; the kernel hands a realm an opaque target and compares targets by prefix, never building or parsing a path.</summary>
public interface IRealm
{
    /// <summary>What this realm can honestly do.</summary>
    RealmFeatures Features { get; }

    /// <summary>Free space, when the realm can say; null means "cannot promise", never "plenty".</summary>
    Task<long?> CapacityAsync(CancellationToken ct);

    /// <summary>Fingerprints what is at <paramref name="target"/>, or null when nothing is.</summary>
    /// <param name="target">The opaque target to look at.</param>
    /// <param name="algorithm">The currency to answer in, so the answer is comparable with a
    /// promise made elsewhere; null means the realm's own. An algorithm the realm cannot compute is
    /// refused rather than answered in another, which would read as corruption.</param>
    /// <param name="ct">Cancellation.</param>
    Task<Fingerprint?> FingerprintAsync(string target, string? algorithm, CancellationToken ct);

    /// <summary>Writes <paramref name="content"/> to a staged form for <paramref name="step"/>; staged forms are invisible and discardable without trace.</summary>
    Task StageAsync(StepId step, ReadOnlyMemory<byte> content, CancellationToken ct);

    /// <summary>Moves a staged form into place at <paramref name="target"/>, atomically when <see cref="RealmFeatures.AtomicSwap"/> allows, and says how the bytes got there.</summary>
    /// <param name="step">Whose staged form to publish.</param>
    /// <param name="target">Where it goes.</param>
    /// <param name="promised">What the step promised for this target, checked against the staged
    /// bytes before any of them reach the world; null promises nothing and commits whatever is
    /// staged. A realm that cannot verify the promise refuses instead of committing and letting a
    /// post-check report it afterwards - by then the world already holds the wrong bytes.</param>
    /// <param name="ct">Cancellation.</param>
    Task<Materialization> CommitAsync(
        StepId step, string target, Fingerprint? promised, CancellationToken ct);

    /// <summary>Whether a staged form exists for <paramref name="step"/>.</summary>
    Task<bool> HasStagedAsync(StepId step, CancellationToken ct);

    /// <summary>Throws away a staged form; always safe, nothing references it.</summary>
    Task DiscardAsync(StepId step, CancellationToken ct);
}
