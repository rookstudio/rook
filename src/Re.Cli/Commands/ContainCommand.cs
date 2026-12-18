using Re.Application.Inspection;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows a subject's writable roots and protected subtrees through the shared storage
/// boundary port, so a person can see what an install or repair may touch before running one.</summary>
[Command("re.cli/contain",
    Summary = "Show a subject's writable roots and protected subtrees",
    Examples = new[] { "rl contain SUBJECT --kind KIND" })]
public sealed class ContainCommand : ICommand<ContainInput, ContainOutput>
{
    private readonly ContainmentWorkflow _workflow;

    /// <summary>Creates the command over the shared application workflow.</summary>
    public ContainCommand(ContainmentWorkflow workflow) =>
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));

    /// <inheritdoc />
    public async Task<ContainOutput> HandleAsync(
        ContainInput input, IExecutionContext context, CancellationToken ct)
    {
        var described = await _workflow.DescribeAsync(
            new ContainmentTarget(input.Subject, input.Kind), ct);
        return new ContainOutput(
            described.Subject.Kind,
            described.Subject.Id,
            described.Boundaries.WritableRoots,
            described.Boundaries.SealedSubtrees);
    }
}

/// <summary>Input for <see cref="ContainCommand"/>.</summary>
/// <param name="Subject">The subject whose storage boundaries to show.</param>
/// <param name="Kind">The subject kind, required when several ecosystems describe storage.</param>
public sealed record ContainInput(
    [property: Argument("subject", help: "The subject whose storage boundaries to describe.")]
    string Subject,
    [property: Option("--kind", help:
        "The subject kind, required when several ecosystems describe storage boundaries."),
        Completer(typeof(KnownKindCompleter))]
    string? Kind = null);

/// <summary>Output of <see cref="ContainCommand"/>.</summary>
/// <param name="Kind">The subject kind whose ecosystem answered.</param>
/// <param name="Subject">The subject id.</param>
/// <param name="WritableRoots">Roots operations may request permission to write.</param>
/// <param name="SealedSubtrees">Protected subtrees that need a stronger policy than ordinary
/// writes.</param>
public sealed record ContainOutput(
    string Kind,
    string Subject,
    IReadOnlyList<WritableRootDeclaration> WritableRoots,
    IReadOnlyList<SealedSubtreeDeclaration> SealedSubtrees);
