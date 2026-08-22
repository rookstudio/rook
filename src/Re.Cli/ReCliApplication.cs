using Re.Abi;
using Re.Host;
using Respect.CommandLine;
using RespectDescriptor = Respect.CommandLine.CommandDescriptor;

namespace Re.Cli;

/// <summary>Builds a Respect.CommandLine application over a live <see cref="PluginHost"/>.</summary>
/// <remarks>The single place where a plugin surface becomes a command line: every plugin's
/// declarations are registered as command contributions, every command gets a handler filed under
/// the same translated id, and every completer a declaration names becomes a completion provider.
/// The composition root and the test fixture both go through here — two copies of this loop is how
/// the handler key and the completion provider name drifted apart in the first place, and a fixture
/// that builds the application differently from the app tests something the app never runs.</remarks>
public static class ReCliApplication
{
    /// <summary>The source the synthesized subcommand groups are attributed to. Not a plugin id:
    /// the groups belong to the application, and a diagnostic about one should not read as a
    /// complaint about whichever plugin happened to declare the first command under it.</summary>
    private const string GroupSourceId = "re.cli.groups";

    /// <summary>Separates path words in a set key. A control character, so it cannot collide with
    /// anything a command name is allowed to contain.</summary>
    private const char PathKeySeparator = '\u001f';

    /// <summary>Creates an application serving every command the host's plugins declare.</summary>
    /// <param name="host">A built host. Its declarations are read once, here.</param>
    /// <param name="options">The application options — name, version, writers, terminal — or
    /// <see langword="null"/> for the framework defaults. Handlers go into the application's own
    /// registry, so <see cref="ApplicationOptions.Handlers"/> stays free for the caller.</param>
    /// <returns>An application with commands, handlers and shell completion wired up.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="host"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A declared command id does not translate to a
    /// Respect command id, or the application name cannot be written into a shell script. Both are
    /// registration faults, raised here rather than on the run that trips over them.</exception>
    public static CommandLineApplication Create(PluginHost host, ApplicationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        var app = new CommandLineApplication(new CommandRegistry(), options);
        var providers = new List<ICompletionProvider>();
        var routes = new List<RespectAdapter.CommandRoute>();
        var occupied = new HashSet<string>(StringComparer.Ordinal);

        foreach (var plugin in host.InstalledPlugins)
        {
            // Contributions stay lazy: the provider is asked for declarations on each catalog build.
            app.Registry.RegisterSource(new RespectAdapter.PluginCommandProvider(host, plugin.Id));

            foreach (var commandId in host.CommandIds(plugin.Id))
            {
                var command = host.CommandDescriptor(plugin.Id, commandId);
                var route = RespectAdapter.Route(commandId);

                app.Handlers.Add(
                    route.Id,
                    new RespectAdapter.PluginHandler(
                        host, plugin.Id, commandId, command.Declaration, command.TIn));

                routes.Add(route);
                occupied.Add(PathKey(route.Path));
            }

            AddCompletionProviders(host, plugin.Id, providers);
        }

        // Groups are synthesized once over every plugin's routes, not per plugin: a provider's
        // contributions are re-attributed to the provider's own SourceId, so two plugins needing
        // one group would each get their own and one would shadow the other.
        foreach (var group in Groups(routes, occupied))
        {
            app.Registry.Register(group);
        }

        // Shell completion: bash/zsh/fish/powershell via `<name> completion <shell>`.
        app.AddCompletion(providers);
        return app;
    }

    /// <summary>Yields a handler-less group for every path a command mounts under that no command
    /// of its own occupies — <c>plugin</c> for a declared <c>plugin list</c>.</summary>
    /// <remarks>Without them the catalog drops the children with a "mounted under a command no
    /// command occupies" diagnostic, which is a line on stderr rather than a startup failure: the
    /// surface silently loses commands. A bare group answers with <c>MissingSubcommand</c> and exit
    /// 2, which is what a group should do.</remarks>
    private static IEnumerable<CommandContribution> Groups(
        IReadOnlyList<RespectAdapter.CommandRoute> routes, HashSet<string> occupied)
    {
        var synthesized = new HashSet<string>(StringComparer.Ordinal);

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

                yield return new CommandContribution
                {
                    Descriptor = new RespectDescriptor
                    {
                        Id = route.Ancestor(depth),
                        Name = name,
                        Summary = $"{char.ToUpperInvariant(name[0])}{name[1..]} subcommands",
                    },
                    SourceId = GroupSourceId,
                    ParentPath = [.. path[..^1]],
                    Priority = CommandContribution.BuiltInPriority,
                };
            }
        }
    }

    /// <summary>Adds one provider per parameter that declares a completer, under the same key the
    /// adapter writes into that parameter's completion hint.</summary>
    /// <remarks>One per parameter rather than one per completer type, because the per-command
    /// <c>[Completer(Config = …)]</c> makes two parameters naming one type two different providers.
    /// The type itself is not resolved here: whether it loads, and what it is activated with, is
    /// the host's answer to give, and a provider that skipped registration because a type failed to
    /// load would leave the hint naming nothing at all.</remarks>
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
