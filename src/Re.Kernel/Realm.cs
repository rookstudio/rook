using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>What a storage area can honestly do. Declared, never assumed: the platform's promises
/// about deduplication, atomic activation and rollback are COMPUTED from these, so a realm that
/// overstates them turns honest degradation into silent breakage.</summary>
/// <param name="AtomicSwap">Replacing a committed target is atomic, so a reader never sees a half
/// write. Without it a commit needs a declared fallback and a restore recipe.</param>
/// <param name="Reflink">Copy-on-write clones share extents. Measured on btrfs: 20 clones of a 64 MiB
/// file cost 0.8 MiB, and a clone is ~14x faster than a copy. This single flag is the difference
/// between deduplication being real and being a slogan.</param>
/// <param name="Hardlink">Links share one inode — cheap, but a write through one is visible through
/// all, which is a property that MUST be recorded rather than remembered.</param>
/// <param name="CaseSensitive">Two targets differing only in case are two targets.</param>
/// <param name="Reserve">Space can be claimed before it is written, so a stage can refuse to begin
/// instead of failing halfway.</param>
public readonly record struct RealmFeatures(
    bool AtomicSwap,
    bool Reflink,
    bool Hardlink,
    bool CaseSensitive,
    bool Reserve);

/// <summary>How bytes were put in place. Recorded in the journal because the consequences differ:
/// a hardlinked target is shared, a copied one is not, and "which was it" cannot be a memory.</summary>
public enum Materialization
{
    /// <summary>Extents shared copy-on-write. Cheap, independent after write.</summary>
    Reflink,

    /// <summary>One inode, many names. Cheapest, and a write is visible through every name.</summary>
    Hardlink,

    /// <summary>Independent bytes. Always available, never free.</summary>
    Copy
}

/// <summary>A place bytes can live. The kernel never builds a path and never parses one: it hands a
/// realm an opaque target and compares targets by prefix. Which realm is a local disk, a network
/// share or a remote service is a contributed implementation the kernel cannot tell apart.</summary>
public interface IRealm
{
    /// <summary>What this realm can honestly do.</summary>
    RealmFeatures Features { get; }

    /// <summary>Free space, when the realm can say. Null means unknown, which is treated as
    /// "cannot promise", never as "plenty".</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Free bytes, or null when unknowable.</returns>
    Task<long?> CapacityAsync(CancellationToken ct);

    /// <summary>Fingerprints what is at <paramref name="target"/>, or null when nothing is.</summary>
    /// <param name="target">Opaque target address.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The fingerprint, or null.</returns>
    Task<Fingerprint?> FingerprintAsync(string target, CancellationToken ct);

    /// <summary>Writes <paramref name="content"/> to a staged form for <paramref name="step"/>. A
    /// staged form is invisible to the world and discardable without trace, which is what lets a
    /// crash between staging and committing be recovered rather than guessed at.</summary>
    /// <param name="step">The step staging this write.</param>
    /// <param name="content">The bytes to stage.</param>
    /// <param name="ct">Cancellation.</param>
    Task StageAsync(StepId step, ReadOnlyMemory<byte> content, CancellationToken ct);

    /// <summary>Moves a staged form into place at <paramref name="target"/>, atomically when
    /// <see cref="RealmFeatures.AtomicSwap"/> allows.</summary>
    /// <param name="step">The step whose staged form to commit.</param>
    /// <param name="target">Where it lands.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>How the bytes were put in place, for the journal.</returns>
    Task<Materialization> CommitAsync(StepId step, string target, CancellationToken ct);

    /// <summary>Whether a staged form exists for <paramref name="step"/>.</summary>
    /// <param name="step">The step to check.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when staged bytes are waiting.</returns>
    Task<bool> HasStagedAsync(StepId step, CancellationToken ct);

    /// <summary>Throws away a staged form. Always safe: nothing references it.</summary>
    /// <param name="step">The step whose staged form to discard.</param>
    /// <param name="ct">Cancellation.</param>
    Task DiscardAsync(StepId step, CancellationToken ct);
}
