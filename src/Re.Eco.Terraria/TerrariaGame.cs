using Re.Steam;

namespace Re.Eco.Terraria;

/// <summary>The Steam-only game boundary. There is deliberately no fallback executable: Terraria
/// and tModLoader must be installed and started through the Steam client so Workshop content,
/// updates and the client's own session remain authoritative.</summary>
public sealed class TerrariaGame(
    TerrariaLayout layout,
    SteamEnvironment? environment,
    SteamClient? steam,
    TerrariaMods mods)
{
    /// <summary>The save/mod layout this game reads.</summary>
    public TerrariaLayout Layout { get; } = layout;

    /// <summary>The Steam installation, or null when Steam is absent.</summary>
    public SteamEnvironment? Environment { get; } = environment;

    /// <summary>Reads only local Steam manifests and mod files; no network and no writes.</summary>
    public async Task<TerrariaStatus> StatusAsync(CancellationToken ct)
    {
        var modList = await mods.ListAsync(ct).ConfigureAwait(false);
        return new TerrariaStatus(
            Environment is not null,
            Environment?.Root,
            Environment?.ClientState ?? SteamClientState.NotRunning("Steam is not installed."),
            Environment?.Session ?? SteamSessionState.Unknown("Steam is not installed."),
            Environment?.Ownership ?? SteamOwnershipState.Unknown,
            App(TerrariaEdition.Vanilla),
            App(TerrariaEdition.TModLoader),
            Layout,
            modList);
    }

    /// <summary>Opens Steam's install flow. For tModLoader it also requests vanilla Terraria,
    /// because tModLoader is an add-on app that needs the base game files.</summary>
    public async Task<TerrariaActionResult> InstallAsync(
        TerrariaEdition edition,
        bool allowLaunch,
        CancellationToken ct)
    {
        var app = App(edition);
        if (app.Installed && (edition == TerrariaEdition.Vanilla || App(TerrariaEdition.Vanilla).Installed))
        {
            return new TerrariaActionResult(
                true, false, edition, "install", null, null, null);
        }
        if (Environment is null || steam is null)
        {
            return TerrariaActionResult.Refuse(
                edition, "install",
                "Steam was not found. This game is supported only through Steam.");
        }
        if (!allowLaunch)
        {
            return TerrariaActionResult.Describe(
                edition, "install", InstallCommand(edition));
        }

        var results = new List<SteamCommandResult>();
        if (!App(TerrariaEdition.Vanilla).Installed)
            results.Add(await steam.InstallAsync(TerrariaSteam.VanillaAppId, ct)
                .ConfigureAwait(false));
        if (edition == TerrariaEdition.TModLoader && !app.Installed)
            results.Add(await steam.InstallAsync(TerrariaSteam.TModLoaderAppId, ct)
                .ConfigureAwait(false));

        var failed = results.FirstOrDefault(result => !result.AwaitingSteam);
        if (failed is not null)
        {
            return new TerrariaActionResult(
                false, false, edition, "install", InstallCommand(edition),
                string.IsNullOrWhiteSpace(failed.Error) ? failed.Output : failed.Error,
                failed);
        }
        return new TerrariaActionResult(
            results.Count > 0 && results.All(result => result.AwaitingSteam),
            false, edition, "install", null, null,
            results.LastOrDefault());
    }

    /// <summary>Asks Steam to start the selected app. Steam owns the game process; this returns as
    /// soon as the client accepts the request.</summary>
    public async Task<TerrariaActionResult> LaunchAsync(
        TerrariaEdition edition,
        bool allowLaunch,
        IReadOnlyList<string>? arguments,
        CancellationToken ct)
    {
        var app = App(edition);
        if (!app.Installed
            || (edition == TerrariaEdition.TModLoader
                && !App(TerrariaEdition.Vanilla).Installed))
        {
            return TerrariaActionResult.Refuse(
                edition, "play",
                edition == TerrariaEdition.TModLoader
                    && !App(TerrariaEdition.Vanilla).Installed
                        ? "tModLoader needs the vanilla Terraria app files; Steam has not installed "
                            + "Terraria."
                        : $"{TerrariaSteam.DisplayName(edition)} is not installed in Steam.",
                InstallCommand(TerrariaEdition.TModLoader));
        }
        if (Environment is null || steam is null)
        {
            return TerrariaActionResult.Refuse(
                edition, "play",
                "Steam was not found. This game is supported only through Steam.");
        }
        if (!allowLaunch)
        {
            return TerrariaActionResult.Describe(
                edition, "play", PlayCommand(edition));
        }

        var result = await steam.LaunchAsync(
            TerrariaSteam.AppId(edition), arguments, ct).ConfigureAwait(false);
        var accepted = result.AwaitingSteam;
        return new TerrariaActionResult(
            accepted,
            false,
            edition,
            "play",
            null,
            accepted
                ? null
                : string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error,
            result)
        {
            LaunchOutcome = accepted
                ? TerrariaLaunchOutcome.ExternalHandoff
                : TerrariaLaunchOutcome.Refused,
        };
    }

    /// <summary>The exact install request for an edition.</summary>
    public static string InstallCommand(TerrariaEdition edition) =>
        $"rl terraria install --edition {Token(edition)} --allow-launch";

    /// <summary>The exact Play request for an edition.</summary>
    public static string PlayCommand(TerrariaEdition edition) =>
        $"rl terraria play --edition {Token(edition)} --allow-launch";

    /// <summary>The CLI token for an edition, matching Respect's lowercase enum names.</summary>
    public static string Token(TerrariaEdition edition) =>
        edition == TerrariaEdition.Vanilla ? "vanilla" : "tmodloader";

    private TerrariaApp App(TerrariaEdition edition)
    {
        var id = TerrariaSteam.AppId(edition);
        var app = Environment?.FindApp(id);
        var installed = app?.FullyInstalled == true;
        return new TerrariaApp(
            edition,
            id,
            TerrariaSteam.DisplayName(edition),
            installed,
            app?.InstallDirectory,
            app?.BuildId,
            app?.LastUpdated,
            app?.InstallState
                ?? (Environment is null
                    ? SteamInstallState.Unavailable
                    : SteamInstallState.NotInstalled),
            app?.StateFlags ?? 0);
    }
}
