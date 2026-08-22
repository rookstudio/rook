using Re.Abi;
using Re.Cli;
using Re.Cli.App.InMemory;
using Re.Cli.UiKit;
using Re.Host;
using Re.Sample.Mods;
using Respect.CommandLine;

// Composition root. Respect.CommandLine replaces the hand-rolled CliApp orchestrator:
// parsing, routing, help, completion and shell scripts come from Respect; rendering
// stays in Re.Cli.UiKit. Third-party plugin loading (manifests, signatures) is a later
// slice — the root registers the built-in ReCli plugin and the sample ModsPlugin.

var host = new PluginHost(
    new AppStore(), new AppEvents(), new AppJobs(), new AppSecrets());

var context = new GameContextResolver();
host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host, context), TrustLevel.Trusted);
host.AddPlugin(ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed);
await host.BuildAsync();

// ── Respect.CommandLine setup ──────────────────────────────────────────────────

var registry = new CommandRegistry();
var handlers = new CommandHandlerRegistry();
var providers = new List<ICompletionProvider>();

// Register every plugin's commands as Respect contributions + handlers.
foreach (var plugin in host.InstalledPlugins)
{
    var pluginId = new PluginId(plugin.Id.Value);

    // Contributions: declaration data → Respect descriptors.
    registry.RegisterSource(new RespectAdapter.PluginCommandProvider(host, pluginId));

    // Handlers: one per command, wrapping our ICommand<TIn,TOut> dispatch.
    foreach (var commandId in host.CommandIds(pluginId))
    {
        var descriptor = host.CommandDescriptor(pluginId, commandId);
        var handler = new RespectAdapter.PluginHandler(
            host, pluginId, commandId, descriptor.Declaration, descriptor.TIn);
        handlers.Add(RespectAdapter.ToRespectId(commandId), handler);
    }

    // Completion providers: one per completer type found in declarations.
    foreach (var decl in host.Declarations(pluginId))
    {
        foreach (var param in decl.Params)
        {
            if (string.IsNullOrEmpty(param.CompleterTypeName))
                continue;

            var completerType = Type.GetType(param.CompleterTypeName, throwOnError: false);
            if (completerType is null) continue;

            // Key must match what MapCompletionHint produced: the simple type name.
            var key = completerType.Name;
            if (providers.Any(p => p.Name == key))
                continue;

            providers.Add(new RespectAdapter.CompletionProviderAdapter(
                host, completerType, pluginId, key));
        }
    }
}

// Build the application.
var app = new CommandLineApplication(registry, new ApplicationOptions
{
    Name = "rl",
    Handlers = handlers,
});

// Shell completion: bash/zsh/fish/powershell via `rl completion <shell>`.
app.AddCompletion(providers);

return await app.RunAsync(args);
