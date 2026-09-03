using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>What recovery concluded about one interrupted step. Four cases, all distinguishable from
/// evidence — there is no fifth case and no "probably fine" path, because a platform that guesses
/// about a half-applied step is worse than one that admits it cannot tell.</summary>
public enum RecoveryCase
{
    /// <summary>(a) Neither the promised world nor a staged form is present: the step never began.
    /// Safe to run again.</summary>
    NeverStarted,

    /// <summary>(b) A staged form exists but was never committed. Discard it and run again.</summary>
    StagedOrphan,

    /// <summary>(c) The world already matches what the step promised: it finished and died before
    /// recording that. Adopt it by writing the missing outcome.</summary>
    Adopted,

    /// <summary>(d) The world matches neither the state before nor the state after. Nothing can be
    /// concluded, so nothing is done: the subject is quarantined with the exact list of targets. This
    /// case exists so the platform can say "I broke this and may not fix it myself".</summary>
    Quarantined
}

/// <summary>What recovery did to one step.</summary>
/// <param name="Step">The interrupted step.</param>
/// <param name="Case">Which of the four cases it fell into.</param>
/// <param name="Targets">The effect targets involved — the precise list a human needs when the case
/// is <see cref="RecoveryCase.Quarantined"/>.</param>
public sealed record RecoveredStep(StepId Step, RecoveryCase Case, IReadOnlyList<string> Targets);

/// <summary>The result of a recovery pass.</summary>
/// <param name="Steps">Every interrupted step and its conclusion.</param>
public sealed record RecoveryReport(IReadOnlyList<RecoveredStep> Steps)
{
    /// <summary>Steps that must be re-run: they never started, or their staged form was discarded.</summary>
    public IReadOnlyList<StepId> Retryable => Steps
        .Where(s => s.Case is RecoveryCase.NeverStarted or RecoveryCase.StagedOrphan)
        .Select(s => s.Step)
        .ToList();

    /// <summary>Steps whose world could not be explained. Non-empty means a human must decide.</summary>
    public IReadOnlyList<RecoveredStep> Quarantined => Steps
        .Where(s => s.Case is RecoveryCase.Quarantined)
        .ToList();
}

/// <summary>Turns an interrupted journal back into a known state. Runs at startup, before anything
/// else touches the world: every intent without an outcome is classified from evidence and given
/// exactly one conclusion.
///
/// <para>Recovery is itself an ordinary operation — observable, cancellable, and journalled — not a
/// hidden fix-up that happens before the platform admits it is running.</para></summary>
public sealed class Recovery
{
    private readonly IJournal _journal;
    private readonly IWorldObserver _observer;

    /// <summary>Creates a recovery pass over a journal and an observer.</summary>
    /// <param name="journal">The journal holding interrupted intents.</param>
    /// <param name="observer">How the world is read and staged forms are discarded.</param>
    public Recovery(IJournal journal, IWorldObserver observer)
    {
        _journal = journal;
        _observer = observer;
    }

    /// <summary>Classifies and resolves every unclosed intent.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>What was concluded about each interrupted step.</returns>
    public async Task<RecoveryReport> RunAsync(CancellationToken ct)
    {
        var unclosed = await _journal.UnclosedAsync(ct);
        var results = new List<RecoveredStep>();

        foreach (var entry in unclosed)
        {
            var writes = entry.Effects.Where(e => e.Write).ToList();
            var targets = writes.Select(e => e.Target).ToList();

            var matchesPromise = writes.Count > 0;
            var anythingPresent = false;
            foreach (var effect in writes)
            {
                var actual = await _observer.ObserveAsync(effect, ct);
                if (actual is not null)
                    anythingPresent = true;
                if (!entry.Expected.TryGetValue(effect.Target, out var promised)
                    || actual is null
                    || actual.Value.Value != promised)
                    matchesPromise = false;
            }

            if (matchesPromise)
            {
                // (c) The step succeeded and died before saying so. Adopt: write the outcome it owed.
                await _journal.WriteOutcomesAsync(
                    entry.Operation,
                    new[]
                    {
                        (new StepEnvelope(
                                entry.Step, entry.Effects, Reversibility.Compensable,
                                Interruptible: true, new Payload("re.kernel/adopted@1", default)),
                            entry.Expected),
                    },
                    ct);
                results.Add(new RecoveredStep(entry.Step, RecoveryCase.Adopted, targets));
                continue;
            }

            if (await _observer.HasStagedAsync(entry.Step, ct))
            {
                // (b) It wrote but never committed. The staged form is by definition unreferenced, so
                // discarding it is safe and the step can simply run again.
                await _observer.DiscardStagedAsync(entry.Step, ct);
                results.Add(new RecoveredStep(entry.Step, RecoveryCase.StagedOrphan, targets));
                continue;
            }

            if (!anythingPresent)
            {
                // (a) Nothing anywhere: it never began.
                results.Add(new RecoveredStep(entry.Step, RecoveryCase.NeverStarted, targets));
                continue;
            }

            // (d) Something is there, but it is neither the promise nor nothing. No heuristic applies,
            // so none is used.
            results.Add(new RecoveredStep(entry.Step, RecoveryCase.Quarantined, targets));
        }

        return new RecoveryReport(results);
    }
}
