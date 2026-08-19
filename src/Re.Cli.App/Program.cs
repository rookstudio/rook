using Re.Abi;
using Re.Cli;
using Re.Host;
using Re.Testing;

// Composition root. The platform's real store/events/jobs/secret vault arrive in a later slice;
// until then the root wires the in-memory implementations from Re.Testing so the CLI runs
// stand-alone. Third-party plugin loading (manifests, signatures) is also a later slice — the
// root registers the built-in ReCli plugin only.

var host = new PluginHost(
    new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());

var context = new GameContextResolver();
host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host, context), TrustLevel.Trusted);
await host.BuildAsync();

var app = new CliApp(host);
return await app.RunAsync(args, CancellationToken.None);