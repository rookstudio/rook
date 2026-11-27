using Re.Abi;
using Re.Application.Inspection;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Lists a kind's subjects through the enumerable verb.</summary>
[Command("re.cli/list", Summary = "List subjects of an enumerable kind",
    Execution = CommandExecution.ReadOnly,
    Description = "Routes through the kind's enumerable aspect; no game-specific command is added.",
    Examples = new[] { "rl list --kind eco:sample.foreign/title" })]
public sealed class EnumerateCommand(EnumerationWorkflow workflow)
    : ICommand<EnumerateInput, EnumerateOutput>
{
    /// <inheritdoc />
    public async Task<EnumerateOutput> HandleAsync(
        EnumerateInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var result = await workflow.EnumerateAsync(
            input.Kind,
            new EnumerationRequest(input.Cursor, input.Limit ?? 50),
            ct).ConfigureAwait(false);
        return new EnumerateOutput(result.Kind, result.Page.Entries, result.Page.NextCursor);
    }
}

/// <summary>Input for the generic list command.</summary>
public sealed record EnumerateInput(
    [property: Option("--kind", help: "Kind to enumerate; required when several claim the verb.")]
    string? Kind = null,
    [property: Option("--cursor", help: "Opaque continuation cursor.")]
    string? Cursor = null,
    [property: Option("--limit", help: "Page size, 1-200; defaults to 50.")]
    int? Limit = null);

/// <summary>Output for the generic list command.</summary>
public sealed record EnumerateOutput(
    string Kind,
    IReadOnlyList<EnumerationEntry> Entries,
    string? NextCursor) : IPresentableResult, ICommandOutcome
{
    /// <summary>A listing is successful by construction.</summary>
    public bool Succeeded => true;

    /// <summary>The flat fields a terminal renders.</summary>
    public IReadOnlyList<ResultField> Describe() =>
    [
        new("Kind", Kind),
        .. Entries.Select(entry => new ResultField(
            entry.DisplayName,
            entry.Detail is null ? entry.Id : $"{entry.Id} — {entry.Detail}")),
        .. NextCursor is null ? [] : new[] { new ResultField("Next", NextCursor) },
    ];
}
