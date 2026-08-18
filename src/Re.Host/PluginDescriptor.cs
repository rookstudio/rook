using Re.Abi;

namespace Re.Host;

/// <summary>Read-only snapshot of an installed plugin, for CLI and help surfaces (e.g.
/// <c>rl plugin list</c>). Lives in Re.Host, not Re.Abi — the broker's own admin view, not a
/// plugin-facing contract.</summary>
public sealed record PluginDescriptor(PluginId Id, PluginState State, TrustLevel Trust);