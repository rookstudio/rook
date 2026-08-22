using Re.Abi;
using Re.Cli;
using Re.Cli.App.InMemory;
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

var app = ReCliApplication.Create(host, new ApplicationOptions { Name = "rl" });

return await app.RunAsync(args);
