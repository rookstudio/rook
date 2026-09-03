using Re.Abi;
using Re.Cli;
using Re.Cli.App.InMemory;
using Re.Host;
using Re.Sample.Foreign;
using Re.Sample.Managed;
using Re.Sample.Mods;
using Respect.CommandLine;

// Composition root. Respect.CommandLine replaces the hand-rolled CliApp orchestrator:
// parsing, routing, help, completion and shell scripts come from Respect; rendering
// stays in Re.Cli.UiKit. Third-party plugin loading (manifests, signatures) is a later
// slice — the root registers the built-in ReCli plugin and the sample ecosystems.
//
// Three samples on purpose, and they are the platform's own demonstration: ModsPlugin is an ordinary
// plugin, ManagedProfilePlugin owns its bytes and can therefore be reconciled, and ForeignTitlePlugin
// is the inconvenient one whose payload belongs to a store behind DRM. The kernel commands serve the
// second and say honestly that the third does not claim the verb.

var host = new PluginHost(
    new AppStore(), new AppEvents(), new AppJobs(), new AppSecrets());

var context = new GameContextResolver();
host.AddPlugin(PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host, context), TrustLevel.Trusted);
host.AddPlugin(ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed);
host.AddPlugin(ManagedProfilePlugin.Id, new ManagedProfilePlugin(), TrustLevel.Signed);
host.AddPlugin(ForeignTitlePlugin.Id, new ForeignTitlePlugin(), TrustLevel.Signed);
await host.BuildAsync();

// ── Respect.CommandLine setup ──────────────────────────────────────────────────

var app = ReCliApplication.Create(host, new ApplicationOptions { Name = "rl" });

return await app.RunAsync(args);
