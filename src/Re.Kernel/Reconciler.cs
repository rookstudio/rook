using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Durability and execution bounds for one reconciliation barrier.</summary>
/// <param name="Steps">Steps per barrier; 128 is the measured durability default.</param>
/// <param name="MaxConcurrency">Most effects allowed in flight within one barrier.</param>
public readonly record struct BarrierPolicy(int Steps, int MaxConcurrency = 4)
{
    /// <summary>The measured durability default with conservative bounded concurrency.</summary>
    public static BarrierPolicy Default => new(128, 4);
}

/// <summary>Drives a plan to the world: journalled before acting, granted exactly what it declared, and verified against what it promised — a post-check mismatch fails a step even when its executor reported success.</summary>
public sealed class Reconciler
{
    // ASCII unit separator: keys are built from opaque strings, so a printable delimiter could make
    // two different steps hash alike.
    private const char Separator = (char)0x1F;

    private readonly IJournal _journal;
    private readonly IWorldObserver _observer;
    private readonly IStepExecutor _executor;
    private readonly ICapabilityBroker _broker;
    private readonly BarrierPolicy _barrier;
    private readonly AdaptiveBarrierPolicy? _adaptive;

    /// <summary>Creates a reconciler over the given machinery.</summary>
    public Reconciler(
        IJournal journal,
        IWorldObserver observer,
        IStepExecutor executor,
        ICapabilityBroker broker,
        BarrierPolicy? barrier = null,
        AdaptiveBarrierPolicy? adaptive = null)
    {
        _journal = journal;
        _observer = observer;
        _executor = executor;
        _broker = broker;
        _barrier = barrier ?? BarrierPolicy.Default;
        _adaptive = adaptive;
        ArgumentOutOfRangeException.ThrowIfLessThan(_barrier.Steps, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(_barrier.MaxConcurrency, 1);
    }

    /// <summary>Applies <paramref name="plan"/>, barrier by barrier; a step with no promised fingerprint for a target is unverifiable, not successful.</summary>
    /// <param name="operation">The operation id every journal row of this apply is attributed to.</param>
    /// <param name="plan">The steps to apply, in order.</param>
    /// <param name="expected">Each step's promised fingerprints, by step.</param>
    /// <param name="ct">Cancels claiming further steps; completed effects still close.</param>
    /// <param name="progress">An optional sink told each time a step settles, so a caller can drive a
    /// live view without the kernel knowing what a surface is. Its reports never affect the
    /// outcome.</param>
    public async Task<ApplyOutcome> ApplyAsync(
        OperationId operation,
        IReadOnlyList<StepEnvelope> plan,
        IReadOnlyDictionary<StepId, IReadOnlyDictionary<string, string>> expected,
        CancellationToken ct,
        IProgress<ReconcileProgress>? progress = null)
    {
        var applied = new List<StepId>();
        var skipped = new List<StepId>();
        var failed = new List<(StepId, Diagnostic)>();
        var failedSteps = new List<StepEnvelope>();
        var reachedEffects = false;
        var tracker = progress is null ? null : new ProgressTracker(plan, progress);

        for (var offset = 0; offset < plan.Count; offset += _barrier.Steps)
        {
            var window = plan.Skip(offset).Take(_barrier.Steps).ToList();

            // Skipped before its intent is journalled, so a no-op leaves no trace in the journal.
            var todo = new List<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)>();
            foreach (var step in window)
            {
                if (failedSteps.Any(prior => Conflicts(prior, step)))
                {
                    failed.Add((step.Id, DependencyFailed()));
                    failedSteps.Add(step);
                    tracker?.Settle(step);
                    continue;
                }
                if (_broker.Validate(step) is { } refusal)
                {
                    failed.Add((step.Id, refusal));
                    failedSteps.Add(step);
                    tracker?.Settle(step);
                    continue;
                }
                var promise = expected.TryGetValue(step.Id, out var p)
                    ? p
                    : new Dictionary<string, string>();
                if (ProjectionObservation.Validate(step, promise) is { } invalidPromise)
                {
                    failed.Add((step.Id, invalidPromise));
                    failedSteps.Add(step);
                    tracker?.Settle(step);
                    continue;
                }
                // A pending predecessor may change what is true now; only independent promises
                // can be skipped before the barrier runs.
                bool satisfied;
                try
                {
                    satisfied = !todo.Any(prior => Conflicts(prior.Step, step))
                        && await SatisfiedAsync(step, promise, ct);
                }
                catch (CapabilityRefusedException refused)
                {
                    // Observing the target can reveal what validation could not — a symbolic link
                    // that resolves outside the realm, say. That is still a refusal before any
                    // effect, so it is reported rather than thrown at the caller.
                    failed.Add((step.Id, refused.Diagnostic));
                    failedSteps.Add(step);
                    tracker?.Settle(step);
                    continue;
                }

                if (satisfied)
                {
                    skipped.Add(step.Id);
                    tracker?.Settle(step);
                }
                else
                    todo.Add((step, promise));
            }

            if (todo.Count == 0)
                continue;

            // The barrier's intentions become durable in one commit, before any of its effects.
            await _journal.WriteIntentsAsync(operation, todo, ct);

            var results = await ExecuteBarrierAsync(todo, ct, tracker);
            reachedEffects |= results.Any(result => result.ReachedEffect);
            foreach (var result in results.Where(result => result.Failure is not null))
            {
                failed.Add((result.Step.Id, result.Failure!));
                failedSteps.Add(result.Step);
            }

            var done = results
                .Where(result => result.Completed)
                .Select(result => (result.Step, result.Expected))
                .ToList();
            if (done.Count > 0)
            {
                // Cancellation must not strand a completed effect between its post-check and outcome.
                // Once an intent exists, closing completed work is cleanup rather than new work.
                await _journal.WriteOutcomesAsync(
                    operation,
                    done,
                    ct.IsCancellationRequested ? CancellationToken.None : ct);
                applied.AddRange(done.Select(item => item.Step.Id));
            }

            if (ct.IsCancellationRequested)
            {
                foreach (var unissued in plan.Skip(offset + window.Count))
                    failed.Add((unissued.Id, new Diagnostic("operation.cancelled", null, null, null)));
                break;
            }
        }

        // Refused means "before any external effect": a run that placed bytes and then failed a
        // post-check is Partial, and skipped steps alongside failures are Partial too.
        var kind = failed.Count == 0
            ? OutcomeKind.Complete
            : applied.Count > 0 || skipped.Count > 0 || reachedEffects
                ? OutcomeKind.Partial
                : OutcomeKind.Refused;

        return new ApplyOutcome(kind, applied, skipped, failed);
    }

