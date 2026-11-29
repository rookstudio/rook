using Re.Abi;
using Re.Host;
using Re.Cli.UiKit;
using Respect.CommandLine;
using RespectCommandId = Respect.CommandLine.CommandId;
using RespectDescriptor = Respect.CommandLine.CommandDescriptor;

namespace Re.Cli;

/// <summary>A root command group described by the composition that owns it, not by the CLI. An
/// installed game module can therefore add its own root without editing the surface.</summary>
public sealed record ReCliGroup(string Name, string Summary, int Rank = 0);

/// <summary>Builds a Respect.CommandLine application over a live <see cref="PluginHost"/>: the one
/// place a plugin surface becomes a command line, used by both the app and the test fixture.</summary>
public static class ReCliApplication
{
    /// <summary>Source the synthesized groups are attributed to — not a plugin id, so a diagnostic
    /// about one does not blame a plugin.</summary>
    private const string GroupSourceId = "re.cli.groups";

    /// <summary>Separates path words in a set key; a control character, so it cannot collide with a
    /// command name.</summary>
    private const char PathKeySeparator = '\u001f';

    /// <summary>Creates an application serving every command the host's plugins declare, with
    /// handlers and shell completion wired up.</summary>
    /// <param name="host">A built host; its declarations are read once, here.</param>
    /// <param name="options">Application options, or null for the framework defaults; handlers go
    /// into the application's own registry, leaving <see cref="ApplicationOptions.Handlers"/> free
    /// for the caller.</param>
    /// <param name="groups">Root help groups declared by the composition that owns the commands;
    /// omitted groups fall back to a mechanical summary and first-seen order.</param>
    /// <exception cref="InvalidOperationException">A declared command id does not translate to a
    /// Respect command id, or the name cannot be written into a shell script — registration faults,
    /// raised here rather than on the run that trips over them.</exception>
    public static CommandLineApplication Create(
        PluginHost host,
        ApplicationOptions? options = null,
        IEnumerable<ReCliGroup>? groups = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        var declaredGroups = (groups ?? [])
            .GroupBy(group => group.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var app = new CommandLineApplication(
            new CommandRegistry(),
            options is null ? null : options with
            {
                StandardError = new DuplicateDiagnosticWriter(options.StandardError ?? Console.Error),
            });
        var providers = new List<ICompletionProvider>();
        var routes = new List<RespectAdapter.CommandRoute>();
        var occupied = new HashSet<string>(StringComparer.Ordinal);
        var claimedIds = new HashSet<RespectCommandId>();

        foreach (var plugin in host.InstalledPlugins)
        {
            // Contributions stay lazy: the provider is asked for declarations on each catalog build.
            app.Registry.RegisterSource(new RespectAdapter.PluginCommandProvider(host, plugin.Id));

            foreach (var commandId in host.CommandIds(plugin.Id))
            {
                var command = host.CommandDescriptor(plugin.Id, commandId);
                var route = RespectAdapter.Route(commandId);
                var contribution = RespectAdapter.ToContribution(plugin.Id, command.Declaration);

                // Match the catalog's admission: invalid descriptors claim nothing, and the first
                // valid contribution owns an id. The provider still supplies every diagnostic.
                if (!DescriptorValidator.Validate(contribution.Descriptor).IsValid || !claimedIds.Add(route.Id))
                    continue;

                app.Handlers.Add(
                    route.Id,
                    new RespectAdapter.PluginHandler(
                        host, plugin.Id, commandId, command.Declaration, command.TIn, app.Options));

                routes.Add(route);
                occupied.Add(PathKey(route.Path));
            }

            AddCompletionProviders(host, plugin.Id, providers);
        }

        // Groups are synthesized once over all routes, not per plugin: contributions are
        // re-attributed to the provider's own SourceId, so per-plugin groups would shadow each other.
        foreach (var group in Groups(routes, occupied, claimedIds, declaredGroups))
        {
            app.Registry.Register(group);
            // Embedders can supply their own resolver for a group, even after creation.
            if (app.Options.Handlers is null)
                app.Handlers.Add(group.Descriptor.Id, context => ShowGroup(context, app.Options));
        }

        // Shell completion: bash/zsh/fish/powershell via `<name> completion <shell>`.
        app.AddCompletion(providers);
        return app;
    }

    // A bare group is still a usage error. Show its actual children immediately so the
    // caller can choose a command without a second trip through --help.
    private static int ShowGroup(CommandContext context, ApplicationOptions options)
    {
        var path = string.Join(' ', context.CommandPath);
        context.Output.WriteDiagnostic(Diagnostic.Error(DiagnosticCodes.MissingSubcommand,
            $"'{path}' requires a subcommand.", context.Descriptor.Name));
        if (!context.Output.IsMachineReadable)
        {
            var request = new HelpRequest
            {
                Syntax = CommandSyntax.Create(context.Descriptor),
                InvocationPath = [options.Name, .. context.CommandPath],
            };
            var color = context.Output.SupportsColor && (options.Terminal is not null || !Console.IsErrorRedirected);
            var console = PageChrome.ConsoleFor(options.StandardError ?? Console.Error, context.Output.Width, color);
            context.Output.WriteErrorLine();
            CommandManual.Draw(console, request, options.Help, menuOnly: true);
        }
        return ExitCodes.UsageError;
    }

    /// <summary>Yields a navigation group for every path a command mounts under that no command
    /// of its own occupies. Without them the catalog drops the children with a stderr diagnostic; a
    /// bare group answers <c>MissingSubcommand</c> and exit 2. A group's summary and rank come from
    /// the composition that owns its commands; the CLI only supplies a mechanical fallback.</summary>
    private static IEnumerable<CommandContribution> Groups(
        IReadOnlyList<RespectAdapter.CommandRoute> routes,
        HashSet<string> occupied,
        IReadOnlySet<RespectCommandId> claimedIds,
        IReadOnlyDictionary<string, ReCliGroup> declaredGroups)
    {
        var synthesized = new HashSet<string>(StringComparer.Ordinal);
        var reservedIds = new HashSet<RespectCommandId>(claimedIds);
        var groups = new List<CommandContribution>();

        foreach (var route in routes)
        {
            for (var depth = 1; depth < route.Path.Length; depth++)
            {
                var path = route.Path.Take(depth).ToArray();
                var key = PathKey(path);

                if (occupied.Contains(key) || !synthesized.Add(key))
                {
                    continue;
                }

                var name = path[^1];
                var summary = depth == 1 && declaredGroups.TryGetValue(name, out var declared)
                    ? declared.Summary
                    : GroupSummary(name);
                var id = route.Ancestor(depth);
                // Namespace/path splits can flatten to the same id. A group must never borrow
                // a real command's handler or displace that command from the catalog.
                while (!reservedIds.Add(id))
                    id = new RespectCommandId($"{GroupSourceId}.{id.Value}");

                groups.Add(new CommandContribution
                {
                    Descriptor = new RespectDescriptor
                    {
                        Id = id,
                        Name = name,
                        Summary = summary,
                    },
                    SourceId = GroupSourceId,
                    ParentPath = [.. path[..^1]],
                    Priority = CommandContribution.BuiltInPriority,
                });
            }
        }

        // Root rank is declared by the owner. Undeclared roots keep first-seen order after every
        // ranked root, so a module cannot move platform groups by accident.
        return groups
            .Select((group, index) => (group, index))
            .OrderBy(item => Rank(item.group, declaredGroups))
            .ThenBy(item => item.index)
            .Select(item => item.group);
    }

    private static int Rank(
        CommandContribution group,
        IReadOnlyDictionary<string, ReCliGroup> declaredGroups)
    {
        var root = group.ParentPath.Length > 0 ? group.ParentPath[0] : group.Descriptor.Name;
        return declaredGroups.TryGetValue(root, out var declared)
            ? declared.Rank
            : int.MaxValue;
    }

    internal static string GroupSummary(string name) =>
        $"{char.ToUpperInvariant(name[0])}{name[1..]} subcommands";

    /// <summary>Adds one provider per parameter that declares a completer, under the same key the
    /// adapter writes into that parameter's completion hint; the completer type itself is resolved
    /// by the host, not here.</summary>
    private static void AddCompletionProviders(
        PluginHost host, PluginId pluginId, List<ICompletionProvider> providers)
    {
        foreach (var declaration in host.Declarations(pluginId))
        {
            foreach (var param in declaration.Params)
            {
                if (string.IsNullOrEmpty(param.CompleterTypeName))
                    continue;

                providers.Add(new RespectAdapter.CompletionProviderAdapter(
                    host, pluginId, declaration.Id, param.Name));
            }
        }
    }

    /// <summary>The set key for a command path: the words it is reached by, in order.</summary>
    private static string PathKey(IEnumerable<string> path) => string.Join(PathKeySeparator, path);
}
