using Re.Cli.Commands.Product;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Mods;

namespace Re.Cli.App;

/// <summary>Supplies the installed-mod completer its candidates from one instance's durable mod
/// desired-state, described by enabled state. Lives in the composition root because only it sees
/// both the surface's completion port and the ecosystem's mod registry. Reads durable state only —
/// never a provider search.</summary>
internal sealed class MinecraftInstalledModListing(MinecraftModRegistry registry) : IInstalledModListing
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(
        string instanceId, CancellationToken ct)
    {
        try
        {
            var roots = await registry.ListAsync(instanceId, ct).ConfigureAwait(false);
            return roots
                .Select(root => new CompletionCandidate(
                    $"{root.Provider}:{root.ProjectId}", root.Enabled ? "enabled" : "disabled"))
                .ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A half-typed or unknown instance is not an error a keypress should surface.
            return [];
        }
    }
}
