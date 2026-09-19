using Re.Cli.Commands.Product;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;

namespace Re.Cli.App;

/// <summary>Supplies the instance completer its candidates from live durable state, described the
/// way a person reads them: name, Minecraft version, loader, and a note on the selected one. Lives
/// in the composition root because only it sees both the surface's completion port and the
/// ecosystem's instance registry.</summary>
internal sealed class MinecraftInstanceListing(MinecraftInstanceRegistry registry) : IInstanceListing
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var selected = await registry.SelectedAsync(ct).ConfigureAwait(false);
        var all = await registry.ListAsync(ct).ConfigureAwait(false);
        return all
            .OrderBy(instance => instance.Id, StringComparer.Ordinal)
            .Select(instance => new CompletionCandidate(instance.Id, Describe(instance, selected?.Id)))
            .ToArray();
    }

    private static string Describe(MinecraftInstance instance, string? selectedId)
    {
        var description = $"{instance.DisplayName} — Minecraft {instance.GameVersion}";
        if (instance.Loader is { } loader)
            description += $" + Fabric {loader.Version}";
        if (instance.Id == selectedId)
            description += " (selected)";
        return description;
    }
}
