using Re.Abi;
using Re.Host;
using Respect.CommandLine;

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

        foreach (var plugin in host.InstalledPlugins)
        {
            // Contributions stay lazy: the provider is asked for declarations on each catalog build.
            app.Registry.RegisterSource(new RespectAdapter.PluginCommandProvider(host, plugin.Id));

            foreach (var commandId in host.CommandIds(plugin.Id))
            {
                var command = host.CommandDescriptor(plugin.Id, commandId);
                app.Handlers.Add(
                    RespectAdapter.ToRespectId(commandId),
                    new RespectAdapter.PluginHandler(
                        host, plugin.Id, commandId, command.Declaration, command.TIn));
            }

            AddCompletionProviders(host, plugin.Id, providers);
        }

        // Shell completion: bash/zsh/fish/powershell via `<name> completion <shell>`.
        app.AddCompletion(providers);
        return app;
    }

    /// <summary>Adds one provider per completer type named by the plugin's declarations, under
    /// the same key the adapter writes into the descriptor's completion hint.</summary>
    private static void AddCompletionProviders(
        PluginHost host, PluginId pluginId, List<ICompletionProvider> providers)
    {
        foreach (var declaration in host.Declarations(pluginId))
        {
            foreach (var param in declaration.Params)
            {
                if (string.IsNullOrEmpty(param.CompleterTypeName))
                    continue;

                var completerType = Type.GetType(param.CompleterTypeName, throwOnError: false);
                if (completerType is null)
                    continue;

                var name = completerType.Name;
                if (providers.Any(p => p.Name == name))
                    continue;

                providers.Add(new RespectAdapter.CompletionProviderAdapter(
                    host, completerType, pluginId, name));
            }
        }
    }
}
