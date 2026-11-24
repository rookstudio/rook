using Re.Application.Inspection;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows a subject's settings as data for any ecosystem that claims the presentable verb:
/// the field names, types, labels, choices and which values a person may change.</summary>
[Command("re.cli/present",
    Summary = "Show a subject's settings as data",
    Examples = new[] { "rl present MyPack --kind eco:minecraft/instance" })]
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
    IReadOnlyList<SettingField> Settings) : IPresentableResult, IRichlyPresentable
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        var fields = new List<ResultField>
        {
            new("Kind", Kind),
            new("Subject", Subject),
            new("Settings", Settings.Count.ToString()),
        };
        foreach (var setting in Settings)
        {
            var choices = setting.Choices is { Count: > 0 }
                ? " choices: " + string.Join(", ", setting.Choices)
                : string.Empty;
            fields.Add(new ResultField(
                setting.Name,
                $"{setting.Type} — {setting.Label}"
                + $"; default: {setting.Default ?? "none"}"
                + $"; {setting.ReadOnly switch { true => "read-only", false => "editable" }}"
                + choices));
        }
        return fields;
    }

    /// <inheritdoc />
    public PresentationView Present()
    {
        var rows = Settings.Select(setting => (IReadOnlyList<PresentedValue>)
        [
            new PresentedValue(setting.Name, Emphasis.Accent),
            new PresentedValue(setting.Type, Emphasis.Muted),
            new PresentedValue(setting.Label),
            new PresentedValue(setting.Default ?? "none", Emphasis.Muted),
            new PresentedValue(
                setting.ReadOnly ? "read-only" : "editable",
                setting.ReadOnly ? Emphasis.Muted : Emphasis.Positive),
        ]).ToList();
        return new PresentationView(
        [
            new TableSection(["Name", "Type", "Label", "Default", "Access"], rows)
            {
                Title = $"Settings: {Subject}",
            },
        ]);
    }
}
