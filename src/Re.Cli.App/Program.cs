using Re.Abi;
using Re.Cli;
using Re.Cli.App.InMemory;
using Re.Host;
using Re.Sample.Mods;

// Composition root. The platform's real store/events/jobs/secret vault arrive in a later slice;
// until then the root wires the app-local in-memory implementations so the CLI runs stand-alone.
// Third-party plugin loading (manifests, signatures) is also a later slice — the root registers
// the built-in ReCli plugin and a sample third-party plugin so the plugin machinery is exercised
// end to end: command dispatch and autosuggest through the shared UiKit registry.

var host = new PluginHost(
    new AppStore(), new AppEvents(), new AppJobs(), new AppSecrets());

var context = new GameContextResolver();
host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host, context), TrustLevel.Trusted);
host.AddPlugin(ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed);
await host.BuildAsync();

var app = new CliApp(host);
return await app.RunAsync(args, CancellationToken.None);