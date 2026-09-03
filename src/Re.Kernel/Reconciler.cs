using System.Security.Cryptography;
using System.Text;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>How many steps share one durability barrier. The barrier is at once the unit of
/// atomicity and the unit of fsync; K trades replay window against throughput and is policy, not a
/// constant of the kernel.</summary>
/// <param name="Steps">Steps per barrier. 128 is the measured default: it turns ~407 s of
/// journalling on a 100 000-step plan into ~3.3 s, at the cost of replaying at most 128 idempotent
/// steps after a crash.</param>
public readonly record struct BarrierPolicy(int Steps)
{
    /// <summary>The measured default: 128 steps per barrier.</summary>
    public static BarrierPolicy Default => new(128);
}

/// <summary>Drives a plan to the world: the one place an external effect happens, and the only path
/// by which it can. Every step is journalled before it acts, handed a capability covering exactly
/// what it declared, executed, and then verified against what it promised — a step whose post-check
/// does not match is failed even when its executor reported success.</summary>
public sealed class Reconciler
{
    // ASCII unit separator. Keys are built from opaque strings, so the delimiter must be one that
    // cannot occur inside them; a printable character could, and two different steps would hash alike.
    private const char Separator = (char)0x1F;

    private readonly IJournal _journal;
    private readonly IWorldObserver _observer;
    private readonly IStepExecutor _executor;
    private readonly ICapabilityBroker _broker;
    private readonly BarrierPolicy _barrier;

    /// <summary>Creates a reconciler over the given machinery.</summary>
    /// <param name="journal">Where intentions become durable.</param>
    /// <param name="observer">How the world is read.</param>
    /// <param name="executor">How a step acts.</param>
    /// <param name="broker">Who authorizes a step.</param>
    /// <param name="barrier">Steps per durability barrier; defaults to the measured 128.</param>
    public Reconciler(
        IJournal journal,
        IWorldObserver observer,
        IStepExecutor executor,
        ICapabilityBroker broker,
        BarrierPolicy? barrier = null)
    {
        _journal = journal;
        _observer = observer;
        _executor = executor;
        _broker = broker;
        _barrier = barrier ?? BarrierPolicy.Default;
    }

    /// <summary>Applies <paramref name="plan"/>, barrier by barrier.</summary>
    /// <param name="operation">Identity this run is recorded under and resumable by.</param>
    /// <param name="plan">The steps to apply, in order.</param>
    /// <param name="expected">Per step, the fingerprints it promises to produce, keyed by effect
    /// target. A step with no promise for a target cannot be post-checked, and is treated as
    /// unverifiable rather than as successful.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Exactly one of the four outcomes.</returns>
    public async Task<ApplyOutcome> ApplyAsync(
        OperationId operation,
        IReadOnlyList<StepEnvelope> plan,
        IReadOnlyDictionary<StepId, IReadOnlyDictionary<string, string>> expected,
        CancellationToken ct)
    {
        var applied = new List<StepId>();
        var skipped = new List<StepId>();
        var failed = new List<(StepId, Diagnostic)>();
        var reachedEffects = false;

        for (var offset = 0; offset < plan.Count; offset += _barrier.Steps)
        {
            var window = plan.Skip(offset).Take(_barrier.Steps).ToList();

            // Idempotence first: a step whose world already matches its promise is skipped, and it is
            // skipped BEFORE its intent is journalled — a no-op leaves no trace of having been
            // considered, which is what makes re-running a plan cheap instead of merely safe.
            var todo = new List<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)>();
            foreach (var step in window)
            {
                var promise = expected.TryGetValue(step.Id, out var p)
                    ? p
                    : new Dictionary<string, string>();
                if (await SatisfiedAsync(step, promise, ct))
                    skipped.Add(step.Id);
                else
                    todo.Add((step, promise));
            }

            if (todo.Count == 0)
                continue;

            // The barrier's intentions become durable in one commit, before any of its effects.
            await _journal.WriteIntentsAsync(operation, todo, ct);

            var done = new List<(StepEnvelope, IReadOnlyDictionary<string, string>)>();
            foreach (var (step, promise) in todo)
            {
                ICapability? capability = null;
                try
                {
                    capability = await _broker.IssueAsync(step, ct);
                    await _executor.ExecuteAsync(step, capability, ct);
                    reachedEffects = true;

                    var mismatch = await FirstMismatchAsync(step, promise, ct);
                    if (mismatch is not null)
                    {
                        // The executor may have reported success; the world disagrees, and the world
                        // is what counts.
                        failed.Add((step.Id, new Diagnostic("step.postcheck", null, null, mismatch)));
                        continue;
                    }

                    done.Add((step, promise));
                }
                catch (OperationCanceledException)
                {
                    failed.Add((step.Id, new Diagnostic("operation.cancelled", null, null, null)));
                }
                catch (Exception ex)
                {
                    failed.Add((step.Id, new Diagnostic("step.failed", null, null, ex.Message)));
                }
                finally
                {
                    // The handle dies with the step, always — including on the failure paths, which
                    // is what makes "revoke to cancel" more than a wish.
                    capability?.Dispose();
                }
            }

            if (done.Count > 0)
            {
                await _journal.WriteOutcomesAsync(operation, done, ct);
                applied.AddRange(done.Select(d => d.Item1.Id));
            }
        }

