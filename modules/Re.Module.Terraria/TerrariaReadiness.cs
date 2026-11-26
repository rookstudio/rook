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

    /// <summary>Terraria has no platform-managed instances or accounts, has Workshop mods, and
    /// delegates install and launch to Steam.</summary>
    internal static readonly LauncherGameCapabilities Capabilities = new()
    {
        HasMods = true,
        ExternalStore = "steam",
    };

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
                ? $"{(status.SteamClient.Running ? "Ready to play" : "Ready; start Steam to launch")}"
                    + $"; {enabled} of {status.Mods.Count} mods enabled"
                : status.ReadyToPlay
                    ? "Terraria is installed; install tModLoader to play modded"
                    : "Steam found; neither game app is installed";
        var next = !status.SteamFound
            ? "Install Steam, then run: rl terraria status"
            : status.Next;
        var (installState, installDetail) = InstallState(status);
        return new EcosystemReadinessReport(
            Id, DisplayName, status.SteamFound && tmodReady, summary, steps, next)
        {
            Capabilities = Capabilities,
            InstallState = installState,
            InstallDetail = installDetail,
        };
    }

    /// <summary>The state of the app the game would play next. An in-progress tModLoader install
    /// wins over a ready vanilla app because that is the surface's next action; once tModLoader is
    /// absent and no work is pending, the vanilla state is the useful evidence.</summary>
    private static (string State, string? Detail) InstallState(TerrariaStatus status)
    {
        if (!status.SteamFound)
            return (LauncherGameInstallState.Unavailable, "Steam");
        if (status.TModLoader.Installed)
            return (status.TModLoader.InstallState, "tModLoader");
        if (status.TModLoader.InstallState is
            LauncherGameInstallState.Queued
            or LauncherGameInstallState.Installing
            or LauncherGameInstallState.UpdatePending
            or LauncherGameInstallState.FilesCorrupt)
            return (status.TModLoader.InstallState, "tModLoader");
        return (status.Vanilla.InstallState, "Terraria");
    }
}
