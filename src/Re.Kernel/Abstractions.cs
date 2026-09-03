using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>An observed fingerprint of one effect's target: opaque bytes-identity the kernel only
/// ever compares, never interprets. Null means "nothing is there".</summary>
/// <param name="Value">Opaque fingerprint, e.g. a content hash or a revision token.</param>
public readonly record struct Fingerprint(string Value);

/// <summary>Observes the world. The kernel needs exactly one thing from an observer: what is at an
/// effect's target right now, as something comparable. How that is obtained — hashing bytes, reading
/// an ETag, asking a service — is the observer's business.</summary>
public interface IWorldObserver
{
    /// <summary>Fingerprints <paramref name="effect"/>'s target, or null when nothing is there.</summary>
    /// <param name="effect">The effect whose target to observe.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The fingerprint, or null if the target does not exist.</returns>
    Task<Fingerprint?> ObserveAsync(Effect effect, CancellationToken ct);

    /// <summary>Whether a staged, uncommitted form for <paramref name="step"/> is present. This is
    /// what distinguishes "the step never started" from "it wrote but never committed" during
    /// recovery, and it is the reason a half-applied step is never guessed about.</summary>
    /// <param name="step">The step whose staged form to look for.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when a staged form exists.</returns>
    Task<bool> HasStagedAsync(StepId step, CancellationToken ct);

    /// <summary>Discards a staged, uncommitted form. Called during recovery for case (b).</summary>
    /// <param name="step">The step whose staged form to discard.</param>
    /// <param name="ct">Cancellation.</param>
    Task DiscardStagedAsync(StepId step, CancellationToken ct);
}

/// <summary>Performs a step's effects. The single place in the platform where the outside world
/// changes, and it only ever happens through a capability the kernel issued for exactly this step.
/// An executor that writes outside <see cref="StepEnvelope.Effects"/> is refused by the handle, not
/// discovered afterwards in a log.</summary>
public interface IStepExecutor
{
    /// <summary>Executes <paramref name="step"/> using <paramref name="capability"/>.</summary>
    /// <param name="step">What to do; its payload is opaque to the kernel.</param>
    /// <param name="capability">Grants exactly this step's declared effects and no more.</param>
    /// <param name="ct">Cancellation.</param>
    Task ExecuteAsync(StepEnvelope step, ICapability capability, CancellationToken ct);
}

/// <summary>Issues capabilities. Separated from the executor so that the right to act and the acting
/// are never the same object: an executor cannot widen what it was given.</summary>
public interface ICapabilityBroker
{
    /// <summary>Issues a handle covering exactly <paramref name="step"/>'s declared effects.</summary>
    /// <param name="step">The step to authorize.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A handle, revoked when the step ends.</returns>
    Task<ICapability> IssueAsync(StepEnvelope step, CancellationToken ct);
}

/// <summary>How an operation ended. Exactly one of these, always — "it failed and we said nothing"
/// is the one outcome the platform does not have.</summary>
public enum OutcomeKind
{
    /// <summary>Every step applied, every post-check matched.</summary>
    Complete,

    /// <summary>Some steps applied and some did not. A legal, resumable state, not an error.</summary>
    Partial,

    /// <summary>Refused before any external effect: a plan that could not be validated.</summary>
    Refused,

    /// <summary>Neither finishable nor undoable. The platform states this plainly with the exact
    /// list of affected targets rather than guessing.</summary>
    Wedged
}

/// <summary>The result of applying a plan.</summary>
/// <param name="Kind">Which of the four outcomes this is.</param>
/// <param name="Applied">Steps that completed and were journalled as such.</param>
/// <param name="Skipped">Steps already satisfied, so not executed. Idempotence made visible.</param>
/// <param name="Failed">Steps that failed, each with its attributable reason.</param>
public sealed record ApplyOutcome(
    OutcomeKind Kind,
    IReadOnlyList<StepId> Applied,
    IReadOnlyList<StepId> Skipped,
    IReadOnlyList<(StepId Step, Diagnostic Reason)> Failed);
