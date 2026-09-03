using System.Security.Cryptography;
using System.Text;
using Re.Kernel;
using Re.Kernel.Contracts;

namespace Re.Kernel.CrashHarness;

/// <summary>A real reconcile run in its own process, so a test can SIGKILL it at an arbitrary instant
/// and then check that the platform's own recovery brings the world to a known state. Nothing here is
/// a mock: the journal is SQLite in WAL mode, the effects are files, and the crash is a real
/// <c>kill -9</c> delivered from outside.
///
/// <para>Usage: <c>CrashHarness &lt;root&gt; &lt;stepCount&gt; &lt;barrier&gt;</c>. Prints one line
/// per event so the parent can see progress, and exits 0 having converged.</para></summary>
public static class Program
{
    /// <summary>Runs recovery, then reconciles the plan, printing progress as it goes.</summary>
    /// <param name="args">root directory, step count, barrier size.</param>
    /// <returns>0 on convergence.</returns>
    public static async Task<int> Main(string[] args)
    {
        var root = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "re-crash");
        var count = args.Length > 1 ? int.Parse(args[1]) : 60;
        var barrier = args.Length > 2 ? int.Parse(args[2]) : 8;

        var world = Path.Combine(root, "world");
        var staged = Path.Combine(root, "staged");
        Directory.CreateDirectory(world);
        Directory.CreateDirectory(staged);

        await using var journal = new SqliteJournal(Path.Combine(root, "journal.db"));
        var observer = new FileObserver(world, staged);

        // Recovery FIRST, before anything touches the world — an interrupted run is the normal case,
        // not the exceptional one.
        var report = await new Recovery(journal, observer).RunAsync(CancellationToken.None);
        if (report.Steps.Count > 0)
        {
            Console.WriteLine($"RECOVER {string.Join(",", report.Steps.Select(s => $"{s.Step.Value}:{s.Case}"))}");
            if (report.Quarantined.Count > 0)
            {
                Console.WriteLine($"QUARANTINE {report.Quarantined.Count}");
                return 2;
            }
        }

        var plan = new List<StepEnvelope>();
        var expected = new Dictionary<StepId, IReadOnlyDictionary<string, string>>();
        for (var i = 0; i < count; i++)
        {
            var id = new StepId($"step-{i:D4}");
            var target = $"f{i:D4}.txt";
            var content = Encoding.UTF8.GetBytes($"content-{i}");
            plan.Add(new StepEnvelope(
                id,
                new[] { new Effect("fs", target, Write: true) },
                Reversibility.Compensable,
                Interruptible: true,
                new Payload("harness/write@1", content)));
            expected[id] = new Dictionary<string, string> { [target] = FileObserver.Digest(content) };
        }

        var reconciler = new Reconciler(
            journal, observer, new FileExecutor(world, staged), new PermissiveBroker(),
            new BarrierPolicy(barrier));

        var outcome = await reconciler.ApplyAsync(
            new OperationId("harness-op"), plan, expected, CancellationToken.None);

        Console.WriteLine($"OUTCOME {outcome.Kind} applied={outcome.Applied.Count} " +
                          $"skipped={outcome.Skipped.Count} failed={outcome.Failed.Count}");
        Console.WriteLine("DONE");
        return outcome.Kind is OutcomeKind.Complete ? 0 : 1;
    }
}

/// <summary>Reads the world as files, and knows a staged form when it sees one.</summary>
internal sealed class FileObserver(string world, string staged) : IWorldObserver
{
    public Task<Fingerprint?> ObserveAsync(Effect effect, CancellationToken ct)
    {
        var path = Path.Combine(world, effect.Target);
        return Task.FromResult<Fingerprint?>(
            File.Exists(path) ? new Fingerprint(Digest(File.ReadAllBytes(path))) : null);
    }

    public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
        Task.FromResult(File.Exists(StagePath(step)));

    public Task DiscardStagedAsync(StepId step, CancellationToken ct)
    {
        File.Delete(StagePath(step));
        return Task.CompletedTask;
    }

    internal string StagePath(StepId step) => Path.Combine(staged, step.Value + ".tmp");

    internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..16];
}

/// <summary>Writes to a staged path, flushes it, then commits by atomic rename. The crash can land
/// between any two of those, which is exactly what recovery has to survive.</summary>
internal sealed class FileExecutor(string world, string staged) : IStepExecutor
{
    public async Task ExecuteAsync(StepEnvelope step, ICapability capability, CancellationToken ct)
    {
        var target = step.Effects.First(e => e.Write).Target;
        var stagePath = Path.Combine(staged, step.Id.Value + ".tmp");

        await using (var file = File.Create(stagePath))
        {
            await file.WriteAsync(step.Body.Bytes, ct);
            await file.FlushAsync(ct);
            file.Flush(flushToDisk: true);
        }

        File.Move(stagePath, Path.Combine(world, target), overwrite: true);
    }
}

/// <summary>Issues a handle scoped to the step's own declared effects. The harness measures recovery,
/// not enforcement — enforcement has its own tests — so this broker grants what was declared and
/// nothing else, then dies with the step.</summary>
internal sealed class PermissiveBroker : ICapabilityBroker
{
    public Task<ICapability> IssueAsync(StepEnvelope step, CancellationToken ct) =>
        Task.FromResult<ICapability>(new Handle(step.Effects));

    private sealed class Handle(IReadOnlyList<Effect> effects) : ICapability
    {
        public IReadOnlyList<Effect> Effects { get; } = effects;

        public bool IsRevoked { get; private set; }

        public ICapability Attenuate(IReadOnlyList<Effect> subset)
        {
            foreach (var effect in subset)
                if (!Effects.Contains(effect))
                    throw new InvalidOperationException("attenuation may only narrow");
            return new Handle(subset);
        }

        public void Dispose() => IsRevoked = true;
    }
}
