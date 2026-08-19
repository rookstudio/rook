using Re.Abi;
using Re.Cli;
using Re.Cli.App.InMemory;
using Re.Host;

// Composition root. The platform's real store/events/jobs/secret vault arrive in a later slice;
// until then the root wires the app-local in-memory implementations so the CLI runs stand-alone.
// Third-party plugin loading (manifests, signatures) is also a later slice — the root registers
// the built-in ReCli plugin only.

var host = new PluginHost(
    new AppStore(), new AppEvents(), new AppJobs(), new AppSecrets());

var context = new GameContextResolver();
host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host, context), TrustLevel.Trusted);
await host.BuildAsync();

var app = new CliApp(host);
return await app.RunAsync(args, CancellationToken.None);