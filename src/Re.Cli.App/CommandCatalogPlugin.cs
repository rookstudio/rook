using System.Globalization;
using Re.Abi;
using Re.Cli;
using Re.Contracts.Commands;
using Re.Host;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Discovers the installed command surface at run time: every plugin's declarations are
/// read from the live host, never a hardcoded game list. This is what lets a graphical launcher
/// build its menus from whatever modules happen to be installed.</summary>
[Command("re.platform/commands", Summary = "List every command the installed plugins declare",
    Execution = CommandExecution.ReadOnly,
    PayloadType = "LauncherCommandCatalog",
    Description =
        "Enumerates the command declarations of every installed plugin, derived from the same "
        + "declarations the terminal routes from. Each command carries its argv path, summary, "
        + "examples and parameter shape. Use --json for the typed payload.",
    Examples = new[] { "rl commands", "rl --json commands" })]
internal sealed class CommandsCommand(CommandCatalogSource source)
    : ICommand<CommandsInput, ProductCommandResult>
{
    /// <inheritdoc />
    public Task<ProductCommandResult> HandleAsync(
        CommandsInput input, IExecutionContext context, CancellationToken ct)
    {
        // The admitted surface is the same set the terminal routes from: a malformed id, a
        // rejected descriptor or a duplicate-id loser is already absent, so the catalog cannot
        // advertise a command that no invocation can reach.
        var surface = ReCliApplication.Surface(source.Host, source.DynamicSources);
        var commands = surface.Commands
            .Select(command => View(command.Declaration, command.Path))
            .Concat(surface.DynamicCommands.Select(
                command => View(command.Declaration, command.Path)))
            .ToList();

        commands.Sort(Compare);

        var fields = new List<ResultField>
        {
            new("Commands", commands.Count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var command in commands)
            fields.Add(new ResultField(string.Join(' ', command.Path), command.Summary));

        var sections = commands.GroupBy(command => command.Path[0]).Select(group =>
            (PresentationSection)new TableSection(["Command", "Description"],
                group.Select(command => (IReadOnlyList<PresentedValue>)[
                    new("rl " + string.Join(' ', command.Path), Emphasis.Accent), new(command.Summary),
                ]).ToArray())
            {
                Title = group.Key,
            }).ToArray();
        return Task.FromResult<ProductCommandResult>(new RichProductResult(
            true, fields, new PresentationView(sections), new LauncherCommandCatalog(commands)));
    }

    private static LauncherCommandView View(
        CommandDeclaration declaration, IEnumerable<string> path) =>
        new(
            declaration.Id.Value,
            [.. path],
            declaration.Summary,
            declaration.Description,
            declaration.Examples ?? [],
            declaration.Params.Select(ToParamView).ToArray(),
            ExecutionText(declaration.Execution),
            declaration.Preflight,
            declaration.PayloadType);

    /// <summary>Every declaration order is the host's discovery order; a surface needs one stable
    /// order, so paths sort word by word and the id breaks ties.</summary>
    private static int Compare(LauncherCommandView left, LauncherCommandView right)
    {
        var shared = Math.Min(left.Path.Count, right.Path.Count);
        for (var i = 0; i < shared; i++)
        {
            var comparison = string.CompareOrdinal(left.Path[i], right.Path[i]);
            if (comparison != 0)
                return comparison;
        }

        var byLength = left.Path.Count.CompareTo(right.Path.Count);
        return byLength != 0 ? byLength : string.CompareOrdinal(left.Id, right.Id);
    }

    private static string ExecutionText(CommandExecution execution) => execution switch
    {
        CommandExecution.ReadOnly => "read-only",
        CommandExecution.LongRunning => "long-running",
        CommandExecution.ExternalHandoff => "external-handoff",
        _ => "standard",
    };

    private static LauncherCommandParamView ToParamView(ParamDeclaration param) =>
        new(
            param.Name,
            param.Kind.ToString(),
            param.WireType.ToString(),
            param.Required,
            param.Position,
            param.LongName,
            param.ShortName,
            param.Help,
            param.EnumValues ?? [],
            param.Effect == ParamEffect.None
                ? null
                : param.Effect.ToString().ToLowerInvariant(),
            param.Dependencies ?? [],
            param.Requires ?? [],
            !string.IsNullOrWhiteSpace(param.CompleterTypeName),
            param.Control.ToString());

}

/// <summary>Input for the command catalog: it takes none.</summary>
internal sealed record CommandsInput();

/// <summary>Registered by the composition root with the live host so the catalog sees whatever
/// plugins the process actually installed.</summary>
internal sealed class CommandCatalogPlugin(
    PluginHost host,
    IReadOnlyList<IDynamicCommandSource>? dynamicSources = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.commands");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new CommandCatalogSource(host, dynamicSources));
        builder.AddCommand<CommandsCommand, CommandsInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The live host the catalog reads its declarations from at execution time.</summary>
internal sealed record CommandCatalogSource(
    PluginHost Host,
    IReadOnlyList<IDynamicCommandSource>? DynamicSources = null);
