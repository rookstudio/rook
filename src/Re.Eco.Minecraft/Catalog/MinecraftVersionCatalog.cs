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

    /// <summary>Reaches the metadata source for its current index and drops the on-disk index the
    /// engine's install and launch paths revalidate against, so a version published since the last
    /// fetch is picked up on the next operation rather than after the cache lifetime lapses. The
    /// live read happens first: a source that cannot be reached fails the refresh before the cached
    /// index is touched, so an installed instance stays launchable offline.</summary>
    Task<CatalogRefreshResult> RefreshAsync(CancellationToken ct = default);
}

/// <summary>What a catalog refresh reached and invalidated.</summary>
internal sealed record CatalogRefreshResult(int VersionCount, bool IndexCacheCleared);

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
internal sealed class MinecraftVersionCatalog(MinecraftCatalog catalog, string metadataCache)
    : IMinecraftVersionCatalog
{
    // The engine's disk cache (ReLibClientFactory) writes the source index here under this exact
    // name. Refresh drops this one file and nothing else: a pinned component is immutable, so the
    // 30-day component entries never go stale, and only the index gains new versions.
    private const string IndexCacheFile = "index.json";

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

    public async Task<CatalogRefreshResult> RefreshAsync(CancellationToken ct = default)
    {
        // Reach the source first. This is the read that fails when there is no network, and it must
        // fail before the cached index is dropped — dropping it and then failing would leave a
        // slower launcher, not a broken one, but there is no reason to pay even that.
        var versions = await catalog.ListVersionsAsync(ct).ConfigureAwait(false);

        var cleared = false;
        var indexFile = Path.Combine(metadataCache, IndexCacheFile);
        try
        {
            if (File.Exists(indexFile))
            {
                File.Delete(indexFile);
                cleared = true;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A cache that will not clear leaves the launcher no worse than before the refresh: the
            // next operation revalidates on its own lifetime. The live read already proved the
            // source is reachable, so the refresh reports the versions it saw and that the stale
            // index outlived the attempt rather than failing outright.
            cleared = false;
        }

        return new CatalogRefreshResult(versions.Count, cleared);
    }

    private static string LoaderName(MinecraftProfile profile) => profile switch
    {
        MinecraftProfile.Fabric => "fabric",
        MinecraftProfile.Forge => "forge",
        MinecraftProfile.NeoForge => "neoforge",
        MinecraftProfile.Quilt => "quilt",
        MinecraftProfile.LiteLoader => "liteloader",
        _ => "unknown",
    };
}
