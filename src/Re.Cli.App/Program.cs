using Re.Abi;
using Re.Host;
using Re.Surface;
using Re.Surface.Spectre;
using Re.Testing;

// Composition root for the v0.3 command surface. The platform's real store/events/jobs/secret
// vault arrive in a later slice; until then the root wires the in-memory implementations from
// Re.Testing so the CLI runs stand-alone. Third-party plugin loading (manifests, signatures)
// is also a later slice — the root registers the built-in surface plugin only.

var host = new PluginHost(
    new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());

var context = new GameContextResolver();
host.AddPlugin(ReSurfacePlugin.PluginId, new ReSurfacePlugin(host, context), TrustLevel.Trusted);
await host.BuildAsync();

var registry = new RendererRegistry();
var app = new CliApp(
    host,
    new SpectreCommandLineParser(),
    new SpectreRenderer(registry),
    new JsonRenderer(),
    registry,
    context);

return await app.RunAsync(args, CancellationToken.None);