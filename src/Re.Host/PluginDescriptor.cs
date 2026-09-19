using Re.Abi;

namespace Re.Host;

/// <summary>Read-only snapshot of an installed plugin for CLI and help surfaces; the broker's admin view, not a plugin-facing contract.</summary>
public sealed record PluginDescriptor(PluginId Id, PluginState State, TrustLevel Trust);