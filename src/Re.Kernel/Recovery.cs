using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>What recovery concluded about one interrupted step; all four cases are distinguishable from evidence, and there is no "probably fine" path.</summary>
public enum RecoveryCase
{
    /// <summary>(a) Neither the promised world nor a staged form is present: never began, safe to re-run.</summary>
    NeverStarted,

    /// <summary>(b) A staged form exists but was never committed. Discard it and run again.</summary>
    StagedOrphan,

    /// <summary>(c) The world matches the promise: adopt by writing the missing outcome.</summary>
    Adopted,

    /// <summary>(d) The world matches neither the before nor the after: quarantined with the exact targets, so the platform can say "I broke this and may not fix it myself".</summary>
    Quarantined,

    /// <summary>An irreversible outside effect may have happened before the process died. Its intent
    /// is closed without replay because repeating it would be a second effect, not recovery.</summary>
    Indeterminate
}

/// <summary>What recovery did to one step.</summary>
/// <param name="Step">The interrupted step.</param>
/// <param name="Case">Which of the four cases it fell into.</param>
/// <param name="Targets">The effect targets involved; the list a human needs when <see cref="RecoveryCase.Quarantined"/>.</param>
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

/// <summary>Turns an interrupted journal back into a known state, at startup before anything else touches the world; recovery is itself an ordinary, journalled operation, not a hidden fix-up.</summary>
public sealed class Recovery
{
    private readonly IJournal _journal;
    private readonly IWorldObserver _observer;

    /// <summary>Creates a recovery pass over a journal and an observer.</summary>
    public Recovery(IJournal journal, IWorldObserver observer)
    {
        _journal = journal;
        _observer = observer;
    }

    /// <summary>Classifies and resolves every unclosed intent.</summary>
    public async Task<RecoveryReport> RunAsync(CancellationToken ct)
    {
        var unclosed = await _journal.UnclosedAsync(ct);
        var results = new List<RecoveredStep>();

        foreach (var entry in unclosed)
        {
            var outsideWrites = entry.Effects
                .Where(effect => effect.Write && effect.Kind != "fs")
                .ToList();
            if (outsideWrites.Count > 0)
            {
                // A process may still be alive or may have died before the launcher. There is no
                // durable fingerprint that can distinguish those worlds, and replay could start a
                // second copy. Close the intent with an honest, typed unknown instead.
                await _journal.WriteOutcomesAsync(
                    entry.Operation,
                    new[]
                    {
                        (new StepEnvelope(
                                entry.Step, entry.Effects, Reversibility.Irreversible,
                                Interruptible: false,
                                new Payload("re.kernel/indeterminate@1", default)),
                            entry.Expected),
                    },
                    ct);
                results.Add(new RecoveredStep(
                    entry.Step,
                    RecoveryCase.Indeterminate,
                    outsideWrites.Select(effect => effect.Target).ToList()));
                continue;
            }

            var writes = entry.Effects.Where(e => e.Write).ToList();
            var targets = writes.Select(e => e.Target).ToList();

            var matchesPromise = writes.Count > 0;
            var anythingPresent = false;
            var unreadable = false;
            foreach (var effect in writes)
            {
                var promised = entry.Expected.TryGetValue(effect.Target, out var p)
                    ? new Fingerprint(p)
                    : (Fingerprint?)null;

                Fingerprint? actual;
                try
                {
                    actual = await _observer.ObserveAsync(effect, promised, ct);
                }
                catch (CapabilityRefusedException)
                {
                    // A promise this build cannot verify - an older journal naming an algorithm that
                    // is gone, say. Unexplainable is a quarantine, never an assumption.
                    unreadable = true;
                    break;
                }

                if (actual is not null)
                    anythingPresent = true;
                if (promised is null || actual is null || actual.Value.Value != promised.Value.Value)
                    matchesPromise = false;
            }

            if (unreadable)
            {
                results.Add(new RecoveredStep(entry.Step, RecoveryCase.Quarantined, targets));
                continue;
            }

            if (matchesPromise)
            {
                // (c) Finished and died before saying so: adopt.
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
                // (b) Wrote but never committed; the staged form is unreferenced, so discard and re-run.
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

            // (d) Neither the promise nor nothing: no heuristic applies, so none is used.
            results.Add(new RecoveredStep(entry.Step, RecoveryCase.Quarantined, targets));
        }

        return new RecoveryReport(results);
    }
}
