using Re.Host;

namespace Re.Cli;

/// <summary>Bundles the platform services a CLI command needs beyond <see cref="Re.Abi.IExecutionContext"/>:
/// the host (for installed plugins and extension-point validation) and the game-context resolver.
/// Registered into the built-in CLI plugin's container and injected into command constructors.</summary>
public sealed record CliCommandContext(PluginHost Host, GameContextResolver Resolver);