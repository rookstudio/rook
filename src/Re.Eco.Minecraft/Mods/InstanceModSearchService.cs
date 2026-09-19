using Re.Abi;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;
using ReLib.Mods.Abstractions.Models;
using ReLib.Mods.Abstractions.Providers;
using ReLib.Mods.Providers.Modrinth;

namespace Re.Eco.Minecraft.Mods;

/// <summary>Read-only mod discovery for one durable Minecraft instance.</summary>
internal sealed class InstanceModSearchService(
    MinecraftInstanceResolver instances,
    IModSearchProvider provider)
{
    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string instanceId,
        string query,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        var resolved = await instances.ResolveAsync(
            new EntityRef(MinecraftPlugin.Kind, instanceId),
            adoptLegacy: false,
            ct).ConfigureAwait(false);
        var loader = LoaderFacet(resolved.Instance);

        return await provider.SearchAsync(
            query,
            resolved.Instance.GameVersion,
            loader,
            ct).ConfigureAwait(false);
    }

    private static string LoaderFacet(MinecraftInstance instance)
    {
        if (instance.Loader is null)
            throw new ModSearchUnsupportedException(
                instance.Id,
                "Vanilla mod search is unsupported because provider results cannot prove Vanilla compatibility.");
        if (!string.Equals(instance.Loader.Uid, WellKnownUids.Fabric, StringComparison.Ordinal))
            throw new ModSearchUnsupportedException(
                instance.Id,
                $"Loader '{instance.Loader.Uid}' is unsupported for mod search.");
        return "fabric";
    }
}

/// <summary>
/// Projects ReLib Modrinth discovery metadata without promising installability, exact size,
/// dependency closure, or download authority.
/// </summary>
internal sealed class ReLibModrinthSearchProvider : IModSearchProvider
{
    private readonly IModProvider _provider;

    public ReLibModrinthSearchProvider(ModrinthModProvider provider)
        : this((IModProvider)provider)
    {
    }

    internal ReLibModrinthSearchProvider(IModProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.Source != ModSource.Modrinth)
            throw new ArgumentException("The search provider must be Modrinth.", nameof(provider));
        _provider = provider;
    }

    public string Provider => "modrinth";

    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var results = await _provider.SearchAsync(
            query,
            mcVersion: minecraftVersion,
            loader: loader,
            ct: ct).ConfigureAwait(false);

        return results.Select(result => new ModSearchHit(
            Provider,
            result.ProjectId,
            result.Name,
            result.Description)).ToArray();
    }
}

internal sealed class ModSearchUnsupportedException(string instanceId, string reason)
    : InvalidOperationException($"Mod search for instance '{instanceId}' is unsupported. {reason}");
