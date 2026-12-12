namespace Re.Application.Operations;

/// <summary>The startup pass a restarted daemon runs before it serves: whatever the ledger still
/// holds in flight is exactly what the previous daemon never finished, so each such operation is
/// closed honestly as <see cref="OperationStatus.RecoveryRequired"/> and seeded back into the host
/// that owns it — the kernel operation host or the command session host — where it lists and
/// attaches with one final snapshot naming the interruption. It runs the kernel's effect-level
/// recovery once — that is what actually reconciles the interrupted effects — and folds its summary
/// into the snapshot each interrupted operation carries. It never re-runs the work: resuming a
/// reconcile from its middle is a separate concern the kernel does not model.</summary>
public static class DaemonRecovery
{
    /// <summary>Closes out every operation a crash interrupted. Loads the in-flight set; if it is
    /// empty nothing ran, so recovery is skipped entirely. Otherwise <paramref name="recover"/> runs
    /// once to reconcile the interrupted effects, and each entry is removed from the ledger and seeded
    /// into <paramref name="host"/> as a terminal <see cref="OperationStatus.RecoveryRequired"/>
    /// snapshot. A ledger or recover failure never sinks the daemon start — the worst case is one
    /// redundant pass next time.</summary>
    public static Task RunAsync(
        IOperationLedger ledger,
        OperationSessionHost host,
        Func<CancellationToken, Task<string?>> recover,
        CancellationToken ct) =>
        RunAsync(ledger, host, recover, ct, commands: null);

    /// <summary>The daemon's recovery pass, also seeding command rows into the command session host
    /// that owns them so an acknowledged-but-unfinished session still lists and attaches instead of
    /// disappearing. Internal: the daemon composition root is a friend of this assembly.</summary>
    internal static async Task RunAsync(
        IOperationLedger ledger,
        OperationSessionHost host,
        Func<CancellationToken, Task<string?>> recover,
        CancellationToken ct,
        CommandSessionHost? commands)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(recover);

        IReadOnlyList<OperationLedgerEntry> inflight;
        try
        {
            inflight = await ledger.LoadInflightAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return;
        }

        if (inflight.Count == 0)
            return;

        string? summary = null;
        try
        {
            summary = await recover(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Effect-level recovery failing still leaves the operations honestly surfaced below; the
            // person sees them needing attention rather than the daemon silently forgetting them.
        }

        var note = summary is { Length: > 0 }
            ? $"interrupted by a daemon restart — {summary}"
            : "interrupted by a daemon restart";

        foreach (var entry in inflight)
        {
            try
            {
                await ledger.RecordEndedAsync(entry.OperationId, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A row that will not delete costs one more recovery pass next start, never
                // correctness; the seed below is idempotent under the host's live-submit-wins rule.
            }

            if (entry.Kind == OperationKind.Command && commands is not null)
            {
                commands.Seed(new CommandSessionSnapshot(
                    entry.OperationId,
                    entry.Title,
                    OperationStatus.RecoveryRequired,
                    Fraction: 0,
                    Stage: note,
                    entry.StartedAt,
                    CompletedAt: DateTimeOffset.UtcNow));
                continue;
            }

            host.Seed(new OperationSessionSnapshot(
                entry.OperationId,
                entry.Title,
                OperationStatus.RecoveryRequired,
                Fraction: 0,
                Stage: note,
                entry.StartedAt,
                CompletedAt: DateTimeOffset.UtcNow));
        }
    }
}
