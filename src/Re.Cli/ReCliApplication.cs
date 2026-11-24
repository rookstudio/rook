using Re.Abi;
using Re.Host;
using Respect.CommandLine;
using RespectCommandId = Respect.CommandLine.CommandId;
using RespectDescriptor = Respect.CommandLine.CommandDescriptor;

namespace Re.Cli;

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
    /// <exception cref="InvalidOperationException">A declared command id does not translate to a
    /// Respect command id, or the name cannot be written into a shell script — registration faults,
    /// raised here rather than on the run that trips over them.</exception>
    public static CommandLineApplication Create(PluginHost host, ApplicationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        var app = new CommandLineApplication(new CommandRegistry(), options);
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
                        host, plugin.Id, commandId, command.Declaration, command.TIn));

                routes.Add(route);
                occupied.Add(PathKey(route.Path));
            }

            AddCompletionProviders(host, plugin.Id, providers);
        }

        // Groups are synthesized once over all routes, not per plugin: contributions are
        // re-attributed to the provider's own SourceId, so per-plugin groups would shadow each other.
        foreach (var group in Groups(routes, occupied, claimedIds))
        {
            app.Registry.Register(group);
        }

        // Shell completion: bash/zsh/fish/powershell via `<name> completion <shell>`.
        app.AddCompletion(providers);
        return app;
    }

    /// <summary>Yields a handler-less group for every path a command mounts under that no command
    /// of its own occupies — <c>plugin</c> for a declared <c>plugin list</c>. Without them the
    /// catalog drops the children with an stderr diagnostic; a bare group answers
    /// <c>MissingSubcommand</c> and exit 2. Root groups come back ranked by <see cref="RootRank"/>:
    /// the catalog lists children in the order placed, so this is what puts the everyday product
    /// groups above the low-level diagnostic ones in <c>rl --help</c>.</summary>
    private static IEnumerable<CommandContribution> Groups(
        IReadOnlyList<RespectAdapter.CommandRoute> routes,
        HashSet<string> occupied,
        IReadOnlySet<RespectCommandId> claimedIds)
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
                        Summary = GroupSummary(name, depth),
                    },
                    SourceId = GroupSourceId,
                    ParentPath = [.. path[..^1]],
                    Priority = CommandContribution.BuiltInPriority,
                });
            }
        }

        // Order by the root segment so the whole subtree of a product group sorts with it; a stable
        // sort leaves same-root and unranked groups in first-seen order. Only the root level is shown
        // in this order — deeper groups display under their own parent regardless.
        return groups.OrderBy(group => RootRank(RootSegment(group)));
    }

    /// <summary>The everyday product groups, in journey order: what a person reaches for.</summary>
    private static readonly string[] ProductOrder =
        ["account", "instance", "version", "java", "mod", "pack", "snapshot", "store"];

    /// <summary>The operation-management groups the daemon adds, kept below the everyday product
    /// groups but above the low-level diagnostics.</summary>
    private static readonly string[] OperationalOrder = ["daemon", "ops", "attach"];

    /// <summary>The low-level diagnostic groups, kept below the product ones.</summary>
    private static readonly string[] LowLevelOrder = ["plan", "plugin", "journal", "kernel"];

    /// <summary>Sorts a root group: product groups first in journey order, then the daemon's
    /// operation-management groups, then anything unrecognised, with the low-level diagnostics last.
    /// </summary>
    private static int RootRank(string root)
    {
        var product = Array.IndexOf(ProductOrder, root);
        if (product >= 0)
        {
            return product;
        }

        var operational = Array.IndexOf(OperationalOrder, root);
        if (operational >= 0)
        {
            return 50 + operational;
        }

        var lowLevel = Array.IndexOf(LowLevelOrder, root);
        return lowLevel >= 0 ? 100 + lowLevel : 70;
    }

    /// <summary>The first word of the path a group's id is reached by.</summary>
    private static string RootSegment(CommandContribution group) =>
        group.ParentPath.Length > 0 ? group.ParentPath[0] : group.Descriptor.Name;

    /// <summary>A person-facing one-line summary for a synthesized command group. The product
    /// groups a person meets first get a sentence about what they are for; the low-level groups say
    /// so plainly, so the root help reads as a task list rather than a map of the internals. A
    /// nested or unrecognised group keeps the mechanical fallback.</summary>
    private static string GroupSummary(string name, int depth) => depth == 1
        ? name switch
        {
            "account" => "Sign in and choose who you play as",
            "instance" => "Create, install, repair, and launch your games",
            "version" => "Browse the Minecraft and loader versions you can pick",
            "java" => "Choose or install the Java an instance runs on",
            "mod" => "Add and manage mods on an instance, from Modrinth or CurseForge",
            "pack" => "Inspect, import, and export modpacks",
            "snapshot" => "Back up and restore an instance's saves and config",
            "store" => "Reclaim disk from the shared content store",
            "daemon" => "Start, stop, and check the background operation daemon",
            "horizon" => "Install, prepare and play the Sunrise game",
            "ops" => "List the operations running in the daemon",
            "plan" => "Low-level: inspect and apply a raw plan (diagnostic)",
            "plugin" => "Low-level: list loaded plugins (diagnostic)",
            "journal" => "Low-level: read the effect journal (diagnostic)",
            "kernel" => "Low-level: kernel workspace tools (diagnostic)",
            _ => Fallback(name),
        }
        : Fallback(name);

    private static string Fallback(string name) =>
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
