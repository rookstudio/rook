using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>A run of steps that share a consent decision. The kernel cuts a plan at irreversibility
/// boundaries, so consent is given per stage rather than per operation: "step 1 is reversible and 4.2
/// GB, step 2 overwrites a shared config and cannot be undone" are two different questions, and
/// bundling them into one is how a user ends up agreeing to something they never saw.</summary>
/// <param name="Id">Position of this stage in the proposal.</param>
/// <param name="Steps">The steps it contains.</param>
/// <param name="Irreversible">Whether anything in it cannot be taken back. An irreversible stage
/// requires explicit consent; a reversible one may be pre-approved by policy.</param>
public sealed record Stage(int Id, IReadOnlyList<StepEnvelope> Steps, bool Irreversible);

/// <summary>What a surface offered to do, cut into stages, with nothing applied yet. The only way to
/// change the world is to propose and then have a stage approved — which is what makes a feature that
/// exists in one surface and nowhere else impossible by construction, since every surface goes through
/// the same two calls.</summary>
public sealed class Proposal
{
    private readonly HashSet<int> _approved = new();

    /// <summary>Cuts <paramref name="plan"/> into stages at irreversibility boundaries.</summary>
    /// <param name="operation">Identity the run will be recorded under.</param>
    /// <param name="plan">The steps proposed.</param>
    public Proposal(OperationId operation, IReadOnlyList<StepEnvelope> plan)
    {
        Operation = operation;
        Stages = Cut(plan);
    }

    /// <summary>Identity the run will be recorded under.</summary>
    public OperationId Operation { get; }

    /// <summary>The stages, in order.</summary>
    public IReadOnlyList<Stage> Stages { get; }

    /// <summary>The text a surface must show for a stage. Authored HERE and not by a surface or a
    /// plugin: consent whose wording the asker controls is not consent, and a plugin that could write
    /// its own consent text could describe an irreversible overwrite as a routine update.</summary>
    /// <param name="stage">Which stage.</param>
    /// <returns>What the person is being asked to agree to.</returns>
    public string ConsentText(int stage)
    {
        var s = Stages.Single(x => x.Id == stage);
        var writes = s.Steps.SelectMany(step => step.Effects).Count(e => e.Write);

        return s.Irreversible
            ? $"stage {s.Id}: {s.Steps.Count} step(s), {writes} write(s), IRREVERSIBLE — this cannot be undone"
            : $"stage {s.Id}: {s.Steps.Count} step(s), {writes} write(s), reversible";
    }

    /// <summary>Records consent for one stage.</summary>
    /// <param name="stage">Which stage was approved.</param>
    public void Approve(int stage)
    {
        if (Stages.All(s => s.Id != stage))
            throw new ArgumentOutOfRangeException(nameof(stage), $"no stage {stage} in this proposal");
        _approved.Add(stage);
    }

    /// <summary>Whether a stage may run.</summary>
    /// <param name="stage">Which stage.</param>
    /// <returns>True once it has been approved.</returns>
    public bool IsApproved(int stage) => _approved.Contains(stage);

    /// <summary>The steps of every approved stage, in order — what an apply is actually allowed to
    /// touch. An unapproved stage contributes nothing, so a partially approved proposal applies
    /// partially rather than being refused wholesale.</summary>
    public IReadOnlyList<StepEnvelope> ApprovedSteps =>
        Stages.Where(s => _approved.Contains(s.Id)).SelectMany(s => s.Steps).ToList();

    private static IReadOnlyList<Stage> Cut(IReadOnlyList<StepEnvelope> plan)
    {
        var stages = new List<Stage>();
        var current = new List<StepEnvelope>();
        var id = 0;

        foreach (var step in plan)
        {
            var irreversible = step.Reversibility is Reversibility.Irreversible;

            // An irreversible step always begins its own stage, so consent for it is never bundled
            // with reversible work a user would wave through.
            if (irreversible && current.Count > 0)
            {
                stages.Add(new Stage(id++, current, Irreversible: false));
                current = new List<StepEnvelope>();
            }

            current.Add(step);

            if (irreversible)
            {
                stages.Add(new Stage(id++, current, Irreversible: true));
                current = new List<StepEnvelope>();
            }
        }

        if (current.Count > 0)
            stages.Add(new Stage(id, current, Irreversible: false));

        return stages;
    }
}
