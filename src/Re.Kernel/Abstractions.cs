using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Opaque fingerprint of an effect's target; compared, never interpreted. Null means nothing is there.</summary>
/// <param name="Value">Opaque fingerprint, e.g. a content hash or revision token.</param>
public readonly record struct Fingerprint(string Value);

/// <summary>Reports what is at an effect's target as something comparable; how is the observer's business.</summary>
public interface IWorldObserver
{
    /// <summary>Fingerprints <paramref name="effect"/>'s target, or null when nothing is there.</summary>
    /// <param name="effect">The effect whose target to look at.</param>
    /// <param name="promised">What the step promised for this target, so the observer answers in
    /// the same currency; comparing a digest against one taken with another algorithm would report
    /// corruption where there is none. Null when nothing was promised.</param>
    /// <param name="ct">Cancellation.</param>
    Task<Fingerprint?> ObserveAsync(Effect effect, Fingerprint? promised, CancellationToken ct);

    /// <summary>Fingerprints <paramref name="effect"/>'s target inside the realm named by
    /// <paramref name="root"/>, or null when nothing is there. A session with several declared
    /// roots overrides this so recovery and post-checks observe the same directory the effect will
    /// reach; the default forwards to the single-root overload, which is what a one-realm observer
    /// already does.</summary>
    /// <param name="root">Opaque root id, or null for the session's default root.</param>
    /// <param name="effect">The effect whose target to look at.</param>
    /// <param name="promised">What the step promised for this target, in the same currency.</param>
    /// <param name="ct">Cancellation.</param>
    Task<Fingerprint?> ObserveAsync(
        string? root, Effect effect, Fingerprint? promised, CancellationToken ct) =>
        ObserveAsync(effect, promised, ct);

    /// <summary>Whether anything at all — a file or a directory — is at
    /// <paramref name="effect"/>'s target inside <paramref name="root"/>. A fingerprint answers null
    /// for a directory, so a delete's post-check cannot be a fingerprint comparison.</summary>
    /// <param name="root">Opaque root id, or null for the session's default root.</param>
    /// <param name="effect">The effect whose target to look at.</param>
    /// <param name="ct">Cancellation.</param>
    async Task<bool> ExistsAsync(string? root, Effect effect, CancellationToken ct) =>
        await ObserveAsync(root, effect, promised: null, ct).ConfigureAwait(false) is not null;

    /// <summary>Whether a staged, uncommitted form for <paramref name="step"/> is present; distinguishes "never started" from "wrote but never committed" during recovery.</summary>
    Task<bool> HasStagedAsync(StepId step, CancellationToken ct);

    /// <summary>Discards a staged, uncommitted form. Called during recovery for case (b).</summary>
    Task DiscardStagedAsync(StepId step, CancellationToken ct);
}

/// <summary>Performs a step's effects: the only place the outside world changes, through a kernel-issued capability.</summary>
public interface IStepExecutor
{
    /// <summary>Executes <paramref name="step"/> using <paramref name="capability"/>; the payload is opaque to the kernel and the capability grants exactly the declared effects.</summary>
    /// <param name="step">What to do; its payload is the executor's business alone.</param>
    /// <param name="capability">The handle covering exactly the declared effects.</param>
    /// <param name="expected">What the plan promised for each target. An executor holds bytes in
    /// flight and is therefore the only place that can decline to publish the wrong ones, which is
    /// why it is told the promise rather than left to the post-check afterwards - by then the world
    /// already holds them. The reconciler checks the same promises again from the outside, so an
    /// executor that ignores this is caught, only later.</param>
    /// <param name="ct">Cancellation.</param>
    Task ExecuteAsync(
        StepEnvelope step,
        ICapability capability,
        IReadOnlyDictionary<string, string> expected,
        CancellationToken ct);
}

/// <summary>Issues capabilities; separate from the executor so the right to act and the acting are never the same object.</summary>
public interface ICapabilityBroker
{
    /// <summary>Why <paramref name="step"/> cannot receive a handle, or null when it can. This
    /// check has no outside effect, so an orchestrator can refuse before writing an intent.</summary>
    Diagnostic? Validate(StepEnvelope step);

    /// <summary>Issues a handle covering exactly <paramref name="step"/>'s declared effects; revoked when the step ends.</summary>
    Task<ICapability> IssueAsync(StepEnvelope step, CancellationToken ct);
}

/// <summary>How an operation ended; exactly one of these, always.</summary>
public enum OutcomeKind
{
    /// <summary>Every step applied, every post-check matched.</summary>
    Complete,

    /// <summary>Some steps applied and some did not. A legal, resumable state, not an error.</summary>
    Partial,

    /// <summary>Refused before any external effect: a plan that could not be validated.</summary>
    Refused,

    /// <summary>Neither finishable nor undoable; reported with the exact list of affected targets.</summary>
    Wedged
}

/// <summary>The result of applying a plan.</summary>
/// <param name="Kind">Which of the four outcomes this is.</param>
/// <param name="Applied">Steps that completed and were journalled as such.</param>
/// <param name="Skipped">Steps already satisfied, so not executed.</param>
/// <param name="Failed">Steps that failed, each with its reason.</param>
public sealed record ApplyOutcome(
    OutcomeKind Kind,
    IReadOnlyList<StepId> Applied,
    IReadOnlyList<StepId> Skipped,
    IReadOnlyList<(StepId Step, Diagnostic Reason)> Failed);

/// <summary>A live count of settled steps and their declared bytes while a plan is being applied; a
/// surface-neutral observation the kernel offers so a caller can drive a progress view. Reports may
/// arrive out of order across concurrent workers, so a consumer must keep the maximum it has seen
/// rather than assume monotonic delivery.</summary>
/// <param name="CompletedSteps">Steps that reached a disposition (applied, skipped, or failed).</param>
/// <param name="TotalSteps">Steps in the whole plan.</param>
/// <param name="CompletedBytes">Declared payload bytes of the settled steps.</param>
/// <param name="TotalBytes">Declared payload bytes of the whole plan.</param>
/// <param name="CurrentStep">The id of the step that just settled.</param>
public sealed record ReconcileProgress(
    long CompletedSteps,
    long TotalSteps,
    long CompletedBytes,
    long TotalBytes,
    string? CurrentStep);
