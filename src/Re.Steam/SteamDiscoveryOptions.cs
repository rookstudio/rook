namespace Re.Steam;

/// <summary>Inputs to Steam discovery. Every value is explicit so a test can describe a fake
/// machine without touching the real home directory.</summary>
public sealed record SteamDiscoveryOptions(
    string? Root = null,
    string? Home = null,
    string? XdgDataHome = null,
    string? ProgramFiles = null);
