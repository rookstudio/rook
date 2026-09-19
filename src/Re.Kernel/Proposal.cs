using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>A run of steps sharing one consent decision; consent is per stage, so irreversible work is never bundled with reversible work a user would wave through.</summary>
/// <param name="Id">Position of this stage in the proposal.</param>
/// <param name="Steps">The steps it contains.</param>
/// <param name="Irreversible">Whether anything in it cannot be undone; irreversible stages require explicit consent, reversible ones may be pre-approved.</param>
public sealed record Stage(int Id, IReadOnlyList<StepEnvelope> Steps, bool Irreversible);

/// <summary>What a surface offered to do, cut into stages, with nothing applied yet; propose-then-approve is the only way to change the world.</summary>
public sealed class Proposal
{
    private readonly HashSet<int> _approved = new();

    /// <summary>Cuts <paramref name="plan"/> into stages at irreversibility boundaries.</summary>
    public Proposal(OperationId operation, IReadOnlyList<StepEnvelope> plan)
    {
        Operation = operation;
        Stages = Cut(plan);
    }

    /// <summary>Identity the run will be recorded under.</summary>
    public OperationId Operation { get; }

    /// <summary>The stages, in order.</summary>
    public IReadOnlyList<Stage> Stages { get; }

    /// <summary>The text a surface must show for a stage; authored by the kernel, never by a surface or plugin.</summary>
    public string ConsentText(int stage)
    {
        var s = Stages.Single(x => x.Id == stage);
        var writes = s.Steps.SelectMany(step => step.Effects).Count(e => e.Write);

        return s.Irreversible
            ? $"stage {s.Id}: {s.Steps.Count} step(s), {writes} write(s), IRREVERSIBLE — this cannot be undone"
            : $"stage {s.Id}: {s.Steps.Count} step(s), {writes} write(s), reversible";
    }

    /// <summary>Records consent for one stage.</summary>
    public void Approve(int stage)
    {
        if (Stages.All(s => s.Id != stage))
            throw new ArgumentOutOfRangeException(nameof(stage), $"no stage {stage} in this proposal");
        _approved.Add(stage);
    }

    /// <summary>Whether a stage may run: true once approved.</summary>
    public bool IsApproved(int stage) => _approved.Contains(stage);

    /// <summary>The steps of every approved stage, in order; an unapproved stage contributes nothing, so a partially approved proposal applies partially.</summary>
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

            // An irreversible step always begins its own stage, so its consent is never bundled.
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
