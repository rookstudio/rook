using Re.Abi;
using Re.Application.Snapshotting;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows what a snapshot of a subject would cover, for any ecosystem that claims the
/// snapshotable verb: the targets, the deliberate exclusions with their reasons, and an honest
/// promise about whether a restore can put the bytes back.</summary>
[Command("re.cli/snapshot.describe",
    Summary = "Show what a snapshot of a subject would cover",
    Examples = new[] { "rl snapshot describe MyPack --kind eco:minecraft/instance" })]
public sealed class SnapshotDescribeCommand : ICommand<SnapshotDescribeInput, SnapshotDescribeOutput>
{
    private readonly SnapshotWorkflow _workflow;

    /// <summary>Creates the command over the shared application workflow.</summary>
    public SnapshotDescribeCommand(SnapshotWorkflow workflow) =>
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));

    /// <inheritdoc />
    public async Task<SnapshotDescribeOutput> HandleAsync(
        SnapshotDescribeInput input, IExecutionContext context, CancellationToken ct)
    {
        var described = await _workflow.DescribeAsync(
            new SnapshotTarget(input.Subject, input.Kind), ct);
        return new SnapshotDescribeOutput(
            described.Subject.Kind,
            described.Subject.Id,
            described.Plan.Targets,
            described.Plan.Excluded
                .Select(item => new SnapshotExclusionRow(item.Target, item.Reason))
                .ToArray(),
            described.Plan.Promises.ByteRollback,
            described.Plan.Promises.Caveat);
    }
}

/// <summary>Input for <see cref="SnapshotDescribeCommand"/>.</summary>
/// <param name="Subject">The subject whose snapshot coverage to describe.</param>
/// <param name="Kind">The subject kind, required when several snapshotable ecosystems are
/// installed.</param>
public sealed record SnapshotDescribeInput(
    [property: Argument("subject", help: "The subject whose snapshot coverage to describe.")]
    string Subject,
    [property: Option("--kind", help:
        "The subject kind, required when several snapshotable ecosystems are installed."),
        Completer(typeof(SnapshotableKindCompleter))]
    string? Kind = null);

/// <summary>One target a snapshot deliberately leaves out, with the reason a surface shows
/// verbatim.</summary>
public sealed record SnapshotExclusionRow(string Target, string Reason);

/// <summary>Output of <see cref="SnapshotDescribeCommand"/>.</summary>
/// <param name="Kind">The subject kind whose ecosystem answered.</param>
/// <param name="Subject">The subject id.</param>
/// <param name="Targets">The opaque targets the snapshot covers.</param>
/// <param name="Excluded">Deliberate omissions and why they are omitted.</param>
/// <param name="Restorable">Whether a restore can put the captured bytes back exactly.</param>
/// <param name="Caveat">What the promise does not cover, in words a surface shows verbatim.</param>
public sealed record SnapshotDescribeOutput(
    string Kind,
    string Subject,
    IReadOnlyList<string> Targets,
    IReadOnlyList<SnapshotExclusionRow> Excluded,
    bool Restorable,
    string? Caveat) : IPresentableResult
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        var fields = new List<ResultField>
        {
            new("Kind", Kind),
            new("Subject", Subject),
            new("Restorable", Restorable ? "yes (byte-exact)" : "no"),
        };

        foreach (var target in Targets)
            fields.Add(new ResultField("Covers", target));
        foreach (var exclusion in Excluded)
            fields.Add(new ResultField("Excluded", $"{exclusion.Target} — {exclusion.Reason}"));
        if (Caveat is not null)
            fields.Add(new ResultField("Caveat", Caveat));

        return fields;
    }
}