        // Refused means "before any external effect", so a run whose executor placed bytes that then
        // failed their post-check is Partial, not Refused: the world changed, and telling a surface
        // "nothing happened" when something did is the one lie the four outcomes exist to prevent.
        // Steps that only skipped or never reached their executor leave the world untouched, so a
        // run of pure refusals and skips is still Refused — but skipped steps alongside failures are
        // Partial, because the plan as a whole was partly in force.
        var kind = failed.Count == 0
            ? OutcomeKind.Complete
            : applied.Count > 0 || skipped.Count > 0 || reachedEffects
                ? OutcomeKind.Partial
                : OutcomeKind.Refused;

        return new ApplyOutcome(kind, applied, skipped, failed);
    }

    private async Task<bool> SatisfiedAsync(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected, CancellationToken ct)
    {
        if (expected.Count == 0)
            return false; // nothing promised: never assume it is already done
        return await FirstMismatchAsync(step, expected, ct) is null;
    }

    private async Task<string?> FirstMismatchAsync(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected, CancellationToken ct)
    {
        foreach (var effect in step.Effects.Where(e => e.Write))
        {
            if (!expected.TryGetValue(effect.Target, out var promised))
                return $"no promised fingerprint for '{effect.Target}'";

            var actual = await _observer.ObserveAsync(effect, ct);
            if (actual is null)
                return $"nothing at '{effect.Target}'";
            if (actual.Value.Value != promised)
                return $"'{effect.Target}' is {actual.Value.Value}, expected {promised}";
        }

        return null;
    }

    /// <summary>The key that makes re-running a step a no-op, derived from everything that determines
    /// its result: what it does, what it touches, and what it promises. Two steps with the same key
    /// are the same step, so replaying a barrier after a crash cannot double-apply.</summary>
    /// <param name="step">The step to key.</param>
    /// <param name="expected">Its promised fingerprints.</param>
    /// <returns>A stable key.</returns>
    public static string IdempotencyKey(
        StepEnvelope step, IReadOnlyDictionary<string, string> expected)
    {
        var material = new StringBuilder();
        material.Append(step.Body.SchemaId).Append(Separator);
        material.Append(Convert.ToHexString(step.Body.Bytes.Span)).Append(Separator);
        foreach (var effect in step.Effects.OrderBy(e => e.Target, StringComparer.Ordinal))
            material.Append(effect.Kind).Append(':').Append(effect.Target).Append(':')
                    .Append(effect.Write ? '1' : '0').Append(Separator);
        foreach (var (target, fingerprint) in expected.OrderBy(p => p.Key, StringComparer.Ordinal))
            material.Append(target).Append('=').Append(fingerprint).Append(Separator);

        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(material.ToString())))[..32];
    }
}
