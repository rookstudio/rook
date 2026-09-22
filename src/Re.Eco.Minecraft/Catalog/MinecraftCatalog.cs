using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Catalog;

/// <summary>Builds product-facing Minecraft and loader catalogs from an injected metadata source.
/// Cache, offline, and network policy remain properties of that source.</summary>
internal sealed class MinecraftCatalog(IMetaSource source)
{
    private readonly IMetaSource _source = source ?? throw new ArgumentNullException(nameof(source));

    public async Task<IReadOnlyList<MinecraftVersionEntry>> ListVersionsAsync(
        CancellationToken ct = default)
    {
        var index = await _source.GetIndexAsync(ct).ConfigureAwait(false);

        return index
            .Where(component =>
                component.Kind == ComponentKind.Game
                && string.Equals(component.Uid, WellKnownUids.Minecraft, StringComparison.Ordinal))
            .Select(component => new MinecraftVersionEntry(
                component.Version,
                component.Name,
                component.ReleaseType,
                component.ReleaseTime,
                component.Recommended,
                Supported: true))
            .OrderByDescending(component => ParseTimestamp(component.ReleaseTime))
            .ThenByDescending(component => component.Version, VersionStringComparer.Instance)
            .ToArray();
    }

    public async Task<IReadOnlyList<MinecraftLoaderEntry>> ListLoadersAsync(
        string minecraftVersion,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        var index = await _source.GetIndexAsync(ct).ConfigureAwait(false);

        return index
            .Where(component => component.Kind == ComponentKind.Loader)
            .Where(component => IsCompatible(component, minecraftVersion))
            .Select(component => new MinecraftLoaderEntry(
                Profile(component.Uid),
                component.Uid,
                component.Version,
                component.Name,
                component.ReleaseType,
                component.ReleaseTime,
                component.Recommended,
                // Supported means the launcher installs and launches this loader through a ReLib
                // tier — every loader we map to a known profile qualifies; an unmapped uid (e.g.
                // Rift, with no metadata source) stays unsupported and hidden without
                // --include-unsupported.
                Supported: Profile(component.Uid) != MinecraftProfile.UnknownLoader))
            .OrderBy(component => component.Profile)
            .ThenByDescending(component => component.Recommended)
            .ThenByDescending(component => ParseTimestamp(component.ReleaseTime))
            .ThenByDescending(component => component.Version, VersionStringComparer.Instance)
            .ThenBy(component => component.Uid, StringComparer.Ordinal)
            .ToArray();
    }

    private static MinecraftProfile Profile(string uid) => uid switch
    {
        WellKnownUids.Fabric => MinecraftProfile.Fabric,
        WellKnownUids.Forge => MinecraftProfile.Forge,
        WellKnownUids.NeoForge => MinecraftProfile.NeoForge,
        WellKnownUids.Quilt => MinecraftProfile.Quilt,
        WellKnownUids.LiteLoader => MinecraftProfile.LiteLoader,
        _ => MinecraftProfile.UnknownLoader,
    };

    private static bool IsCompatible(MetaComponentRef candidate, string minecraftVersion)
    {
        if (candidate.McVersion is not null)
            return string.Equals(candidate.McVersion, minecraftVersion, StringComparison.Ordinal);

        if (candidate.McVersionRange is not null)
            return VersionRange.Contains(candidate.McVersionRange, minecraftVersion);

        return true;
    }

    private static DateTimeOffset ParseTimestamp(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed : DateTimeOffset.MinValue;
}
