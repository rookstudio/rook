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

// Every registration goes through PlatformTrust.Clamp, never straight to AddPlugin: the host takes
// the caller's word for a trust tier, so the root is the last place a wrong claim can be bounded. An
// ecosystem that asked for Trusted here would silently get Signed, which is the answer the target
// model's success sign requires — no ecosystem needs the tier at all.
void Add(PluginId id, IPlugin plugin, TrustLevel claimed)
    => host.AddPlugin(id, plugin, PlatformTrust.Clamp(id, claimed));

Add(PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
Add(ReCliPlugin.PluginId, new ReCliPlugin(host, context), TrustLevel.Trusted);
Add(ModsPlugin.Id, new ModsPlugin(), TrustLevel.Signed);
Add(ManagedProfilePlugin.Id, new ManagedProfilePlugin(), TrustLevel.Signed);
Add(ForeignTitlePlugin.Id, new ForeignTitlePlugin(), TrustLevel.Signed);
await host.BuildAsync();

// ── Respect.CommandLine setup ──────────────────────────────────────────────────

var app = ReCliApplication.Create(host, new ApplicationOptions { Name = "rl" });

return await app.RunAsync(args);