    private async Task<IReadOnlyList<StepExecution>> ExecuteBarrierAsync(
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> todo,
        CancellationToken ct,
        ProgressTracker? tracker)
    {
        var results = new StepExecution?[todo.Count];
        var dependencies = Dependencies(todo);
        var completed = Enumerable.Range(0, todo.Count)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var next = 0;
        var gate = new object();

        async Task WorkerAsync()
        {
            while (true)
            {
                int index;
                lock (gate)
                {
                    if (ct.IsCancellationRequested || next == todo.Count)
                        return;
                    index = next++;
                }

                try
                {
                    await Task.WhenAll(dependencies[index].Select(item => completed[item].Task))
                        .ConfigureAwait(false);
                    var (step, promise) = todo[index];
                    if (ct.IsCancellationRequested)
                    {
                        results[index] = new StepExecution(
                            step, promise, Completed: false, ReachedEffect: false,
                            new Diagnostic("operation.cancelled", null, null, null));
                    }
                    else if (dependencies[index].Any(item => results[item]?.Completed != true))
                    {
                        results[index] = new StepExecution(
                            step, promise, Completed: false, ReachedEffect: false, DependencyFailed());
                    }
                    else
                    {
                        var started = Stopwatch.GetTimestamp();
                        results[index] = await ExecuteStepAsync(step, promise, ct).ConfigureAwait(false);
                        _adaptive?.Observe(AdaptiveBarrierPolicy.Measure(started));
                    }

                    // The step reached a disposition; a settle report drives the caller's view and
                    // never touches the barrier's own bookkeeping.
                    tracker?.Settle(todo[index].Step);
                }
                finally
                {
                    completed[index].TrySetResult();
                }
            }
        }

        var target = Math.Clamp(
            _adaptive?.Target ?? _barrier.MaxConcurrency,
            1,
            _barrier.MaxConcurrency);
        var workers = Enumerable.Range(0, Math.Min(target, todo.Count))
            .Select(_ => WorkerAsync())
            .ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);

        // Every durable intent receives a result in this apply outcome even when cancellation stopped
        // issuance. Unissued steps stay open in the journal for ordinary recovery/retry.
        for (var index = 0; index < todo.Count; index++)
        {
            if (results[index] is not null)
                continue;
            var (step, promise) = todo[index];
            results[index] = new StepExecution(
                step, promise, Completed: false, ReachedEffect: false,
                new Diagnostic("operation.cancelled", null, null, null));
        }

