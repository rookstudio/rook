namespace Re.Eco.Minecraft.Catalog;

/// <summary>A read-only Minecraft metadata catalog exposed to the shipping composition root.</summary>
internal interface IMinecraftVersionCatalog
{
    /// <summary>Lists Minecraft game versions from the plugin's configured metadata source.</summary>
    Task<IReadOnlyList<MinecraftVersionInfo>> ListVersionsAsync(
        CancellationToken ct = default);

    /// <summary>Lists loader versions compatible with one Minecraft version.</summary>
    Task<IReadOnlyList<MinecraftLoaderInfo>> ListLoadersAsync(
        string minecraftVersion,
        CancellationToken ct = default);
}

/// <summary>Metadata describing one Minecraft game version.</summary>
internal sealed record MinecraftVersionInfo(
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>Metadata describing one loader version and its product support state.</summary>
internal sealed record MinecraftLoaderInfo(
    string Loader,
    string Uid,
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>Safe facade over the catalog created from a plugin's exact metadata source.</summary>
internal sealed class MinecraftVersionCatalog(MinecraftCatalog catalog) : IMinecraftVersionCatalog
{
    public async Task<IReadOnlyList<MinecraftVersionInfo>> ListVersionsAsync(
        CancellationToken ct = default) =>
        (await catalog.ListVersionsAsync(ct).ConfigureAwait(false))
        .Select(entry => new MinecraftVersionInfo(
            entry.Version,
            entry.Name,
            entry.ReleaseType,
            entry.ReleaseTime,
            entry.Recommended,
            entry.Supported))
        .ToArray();

    public async Task<IReadOnlyList<MinecraftLoaderInfo>> ListLoadersAsync(
        string minecraftVersion,
        CancellationToken ct = default) =>
        (await catalog.ListLoadersAsync(minecraftVersion, ct).ConfigureAwait(false))
        .Select(entry => new MinecraftLoaderInfo(
            LoaderName(entry.Profile),
            entry.Uid,
            entry.Version,
            entry.Name,
            entry.ReleaseType,
            entry.ReleaseTime,
            entry.Recommended,
            entry.Supported))
        .ToArray();

    private static string LoaderName(MinecraftProfile profile) => profile switch
    {
        MinecraftProfile.Fabric => "fabric",
        MinecraftProfile.Forge => "forge",
        MinecraftProfile.NeoForge => "neoforge",
        MinecraftProfile.Quilt => "quilt",
        _ => "unknown",
    };
}
