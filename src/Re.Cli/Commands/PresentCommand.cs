using Re.Application.Inspection;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows a subject's settings as data for any ecosystem that claims the presentable verb:
/// the field names, types, labels, choices and which values a person may change.</summary>
[Command("re.cli/present",
    Summary = "Show a subject's settings as data",
    Examples = new[] { "rl present SUBJECT --kind KIND" })]
public sealed class PresentCommand : ICommand<PresentInput, PresentOutput>
{
    private readonly PresentationWorkflow _workflow;

    /// <summary>Creates the command over the shared application workflow.</summary>
    public PresentCommand(PresentationWorkflow workflow) =>
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));

    /// <inheritdoc />
    public async Task<PresentOutput> HandleAsync(
        PresentInput input, IExecutionContext context, CancellationToken ct)
    {
        var described = await _workflow.DescribeAsync(
            new PresentationTarget(input.Subject, input.Kind), ct);
        return new PresentOutput(
            described.Subject.Kind,
            described.Subject.Id,
            described.Fields);
    }
}

/// <summary>Input for <see cref="PresentCommand"/>.</summary>
/// <param name="Subject">The subject whose settings schema to show.</param>
/// <param name="Kind">The subject kind, required when several presentable ecosystems are
/// installed.</param>
public sealed record PresentInput(
    [property: Argument("subject", help: "The subject whose settings to describe.")]
    string Subject,
    [property: Option("--kind", help:
        "The subject kind, required when several presentable ecosystems are installed."),
        Completer(typeof(PresentableKindCompleter))]
    string? Kind = null);

/// <summary>Output of <see cref="PresentCommand"/>.</summary>
/// <param name="Kind">The subject kind whose ecosystem answered.</param>
/// <param name="Subject">The subject id.</param>
/// <param name="Settings">The described settings, in display order.</param>
public sealed record PresentOutput(
    string Kind,
    string Subject,
    IReadOnlyList<SettingField> Settings);
