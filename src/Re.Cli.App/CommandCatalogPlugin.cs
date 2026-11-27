using System.Globalization;
using Re.Abi;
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
        var commands = new List<LauncherCommandView>();
        foreach (var plugin in source.Host.InstalledPlugins)
        {
            foreach (var declaration in source.Host.Declarations(plugin.Id))
            {
                var path = RoutePath(declaration.Id.Value);
                if (path is null)
                    continue;

                commands.Add(new LauncherCommandView(
                    declaration.Id.Value,
                    path,
                    declaration.Summary,
                    declaration.Description,
                    declaration.Examples ?? [],
                    declaration.Params.Select(ToParamView).ToArray(),
                    ExecutionText(declaration.Execution),
                    declaration.Preflight,
                    PayloadType(declaration.Id.Value)));
            }
        }

        commands.Sort(Compare);

        var fields = new List<ResultField>
        {
            new("Commands", commands.Count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var command in commands)
            fields.Add(new ResultField(string.Join(' ', command.Path), command.Summary));

        return Task.FromResult(new ProductCommandResult(
            true, fields, new LauncherCommandCatalog(commands)));
    }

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

    /// <summary>The typed payload a GUI surface is expected to consume. Flat fields remain for the
    /// terminal; these IDs are the surfaces that render data rather than another command.</summary>
    private static string? PayloadType(string id) => id switch
    {
        "re.modules/module.list" => "ModuleListView",
        "re.modules/module.audit" => "ModuleAuditView",
        "re.accounts/account.list" => "LauncherAccountList",
        "re.accounts/account.bindings" => "LauncherAccountBindingsView",
        "re.daemon.daemon.status" => "LauncherDaemonStatusView",
        "re.product/minecraft.instance.list" => "LauncherInstanceListView",
        "re.product/minecraft.java.list" => "LauncherJavaRuntimeListView",
        "re.product/terraria.status" => "TerrariaStatus",
        "re.product/terraria.mods.list" => "TerrariaModsView",
        "re.product/terraria.worlds.list" => "TerrariaLocalListView",
        "re.product/terraria.players.list" => "TerrariaLocalListView",
        _ => null,
    };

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

    /// <summary>The argv words an ABI command id lands on, derived exactly as the terminal route
    /// does: with a slash the local part follows it, otherwise the first dotted segment is the
    /// namespace, and dots in the local part are the path.</summary>
    private static IReadOnlyList<string>? RoutePath(string? id)
    {
        var value = id ?? string.Empty;
        var slash = value.LastIndexOf('/');
        string local;
        if (slash >= 0)
        {
            local = value[(slash + 1)..];
        }
        else
        {
            var dot = value.IndexOf('.');
            local = dot >= 0 ? value[(dot + 1)..] : value;
        }

        var path = local.Split('.');
        return path.Length == 0 || path.Any(segment => segment.Length == 0) ? null : path;
    }
}

/// <summary>Input for the command catalog: it takes none.</summary>
internal sealed record CommandsInput();

/// <summary>Registered by the composition root with the live host so the catalog sees whatever
/// plugins the process actually installed.</summary>
internal sealed class CommandCatalogPlugin(PluginHost host) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.commands");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new CommandCatalogSource(host));
        builder.AddCommand<CommandsCommand, CommandsInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The live host the catalog reads its declarations from at execution time.</summary>
internal sealed record CommandCatalogSource(PluginHost Host);