        return results.Select(result => result!).ToArray();
    }

    private static IReadOnlyList<int>[] Dependencies(
        IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> todo)
    {
        var dependencies = new IReadOnlyList<int>[todo.Count];
        for (var index = 0; index < todo.Count; index++)
        {
            dependencies[index] = Enumerable.Range(0, index)
                .Where(prior => Conflicts(todo[prior].Step, todo[index].Step))
                .ToArray();
        }
        return dependencies;
    }

    private static bool Conflicts(StepEnvelope earlier, StepEnvelope later) =>
        string.Equals(
            earlier.Root ?? KernelRealmRoot.DefaultId,
            later.Root ?? KernelRealmRoot.DefaultId,
            StringComparison.Ordinal)
        && earlier.Effects.Any(left => later.Effects.Any(right =>
            string.Equals(Family(left.Kind), Family(right.Kind), StringComparison.Ordinal)
            && (left.Write || right.Write)
            && (CapabilityBroker.Covers(left.Target, right.Target)
                || CapabilityBroker.Covers(right.Target, left.Target))));

    /// <summary>A delete mutates the filesystem a write does, so both belong to one conflict
    /// family; two different roots are two different worlds and never conflict.</summary>
    private static string Family(string kind) =>
        EffectKinds.IsDeleteKind(kind) ? EffectKinds.FileSystem : kind;

    private static Diagnostic DependencyFailed() => new(
        "step.dependency-failed", null, null,
        "an earlier step touching the same area did not complete successfully");

    private async Task<StepExecution> ExecuteStepAsync(
        StepEnvelope step,
        IReadOnlyDictionary<string, string> promise,
        CancellationToken ct)
    {
        ICapability? capability = null;
        var reachedEffect = false;
        try
        {
            // Once a worker claims a durable intent it finishes that step. Cancellation only stops
            // claiming more intents; otherwise a completed effect could be abandoned before its
            // post-check and outcome write.
            capability = await _broker.IssueAsync(step, CancellationToken.None).ConfigureAwait(false);
            // An executor may mutate and then throw; after entering it, a refusal cannot claim
            // that the world was untouched.
            reachedEffect = true;
            await _executor.ExecuteAsync(
                step, capability, promise, CancellationToken.None).ConfigureAwait(false);

            var mismatch = await FirstMismatchAsync(
                step, promise, CancellationToken.None).ConfigureAwait(false);
            return mismatch is null
                ? new StepExecution(step, promise, Completed: true, reachedEffect, Failure: null)
                : new StepExecution(
                    step, promise, Completed: false, reachedEffect,
                    new Diagnostic("step.postcheck", null, null, mismatch));
        }
        catch (OperationCanceledException)
        {
            return new StepExecution(
                step, promise, Completed: false, reachedEffect,
                new Diagnostic("operation.cancelled", null, null, null));
        }
        catch (CapabilityRefusedException refused)
        {
            // A capability refusal is raised before the world is touched - the broker declines a
            // grant, or an executor rejects its inputs while still staging in private. It therefore
            // reports no external effect even though the executor was entered, which is what keeps a
            // rejected projection Refused rather than Partial.
            return new StepExecution(step, promise, Completed: false, ReachedEffect: false, refused.Diagnostic);
        }
        catch (Exception ex)
        {
            return new StepExecution(
                step, promise, Completed: false, reachedEffect,
                new Diagnostic("step.failed", null, null, ex.Message));
        }
        finally
        {
            capability?.Dispose();
        }
    }

    private sealed record StepExecution(
        StepEnvelope Step,
        IReadOnlyDictionary<string, string> Expected,
        bool Completed,
        bool ReachedEffect,
        Diagnostic? Failure);

    /// <summary>Accumulates settled steps and their declared bytes and hands each running total to a
    /// caller-supplied sink. Workers settle concurrently, so the counters advance under a lock; the
    /// sink is called outside it so a slow observer never serializes the barrier.</summary>
    private sealed class ProgressTracker
    {
        private readonly object _gate = new();
        private readonly IProgress<ReconcileProgress> _sink;
        private readonly long _totalSteps;
        private readonly long _totalBytes;
        private long _completedSteps;
        private long _completedBytes;

        public ProgressTracker(IReadOnlyList<StepEnvelope> plan, IProgress<ReconcileProgress> sink)
        {
            _sink = sink;
            _totalSteps = plan.Count;
            _totalBytes = plan.Sum(step => (long)step.Body.Bytes.Length);
        }

        public void Settle(StepEnvelope step)
        {
            ReconcileProgress snapshot;
            lock (_gate)
            {
                _completedSteps++;
                _completedBytes += step.Body.Bytes.Length;
                snapshot = new ReconcileProgress(
                    _completedSteps, _totalSteps, _completedBytes, _totalBytes, step.Id.Value);
            }
            _sink.Report(snapshot);
        }
    }

    /// <summary>What is not yet true of <paramref name="plan"/>: one reason per step the world does
    /// not already satisfy, in plan order. An empty list means every promise already holds.
    ///
    /// <para>The same check the apply path uses to decide a step can be skipped, offered on its own
    /// so a caller can ask "is this in place?" without applying anything. It observes and nothing
    /// else - no consent, no journal row, no byte - which is what lets a command refuse before it
    /// proposes something irreversible. Asking it rather than inventing a second notion of
    /// "installed" is the point: the two could not then disagree.</para></summary>
    /// <param name="plan">The steps to check, exactly as <see cref="ApplyAsync"/> takes them.</param>
    /// <param name="expected">Each step's promised fingerprints, by step.</param>
    /// <param name="ct">Cancels the observation.</param>
    public async Task<IReadOnlyList<string>> UnsatisfiedAsync(
        IReadOnlyList<StepEnvelope> plan,
        IReadOnlyDictionary<StepId, IReadOnlyDictionary<string, string>> expected,
        CancellationToken ct)
    {
        var reasons = new List<string>();
        foreach (var step in plan)
        {
            var promised = expected.TryGetValue(step.Id, out var found)
                ? found
                : new Dictionary<string, string>();

            ct.ThrowIfCancellationRequested();
            // Installed-state inspection has no external reads. Local sources and managed targets
            // still need their declared authority; a recipe cannot smuggle reads into observation.
            var observed = step with
            {
                Effects = step.Effects.Where(effect => effect.Write || effect.Kind == "fs").ToArray(),
            };
            var refusal = _broker.Validate(observed) ?? ProjectionObservation.Validate(step, promised);
            string? reason;
            if (refusal is not null)
            {
                reason = refusal.JournalRef ?? refusal.Code;
            }
            else if (promised.Count == 0 && !step.Effects.Any(EffectKinds.IsDelete))
            {
                reason = "promises nothing, so nothing about it can be shown to be in place";
            }
            else
            {
                try
                {
                    reason = await FirstMismatchAsync(step, promised, ct);
                }
                catch (CapabilityRefusedException refused)
                {
                    // Observation itself can be refused — an escaping symbolic link, say. That is
                    // the reason the step is not in place, so it is reported like any other.
                    reason = refused.Diagnostic.JournalRef ?? refused.Diagnostic.Code;
                }
            }

            if (reason is not null)
                reasons.Add($"{step.Id.Value}: {reason}");
        }

        return reasons;
    }

    private async Task<bool> SatisfiedAsync(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected, CancellationToken ct)
    {
        if (expected.Count == 0 && !step.Effects.Any(EffectKinds.IsDelete))
            return false; // nothing promised: never assume it is already done
        return await FirstMismatchAsync(step, expected, ct) is null;
    }

    private async Task<string?> FirstMismatchAsync(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected, CancellationToken ct)
    {
        foreach (var effect in step.Effects.Where(e => e.Write))
        {
            // A delete promises absence rather than bytes, so its post-check is presence: a target
            // that is gone is satisfied, and one still there is a mismatch to retry idempotently.
            if (EffectKinds.IsDelete(effect))
            {
                if (await _observer.ExistsAsync(step.Root, effect, ct))
                    return $"'{effect.Target}' is still present; the step deletes it";
                continue;
            }

            if (!expected.TryGetValue(effect.Target, out var promised))
                return $"no promised fingerprint for '{effect.Target}'";

            var actual = await _observer.ObserveAsync(
                step.Root, effect, new Fingerprint(promised), ct);
            if (actual is null)
                return $"nothing at '{effect.Target}'";
            if (actual.Value.Value != promised)
                return $"'{effect.Target}' is {actual.Value.Value}, expected {promised}";
        }

        return null;
    }

    /// <summary>The idempotency key, derived from what a step does, touches and promises; two steps with the same key are the same step, so replay cannot double-apply.</summary>
    public static string IdempotencyKey(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected)
    {
        var material = new StringBuilder();
        material.Append(step.Root ?? KernelRealmRoot.DefaultId).Append(Separator);
        material.Append(step.Body.SchemaId).Append(Separator);
        material.Append(Convert.ToHexString(step.Body.Bytes.Span)).Append(Separator);
        foreach (var effect in step.Effects
            .OrderBy(e => e.Kind, StringComparer.Ordinal)
            .ThenBy(e => e.Target, StringComparer.Ordinal)
            .ThenBy(e => e.Write)
            .ThenBy(e => e.ExactBytes))
        {
            material.Append(effect.Kind).Append(':').Append(effect.Target).Append(':')
                .Append(effect.Write ? '1' : '0').Append(':')
                .Append(effect.ExactBytes?.ToString(CultureInfo.InvariantCulture) ?? "unbounded")
                .Append(Separator);
        }
        foreach (var (target, fingerprint) in expected.OrderBy(p => p.Key, StringComparer.Ordinal))
            material.Append(target).Append('=').Append(fingerprint).Append(Separator);

        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(material.ToString())))[..32];
    }
}
