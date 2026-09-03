using Re.Abi;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Cli;

/// <summary>Where a run keeps its journal and its staged writes, and how it reaches the world. One
/// place, so a command never builds a path and the kernel never learns one.</summary>
/// <param name="Root">Directory holding the journal, the world and the staging area.</param>
public sealed record KernelWorkspace(string Root)
{
    /// <summary>The default workspace under the user's data directory.</summary>
    /// <returns>A workspace rooted where platform state belongs on this machine.</returns>
    public static KernelWorkspace Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "relauncher", "kernel"));

    /// <summary>Where committed bytes live.</summary>
    public string World => Path.Combine(Root, "world");

    /// <summary>Where uncommitted writes wait. A staged form here is by definition unreferenced, which
    /// is what makes discarding it during recovery safe.</summary>
    public string Stage => Path.Combine(Root, "stage");

    /// <summary>The journal database.</summary>
    public string Journal => Path.Combine(Root, "journal.db");
}

/// <summary>Assembles the kernel for one command and drives it. This is the bridge between the surface
/// and the convergence engine, and it is deliberately thin: a command asks an ecosystem for a plan,
/// hands it to the kernel, and reports. Nothing here decides what should happen, and nothing here
/// writes the world — both belong to layers on either side. Opening a session is still bookkeeping,
/// not nothing: it materializes the workspace directories and an empty journal database, and the
/// realm probes its staging area (never the world) for what the filesystem can do.
///
/// <para>Every path goes through propose → approve → apply, including <c>--dry-run</c>, which simply
/// stops before approving. There is no second, shorter route for the CLI to take, which is what keeps
/// a surface from acquiring powers another surface lacks.</para></summary>
public sealed class KernelSession : IAsyncDisposable
{
    private readonly SqliteJournal _journal;
    private readonly LocalRealm _realm;
    private readonly CapabilityBroker _broker;

    /// <summary>Opens a session over <paramref name="workspace"/>, granting exactly the areas named.</summary>
    /// <param name="workspace">Where the journal and world live.</param>
    /// <param name="grantedAreas">Opaque target prefixes this session may write. There is no ambient
    /// grant and no "everything" prefix: an empty list grants nothing, and a step reaching outside is
    /// refused before the first byte. Pass the subject's own area, not the workspace.</param>
    /// <param name="seals">Areas nothing may write, whatever it holds. User data belongs here.</param>
    public KernelSession(
        KernelWorkspace workspace,
        IReadOnlyList<string> grantedAreas,
        IReadOnlyList<Seal>? seals = null)
    {
        Directory.CreateDirectory(workspace.Root);
        _journal = new SqliteJournal(workspace.Journal);
        _realm = new LocalRealm(workspace.World, workspace.Stage);

        _broker = new CapabilityBroker(
            new Dictionary<string, IReadOnlyList<string>> { ["fs"] = grantedAreas },
            seals);

        Observer = new RealmObserver(_realm);
        Reconciler = new Reconciler(_journal, Observer, new RealmExecutor(_realm), _broker);
        Questions = new QuestionChannel();
    }

    /// <summary>What the world currently looks like.</summary>
    public IWorldObserver Observer { get; }

    /// <summary>The engine that applies a plan.</summary>
    public Reconciler Reconciler { get; }

    /// <summary>The only channel from contributed code to a person.</summary>
    public QuestionChannel Questions { get; }

    /// <summary>What the realm can honestly do, for a surface to report rather than assume.</summary>
    public RealmFeatures Features => _realm.Features;

    /// <summary>Resolves what the world would be brought to, without touching it. The proposal carries
    /// the stages and the consent text the kernel authored.</summary>
    /// <param name="operation">Identity the run would be recorded under.</param>
    /// <param name="planned">Steps an ecosystem described.</param>
    /// <returns>The proposal, with nothing approved yet.</returns>
    public static Proposal Propose(OperationId operation, IReadOnlyList<PlannedStep> planned) =>
        new(operation, planned.Select(p => p.Step).ToList());

    /// <summary>Why a step may not run, or null when it may. Checked before the first byte.</summary>
    /// <param name="step">The step to validate.</param>
    /// <returns>The refusal, or null.</returns>
    public Diagnostic? Validate(StepEnvelope step) => _broker.Validate(step);

    /// <summary>Recovers anything an earlier run left unfinished. Runs before any command touches the
    /// world, because an interrupted run is the normal case rather than the exceptional one.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>What was concluded about each interrupted step.</returns>
    public Task<RecoveryReport> RecoverAsync(CancellationToken ct) =>
        new Recovery(_journal, Observer).RunAsync(ct);

    /// <summary>Reads the journal for an audit surface.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Every row, oldest first.</returns>
    public Task<IReadOnlyList<JournalEntry>> ReadJournalAsync(CancellationToken ct) =>
        _journal.ReadAllAsync(ct);

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await _journal.DisposeAsync();

    /// <summary>Observes the world through a realm.</summary>
    private sealed class RealmObserver(LocalRealm realm) : IWorldObserver
    {
        public Task<Fingerprint?> ObserveAsync(Effect effect, CancellationToken ct) =>
            realm.FingerprintAsync(effect.Target, ct);

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            realm.HasStagedAsync(step, ct);

        public Task DiscardStagedAsync(StepId step, CancellationToken ct) =>
            realm.DiscardAsync(step, ct);
    }

    /// <summary>Applies a step's payload through the realm, under the handle the kernel issued. The
    /// payload's schema says it is bytes to place; an executor for another schema would be another
    /// contribution, and neither knows about the other.</summary>
    private sealed class RealmExecutor(LocalRealm realm) : IStepExecutor
    {
        public async Task ExecuteAsync(StepEnvelope step, ICapability capability, CancellationToken ct)
        {
            foreach (var effect in step.Effects.Where(e => e.Write))
                await realm.WriteAsync(capability, step.Id, effect.Target, step.Body.Bytes, ct);
        }
    }
}
