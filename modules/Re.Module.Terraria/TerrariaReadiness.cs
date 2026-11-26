using Re.Eco.Terraria;
using Re.Product;

namespace Re.Module.Terraria;

/// <summary>First-run facts read from Steam manifests and tModLoader's save directory only. The
/// report never fetches metadata and never launches Steam.</summary>
internal sealed class TerrariaReadiness(TerrariaGame game) : IEcosystemReadiness
{
    internal const string EcosystemId = "eco:terraria";

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "Terraria";

    /// <inheritdoc />
    public async Task<EcosystemReadinessReport> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var tmodReady = status.TModLoaderPlayable;
        var enabled = status.Mods.Count(mod => mod.Enabled);
        var steps = new List<ReadinessStep>
        {
            new("Steam detected", status.SteamFound, null),
            new("Terraria installed", status.Vanilla.Installed,
                status.Vanilla.Installed
                    ? null
                    : TerrariaGame.InstallCommand(TerrariaEdition.Vanilla)),
            new("tModLoader installed", status.TModLoader.Installed,
                status.TModLoader.Installed
                    ? null
                    : TerrariaGame.InstallCommand(TerrariaEdition.TModLoader)),
            new("Ready to play", tmodReady,
                tmodReady ? null : TerrariaGame.PlayCommand(TerrariaEdition.TModLoader)),
        };
        var summary = !status.SteamFound
            ? "Steam was not found; Terraria is supported only through Steam"
            : tmodReady
                ? $"Ready to play; {enabled} of {status.Mods.Count} mods enabled"
                : status.ReadyToPlay
                    ? "Terraria is installed; install tModLoader to play modded"
                    : "Steam found; neither game app is installed";
        var next = !status.SteamFound
            ? "Install Steam, then run: rl terraria status"
            : status.Next;
        return new EcosystemReadinessReport(
            Id, DisplayName, status.SteamFound && tmodReady, summary, steps, next);
    }
}
