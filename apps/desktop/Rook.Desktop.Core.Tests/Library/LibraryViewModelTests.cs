using FluentAssertions;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

public sealed class LibraryViewModelTests
{
    [Fact]
    public async Task Store_game_shows_exact_support_and_optional_integrations_before_install()
    {
        var card = LibraryTestData.Card("store:42") with
        {
            Source = GameCardSources.Store, ExternalIdentity = new GameExternalIdentity("store-app", "42"),
        };
        var support = LibraryTestData.GameOffer("game-a", tags: ["store-app.42"]);
        var addon = LibraryTestData.ExtensionOffer("tools") with
        {
            Group = "providers", Dependencies = [new ModuleOfferDependency("game-a", "*")],
        };
        var optional = LibraryTestData.ExtensionOffer("login") with { Group = "accounts", Tags = ["game.game-a"] };
        var script = new ScriptedLibraryApi([card], [], [addon, optional, support,
            LibraryTestData.GameOffer("wrong", tags: ["store-app.420"])]);
        using var library = new LibraryViewModel(script.Api);
        await library.EnsureLoadedAsync();
        library.IntegrationsFor(card).Select(o => o.Id).Should().Equal("game-a", "tools", "login");
        library.IntegrationsFor(card with { ExternalIdentity = new GameExternalIdentity("other", "42") })
            .Should().BeEmpty();
    }

    [Fact]
    public void Discovery_matches_capabilities_in_both_directions_without_implying_installation()
    {
        var first = LibraryTestData.GameOffer("engine", tags: ["accepts.session", "store-app.1"]);
        var second = LibraryTestData.GameOffer("other", tags: ["accepts.session", "store-app.2"]);
        var broker = LibraryTestData.ExtensionOffer("broker") with { DisplayName = "Account broker" };
        var provider = LibraryTestData.ExtensionOffer("login") with
        {
            Tags = ["provides.session", "game.engine"],
            Dependencies = [new ModuleOfferDependency("broker", "*")],
        };
        var unrelated = provider with { Id = "other-login", Tags = ["provides.session-beta"] };
        var catalog = new ModuleCatalog([first, second, broker, provider, unrelated], []);
        var a = LibraryTestData.Card("store:1", "One") with
        {
            Source = GameCardSources.Store, ExternalIdentity = new GameExternalIdentity("store-app", "1"),
        };
        var b = a with { GameId = "store:2", DisplayName = "Two", ExternalIdentity = new GameExternalIdentity("store-app", "2") };
        catalog.ForGame(a).Should().Equal(first, provider);
        catalog.GamesForOffers([a, b])["login"].Should().Equal("One", "Two");
        catalog.MissingRequirements(provider).Should().Equal("Account broker");
        catalog.MissingRequirements(first).Should().BeEmpty();
        catalog.Dependents("broker").Should().Equal(provider, unrelated);
    }

    [Fact]
    public void Declared_owner_wins_over_similarly_named_module_and_works_without_a_registry_entry()
    {
        var owner = LibraryTestData.Module("owner", games: [new ModuleGameContribution("eco:sample", "Sample")]);
        var addon = LibraryTestData.ExtensionOffer("addon") with { Dependencies = [new ModuleOfferDependency("owner", "*")] };
        var catalog = new ModuleCatalog([LibraryTestData.GameOffer("sample"), addon], [owner]);
        var game = LibraryTestData.Card("sample") with { Source = GameCardSources.Module };
        catalog.ForGame(game).Should().Equal(addon);
        catalog.MissingRequirements(addon).Should().BeEmpty();
        catalog.ForGame(game with { Source = GameCardSources.Store }).Should().BeEmpty();
    }

    [Fact]
    public async Task Combines_installed_cards_with_signed_game_offers_and_partitions_available()
    {
        var rimCard = LibraryTestData.Card(
            "eco:rimworld",
            displayName: "RimWorld",
            facts: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["source"] = "steam-scan",
                ["region"] = "eu",
            });
        var soloCard = LibraryTestData.Card("eco:solo", displayName: "Solo Game");
        var rimModule = LibraryTestData.Module(
            "rimworld",
            version: "0.1.0",
            games:
            [
                LibraryTestData.Contribution(
                    "eco:rimworld",
                    "RimWorld",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["steam"] = "294100" },
                    executable: "RimWorldLinux",
                    roots: ["games/rimworld"],
                    tools: ["rcon"]),
            ]);
        var rimOffer = LibraryTestData.GameOffer(
            "rimworld",
            version: "0.3.0",
            installed: true,
            installedVersion: "0.1.0",
            updateAvailable: true,
            tags: ["mods", "load-order"],
            triggers: ["app-installed:steam"],
            displayName: "RimWorld Registry",
            dependencies: [new ModuleOfferDependency("accounts", "*")]);
        var minecraftOffer = LibraryTestData.GameOffer(
            "minecraft",
            version: "0.4.0",
            displayName: "Minecraft",
            tags: ["java"],
            triggers: ["app-installed:discord"]);
        var script = new ScriptedLibraryApi(
            [rimCard, soloCard],
            [
                rimModule,
                LibraryTestData.Module(
                    "accounts",
                    kind: ModuleKinds.Extension,
                    games: []),
            ],
            [rimOffer, minecraftOffer, LibraryTestData.ExtensionOffer("accounts")]);
        using var library = new LibraryViewModel(script.Api);

        await library.EnsureLoadedAsync();

        library.HasLoaded.Should().BeTrue();
        library.IsLoading.Should().BeFalse();
        library.IsRefreshing.Should().BeFalse();
        library.IsEmpty.Should().BeFalse();
        library.HasNoMatches.Should().BeFalse();
        library.Error.Should().BeNull();
        library.RegistryError.Should().BeNull();
        library.Stamp.Should().Be(LibraryTestData.DefaultStamp);
        library.CatalogGeneration.Should().Be("gen-1");
        library.StateRevision.Should().Be(0);
        library.DaemonEpoch.Should().Be("epoch-1");
        library.ObservedAt.Should().Be(WorkspaceTestData.At);
        library.Diagnostics.Should().BeEmpty();
        script.LastOverviewQuery.Should().Be(
            new OverviewQuery(false, true) { IncludeSurfaces = true });
        script.LastModulesQuery!.IncludeHealth.Should().BeFalse();
        script.LastModulesQuery.Page!.Limit.Should().Be(50);
        script.LastModulesQuery.Page.Cursor.Should().BeNull();
        script.LastRegistryQuery!.Refresh.Should().BeFalse();
        script.LastRegistryQuery.Page!.Limit.Should().Be(50);
        script.LastRegistryQuery.Page.Cursor.Should().BeNull();
        script.OverviewCalls.Should().Be(1);
        script.ModuleCalls.Should().Be(1);
        script.RegistryCalls.Should().Be(1);

        library.AllRows.Select(row => row.Key).Should().Equal(
            "game:eco:rimworld",
            "game:eco:solo",
            "offer:minecraft");
        library.Rows.Select(row => row.Key).Should().Equal(
            "game:eco:rimworld",
            "game:eco:solo",
            "offer:minecraft");
        library.InstalledGames.Select(row => row.Key).Should().Equal(
            "game:eco:rimworld",
            "game:eco:solo");
        library.AvailableGames.Select(row => row.Key).Should().Equal("offer:minecraft");
        library.AllRows.Should().NotContain(row =>
            row.OfferId == "accounts" || row.ModuleId == "accounts");

        var rimRow = library.InstalledGames[0];
        rimRow.Section.Should().Be(LibraryGameSection.Installed);
        rimRow.IsInstalled.Should().BeTrue();
        rimRow.IsAvailable.Should().BeFalse();
        rimRow.IsInstalledOfferOnly.Should().BeFalse();
        rimRow.GameId.Should().Be("eco:rimworld");
        rimRow.ModuleId.Should().Be("rimworld");
        rimRow.OfferId.Should().Be("rimworld");
        rimRow.NavigationGameId.Should().Be("eco:rimworld");
        rimRow.InstallModuleId.Should().Be("rimworld");
        rimRow.DisplayName.Should().Be("RimWorld");
        rimRow.Summary.Should().Be("ready");
        rimRow.UpdateAvailable.Should().BeTrue();
        rimRow.Suggested.Should().BeFalse();
        rimRow.MatchedTriggers.Should().BeEmpty();
        rimRow.InstalledVersion.Should().Be("0.1.0");
        rimRow.OfferedVersion.Should().Be("0.3.0");
        rimRow.Tags.Should().Equal("mods", "load-order");
        rimRow.GameId.Should().Be(rimCard.GameId);
        rimRow.Game.Should().NotBeNull();
        rimRow.Game!.DisplayName.Should().Be("RimWorld");
        rimRow.Module.Should().NotBeNull();
        rimRow.Module!.Id.Should().Be("rimworld");
        rimRow.Offer.Should().NotBeNull();
        rimRow.Offer!.Id.Should().Be("rimworld");
        rimRow.Offer.Installed.Should().BeTrue();
        rimRow.Offer.InstalledVersion.Should().Be("0.1.0");
        rimRow.ContributionFacts["source"].Should().Be("steam-scan");
        rimRow.ContributionFacts["region"].Should().Be("eu");
        rimRow.ContributionFacts["game.id"].Should().Be("eco:rimworld");
        rimRow.ContributionFacts["game.name"].Should().Be("RimWorld");
        rimRow.ContributionFacts["store.steam"].Should().Be("294100");
        rimRow.ContributionFacts["executable"].Should().Be("RimWorldLinux");
        rimRow.ContributionFacts["roots"].Should().Be("games/rimworld");
        rimRow.ContributionFacts["tools"].Should().Be("rcon");
        rimRow.ContributionFacts["module.id"].Should().Be("rimworld");
        rimRow.ContributionFacts["offer.group"].Should().Be("games");
        rimRow.ContributionFacts["offer.platforms"].Should().Be("linux");
        rimRow.ContributionFacts["offer.dependency.accounts"].Should().Be("*");

        var soloRow = library.InstalledGames[1];
        soloRow.GameId.Should().Be("eco:solo");
        soloRow.DisplayName.Should().Be("Solo Game");
        soloRow.Module.Should().BeNull();
        soloRow.Offer.Should().BeNull();
        soloRow.ModuleId.Should().BeNull();
        soloRow.OfferId.Should().BeNull();
        soloRow.UpdateAvailable.Should().BeFalse();
        soloRow.ContributionFacts["source"].Should().Be("test");

        var minecraftRow = library.AvailableGames[0];
        minecraftRow.Section.Should().Be(LibraryGameSection.Available);
        minecraftRow.IsInstalled.Should().BeFalse();
        minecraftRow.IsAvailable.Should().BeTrue();
        minecraftRow.HasGameCard.Should().BeFalse();
        minecraftRow.Game.Should().BeNull();
        minecraftRow.Module.Should().BeNull();
        minecraftRow.GameId.Should().BeNull();
        minecraftRow.NavigationGameId.Should().BeNull();
        minecraftRow.ModuleId.Should().Be("minecraft");
        minecraftRow.OfferId.Should().Be("minecraft");
        minecraftRow.InstallModuleId.Should().Be("minecraft");
        minecraftRow.DisplayName.Should().Be("Minecraft");
        minecraftRow.Summary.Should().Be("A registry offer.");
        minecraftRow.UpdateAvailable.Should().BeFalse();
        minecraftRow.Suggested.Should().BeFalse();
        minecraftRow.Tags.Should().Equal("java");
        minecraftRow.Offer.Should().NotBeNull();
        minecraftRow.Offer!.Installed.Should().BeFalse();
        minecraftRow.Offer.InstalledVersion.Should().BeNull();
        minecraftRow.ContributionFacts["offer.platforms"].Should().Be("linux");
    }

    [Fact]
    public async Task Maps_offer_module_and_game_ids_by_contribution_and_eco_alias_rule()
    {
        var script = new ScriptedLibraryApi(
            [
                LibraryTestData.Card("eco:rimworld", displayName: "RimWorld"),
                LibraryTestData.Card("eco:sample", displayName: "Sample"),
                LibraryTestData.Card("eco:short", displayName: "Short"),
                LibraryTestData.Card("eco:minecraft", displayName: "Minecraft"),
                LibraryTestData.Card("eco:unmatched", displayName: "Unmatched"),
            ],
            [
                LibraryTestData.Module("rimworld"),
                LibraryTestData.Module(
                    "sample-game",
                    games: [LibraryTestData.Contribution("eco:sample", "Sample")]),
                LibraryTestData.Module(
                    "short",
                    games: [LibraryTestData.Contribution("short", "Short")]),
                LibraryTestData.Module(
                    "minecraft",
                    games: []),
                LibraryTestData.Module(
                    "installed-only",
                    games: [LibraryTestData.Contribution("eco:installed-only", "Installed Only")]),
            ],
            [
                LibraryTestData.GameOffer("rimworld", installed: true, installedVersion: "0.1.0"),
                LibraryTestData.GameOffer("sample-game", installed: true, installedVersion: "0.1.0"),
                LibraryTestData.GameOffer("eco:sample"),
                LibraryTestData.GameOffer("short", installed: true, installedVersion: "0.1.0"),
                LibraryTestData.GameOffer("minecraft", installed: true, installedVersion: "0.1.0"),
                LibraryTestData.GameOffer("installed-only", installed: true, installedVersion: "0.1.0"),
                LibraryTestData.GameOffer("orphan-offer", displayName: "Orphan Offer"),
            ]);
        using var library = new LibraryViewModel(script.Api);

        await library.EnsureLoadedAsync();

        library.Error.Should().BeNull();
        library.InstalledGames.Select(row => row.Key).Should().Equal(
            "game:eco:rimworld",
            "game:eco:sample",
            "game:eco:short",
            "game:eco:minecraft",
            "game:eco:unmatched",
            "offer:installed-only");
        library.AvailableGames.Select(row => row.OfferId).Should().Equal("orphan-offer");
        library.AvailableGames.Should().NotContain(row => row.OfferId == "eco:sample");
        library.AllRows.Should().NotContain(row => row.OfferId == "eco:sample");

        var rimworld = library.InstalledGames[0];
        rimworld.GameId.Should().Be("eco:rimworld");
        rimworld.ModuleId.Should().Be("rimworld");
        rimworld.OfferId.Should().Be("rimworld");
        rimworld.Offer!.Installed.Should().BeTrue();
        rimworld.ContributionFacts["game.id"].Should().Be("eco:rimworld");

        var sample = library.InstalledGames[1];
        sample.GameId.Should().Be("eco:sample");
        sample.ModuleId.Should().Be("sample-game");
        sample.OfferId.Should().Be("sample-game");
        sample.Module!.Id.Should().Be("sample-game");
        sample.ContributionFacts["game.id"].Should().Be("eco:sample");

        var shortAlias = library.InstalledGames[2];
        shortAlias.GameId.Should().Be("eco:short");
        shortAlias.ModuleId.Should().Be("short");
        shortAlias.OfferId.Should().Be("short");
        shortAlias.ContributionFacts["game.id"].Should().Be("short");

        var minecraft = library.InstalledGames[3];
        minecraft.GameId.Should().Be("eco:minecraft");
        minecraft.ModuleId.Should().Be("minecraft");
        minecraft.OfferId.Should().Be("minecraft");
        minecraft.Module!.Id.Should().Be("minecraft");
        minecraft.ContributionFacts.Should().NotContainKey("game.id");

        var unmatched = library.InstalledGames[4];
        unmatched.GameId.Should().Be("eco:unmatched");
        unmatched.Module.Should().BeNull();
        unmatched.Offer.Should().BeNull();
        unmatched.ModuleId.Should().BeNull();
        unmatched.OfferId.Should().BeNull();

        var installedOnly = library.InstalledGames[5];
        installedOnly.IsInstalled.Should().BeTrue();
        installedOnly.IsInstalledOfferOnly.Should().BeTrue();
        installedOnly.Game.Should().BeNull();
        installedOnly.GameId.Should().Be("eco:installed-only");
        installedOnly.ModuleId.Should().Be("installed-only");
        installedOnly.OfferId.Should().Be("installed-only");
        installedOnly.Offer!.Installed.Should().BeTrue();
        installedOnly.ContributionFacts["game.id"].Should().Be("eco:installed-only");

        var orphan = library.AvailableGames[0];
        orphan.DisplayName.Should().Be("Orphan Offer");
        orphan.GameId.Should().BeNull();
        orphan.ModuleId.Should().Be("orphan-offer");
        orphan.OfferId.Should().Be("orphan-offer");
        orphan.IsInstalled.Should().BeFalse();

        library.SelectGame("ECO:installed-only");
        library.SelectedRowKey.Should().Be("offer:installed-only");
        library.SelectedRow.Should().NotBeNull();
        library.SelectedRow!.IsInstalledOfferOnly.Should().BeTrue();
        library.SelectedGame.Should().BeNull();
        library.SelectedGameId.Should().Be("eco:installed-only");
        library.SelectedModuleId.Should().Be("installed-only");
    }

    [Fact]
    public async Task Installed_cards_load_modules_with_empty_registry_for_mapping_facts()
    {
        var script = new ScriptedLibraryApi(
            [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld")],
            [
                LibraryTestData.Module(
                    "rimworld",
                    games:
                    [
                        LibraryTestData.Contribution(
                            "eco:rimworld",
                            "RimWorld",
                            new Dictionary<string, string>(StringComparer.Ordinal) { ["steam"] = "294100" },
                            executable: "RimWorldLinux"),
                    ]),
            ],
            []);
        using var library = new LibraryViewModel(script.Api);

        await library.EnsureLoadedAsync();

        library.Error.Should().BeNull();
        library.HasLoaded.Should().BeTrue();
        script.OverviewCalls.Should().Be(1);
        script.RegistryCalls.Should().Be(1);
        script.ModuleCalls.Should().Be(1);
        script.LastModulesQuery!.IncludeHealth.Should().BeFalse();
        library.AvailableGames.Should().BeEmpty();
        library.InstalledGames.Should().ContainSingle();
        var row = library.InstalledGames[0];
        row.Module.Should().NotBeNull();
        row.Module!.Id.Should().Be("rimworld");
        row.ModuleId.Should().Be("rimworld");
        row.Offer.Should().BeNull();
        row.ContributionFacts["game.id"].Should().Be("eco:rimworld");
        row.ContributionFacts["store.steam"].Should().Be("294100");
        row.ContributionFacts["executable"].Should().Be("RimWorldLinux");
    }

    [Fact]
    public async Task Late_load_commit_does_not_overwrite_newer_trigger_refresh_snapshot()
    {
        var source = new MutableTriggerSource();
        source.Triggers.Add("app-installed:steam");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi();
        api.GetOverview = async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct).ConfigureAwait(false);
            return LibraryTestData.Overview([]);
        };
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage(
            [
                LibraryTestData.GameOffer("steam-game", triggers: ["app-installed:steam"]),
                LibraryTestData.GameOffer("discord-game", triggers: ["app-installed:discord"]),
            ]));
        };
        api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage([]));
        };
        using var library = new LibraryViewModel(
            api,
            activeTriggerSource: source);
        var load = library.EnsureLoadedAsync();
        try
        {
            await started.Task.TimeoutAsync();
            source.Triggers.Clear();
            source.Triggers.Add("app-installed:discord");
            library.RefreshTriggers();
            library.ActiveTriggers.Should().Equal("app-installed:discord");
            release.TrySetResult();
            await load.TimeoutAsync();
        }
        finally
        {
            release.TrySetResult();
        }

        library.Error.Should().BeNull();
        library.HasLoaded.Should().BeTrue();
        source.Reads.Should().Be(2);
        library.ActiveTriggers.Should().Equal("app-installed:discord");
        library.AvailableGames.Single(row => row.OfferId == "steam-game").Suggested.Should().BeFalse();
        var discord = library.AvailableGames.Single(row => row.OfferId == "discord-game");
        discord.Suggested.Should().BeTrue();
        discord.MatchedTriggers.Should().Equal("app-installed:discord");
    }

    [Fact]
    public async Task Exact_ordinal_contribution_and_module_matches_outrank_case_and_eco_aliases()
    {
        var script = new ScriptedLibraryApi(
            [
                LibraryTestData.Card("eco:game", displayName: "Case Card"),
                LibraryTestData.Card("eco:target", displayName: "Module Alias Card"),
                LibraryTestData.Card("eco:ambiguous", displayName: "Ambiguous Card"),
            ],
            [
                LibraryTestData.Module(
                    "alias-case",
                    games: [LibraryTestData.Contribution("ECO:GAME", "Alias Case")]),
                LibraryTestData.Module(
                    "exact-case",
                    games: [LibraryTestData.Contribution("eco:game", "Exact Case")]),
                LibraryTestData.Module("target", games: []),
                LibraryTestData.Module("eco:target", games: []),
                LibraryTestData.Module(
                    "ambiguous-a",
                    games: [LibraryTestData.Contribution("eco:ambiguous", "A")]),
                LibraryTestData.Module(
                    "ambiguous-b",
                    games: [LibraryTestData.Contribution("eco:ambiguous", "B")]),
                LibraryTestData.Module("OFFER", games: []),
                LibraryTestData.Module("offer", games: []),
            ],
            [LibraryTestData.GameOffer("offer", installed: true, installedVersion: "0.1.0")]);
        using var library = new LibraryViewModel(script.Api);

        await library.EnsureLoadedAsync();

        library.Error.Should().BeNull();
        var caseCard = library.InstalledGames.Single(row => row.GameId == "eco:game");
        caseCard.ModuleId.Should().Be("exact-case");
        caseCard.Module!.Id.Should().Be("exact-case");
        caseCard.ContributionFacts["game.id"].Should().Be("eco:game");

        var aliasCard = library.InstalledGames.Single(row => row.GameId == "eco:target");
        aliasCard.ModuleId.Should().Be("eco:target");
        aliasCard.Module!.Id.Should().Be("eco:target");

        var ambiguousCard = library.InstalledGames.Single(row => row.GameId == "eco:ambiguous");
        ambiguousCard.Module.Should().BeNull("tied exact contribution matches fail closed");
        ambiguousCard.ModuleId.Should().BeNull();

        var offerRow = library.InstalledGames.Single(row => row.OfferId == "offer");
        offerRow.ModuleId.Should().Be("offer");
        offerRow.Module!.Id.Should().Be("offer");
        offerRow.IsInstalledOfferOnly.Should().BeTrue();
    }

    [Fact]
    public async Task Search_matches_ids_display_name_tags_and_contribution_facts_deterministically()
    {
        var script = new ScriptedLibraryApi(
            [
                LibraryTestData.Card(
                    "eco:rimworld",
                    displayName: "RimWorld",
                    facts: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["launcher"] = "steam",
                    }),
            ],
            [
                LibraryTestData.Module(
                    "rimworld",
                    games:
                    [
                        LibraryTestData.Contribution(
                            "eco:rimworld",
                            "RimWorld Colony",
                            new Dictionary<string, string>(StringComparer.Ordinal) { ["steam"] = "294100" },
                            executable: "RimWorldApp",
                            roots: ["games/rimworld"],
                            tools: ["rcon"]),
                    ]),
            ],
            [
                LibraryTestData.GameOffer(
                    "rimworld",
                    installed: true,
                    installedVersion: "0.1.0",
                    tags: ["workshop", "mods"]),
                LibraryTestData.GameOffer(
                    "hytale",
                    displayName: "Hytale",
                    tags: ["java", "offline"],
                    summary: "Java sandbox"),
                LibraryTestData.GameOffer(
                    "terraria",
                    displayName: "Terraria",
                    tags: ["sandbox"],
                    summary: "2D sandbox"),
            ]);
        using var library = new LibraryViewModel(script.Api);
        await library.EnsureLoadedAsync();

        library.Rows.Should().HaveCount(3);
        library.InstalledGames.Should().HaveCount(1);
        library.AvailableGames.Should().HaveCount(2);

        library.SearchText = "rimworld";
        library.Rows.Select(row => row.Key).Should().Equal("game:eco:rimworld");
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:rimworld");
        library.AvailableGames.Should().BeEmpty();
        library.HasNoMatches.Should().BeFalse();
        library.IsEmpty.Should().BeFalse();
        library.AllRows.Should().HaveCount(3);

        library.SearchText = "294100";
        library.Rows.Select(row => row.Key).Should().Equal("game:eco:rimworld");

        library.SearchText = "RIMWORLDAPP";
        library.Rows.Select(row => row.Key).Should().Equal("game:eco:rimworld");

        library.SearchText = "workshop";
        library.Rows.Select(row => row.Key).Should().Equal("game:eco:rimworld");

        library.SearchText = "JAVA";
        library.Rows.Select(row => row.Key).Should().Equal("offer:hytale");
        library.InstalledGames.Should().BeEmpty();
        library.AvailableGames.Select(row => row.Key).Should().Equal("offer:hytale");

        library.SearchText = "sandbox";
        library.Rows.Select(row => row.Key).Should().Equal("offer:hytale", "offer:terraria");

        library.SearchText = "eco:rimworld 294100";
        library.Rows.Select(row => row.Key).Should().Equal("game:eco:rimworld");

        library.SearchText = "steam";
        library.Rows.Select(row => row.Key).Should().Equal("game:eco:rimworld");

        library.SearchText = "offline";
        library.Rows.Select(row => row.Key).Should().Equal("offer:hytale");

        library.SearchText = "rimworld terraria";
        library.Rows.Should().BeEmpty();
        library.InstalledGames.Should().BeEmpty();
        library.AvailableGames.Should().BeEmpty();
        library.HasNoMatches.Should().BeTrue();
        library.IsEmpty.Should().BeFalse();
        library.AllRows.Should().HaveCount(3);

        library.SearchText = "   ";
        library.Rows.Should().HaveCount(3);
        library.HasNoMatches.Should().BeFalse();
        library.InstalledGames.Should().HaveCount(1);
        library.AvailableGames.Should().HaveCount(2);
        library.SearchText.Should().Be("   ");

        library.SearchText = null!;
        library.Rows.Should().HaveCount(3);
        library.SearchText.Should().BeEmpty();
    }

    [Fact]
    public async Task Trigger_suggestions_match_offers_ignore_unknowns_and_refresh_without_api_reads()
    {
        var source = new MutableTriggerSource();
        source.Triggers.Add("app-installed:steam");
        source.Triggers.Add("orphan:unknown");
        var script = new ScriptedLibraryApi(
            [],
            [],
            [
                LibraryTestData.GameOffer(
                    "steam-game",
                    triggers: ["app-installed:steam"]),
                LibraryTestData.GameOffer(
                    "future-game",
                    triggers: ["app-installed:future"]),
                LibraryTestData.GameOffer(
                    "discord-game",
                    triggers: ["app-installed:discord"]),
                LibraryTestData.GameOffer(
                    "unknown-game",
                    triggers: ["app-installed:never"]),
                LibraryTestData.GameOffer("no-trigger"),
            ]);
        using var library = new LibraryViewModel(
            script.Api,
            activeTriggerSource: source);
        var installRequests = new List<LibraryInstallRequest>();
        library.InstallRequested += installRequests.Add;

        await library.EnsureLoadedAsync();

        library.Error.Should().BeNull();
        library.ActiveTriggers.Should().Equal("app-installed:steam", "orphan:unknown");
        source.Reads.Should().Be(1);
        var steam = library.AvailableGames.Single(row => row.OfferId == "steam-game");
        steam.Suggested.Should().BeTrue();
        steam.MatchedTriggers.Should().Equal("app-installed:steam");
        steam.HasMatchedTriggers.Should().BeTrue();
        var future = library.AvailableGames.Single(row => row.OfferId == "future-game");
        future.Suggested.Should().BeFalse();
        future.MatchedTriggers.Should().BeEmpty();
        var discord = library.AvailableGames.Single(row => row.OfferId == "discord-game");
        discord.Suggested.Should().BeFalse();
        var noTrigger = library.AvailableGames.Single(row => row.OfferId == "no-trigger");
        noTrigger.Suggested.Should().BeFalse();
        var unknown = library.AvailableGames.Single(row => row.OfferId == "unknown-game");
        unknown.Suggested.Should().BeFalse("unknown offered triggers are ignored");
        installRequests.Should().BeEmpty("suggestions never authorize installs");

        var apiCalls = (script.OverviewCalls, script.ModuleCalls, script.RegistryCalls);
        var changed = 0;
        library.Changed += () => changed++;

        source.Triggers.Clear();
        source.Triggers.Add("app-installed:discord");
        source.Triggers.Add("app-installed:future");
        library.RefreshTriggers();

        source.Reads.Should().Be(2);
        changed.Should().BeGreaterThan(0);
        (script.OverviewCalls, script.ModuleCalls, script.RegistryCalls).Should().Be(apiCalls);
        library.AvailableGames.Single(row => row.OfferId == "steam-game").Suggested.Should().BeFalse();
        var refreshedFuture = library.AvailableGames.Single(row => row.OfferId == "future-game");
        refreshedFuture.Suggested.Should().BeTrue();
        refreshedFuture.MatchedTriggers.Should().Equal("app-installed:future");
        library.AvailableGames.Single(row => row.OfferId == "discord-game").Suggested.Should().BeTrue();
        library.AvailableGames.Single(row => row.OfferId == "unknown-game").Suggested.Should().BeFalse();
        installRequests.Should().BeEmpty();

        source.Throw = true;
        library.RefreshTriggers();
        source.Reads.Should().Be(3);
        library.AvailableGames.Single(row => row.OfferId == "future-game").Suggested.Should().BeTrue(
            "a failing trigger source keeps the previous snapshot");

        source.Throw = false;
        source.Triggers.Clear();
        source.Triggers.Add("app-installed:steam");
        await library.RefreshAsync();

        source.Reads.Should().Be(4);
        script.RegistryCalls.Should().Be(2);
        script.LastRegistryQuery!.Refresh.Should().BeTrue();
        library.AvailableGames.Single(row => row.OfferId == "steam-game").Suggested.Should().BeTrue();
        library.AvailableGames.Single(row => row.OfferId == "future-game").Suggested.Should().BeFalse();
        installRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Registry_unavailable_degrades_snapshot_without_offers_and_refresh_recovers()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var phase = 1;
        var registryRequests = new List<string?>();
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.Overview(
                    [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld")],
                    stamp));
            },
            QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.ModulesPage(
                    [LibraryTestData.Module("rimworld", version: "1.2.3")],
                    stamp: stamp));
            },
            QueryModuleRegistry = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                registryRequests.Add(query.Page?.Cursor);
                return phase switch
                {
                    1 => Task.FromException<ModuleRegistryPage>(
                        new ApiException(new ApiError(
                            ModuleErrorCodes.RegistryUnavailable,
                            "The signed registry could not be loaded."))),
                    2 => Task.FromResult(LibraryTestData.RegistryPage(
                        [
                            LibraryTestData.GameOffer("rimworld", installed: true, installedVersion: "1.2.3"),
                            LibraryTestData.GameOffer("hytale", displayName: "Hytale"),
                        ],
                        cursor: null,
                        stamp: stamp)),
                    3 when query.Page?.Cursor is null => Task.FromResult(
                        LibraryTestData.RegistryPage(
                            [LibraryTestData.GameOffer("partial", displayName: "Partial")],
                            cursor: "r1",
                            stamp: stamp)),
                    3 => Task.FromException<ModuleRegistryPage>(
                        new ApiException(new ApiError(
                            ModuleErrorCodes.RegistryUnavailable,
                            "The signed registry could not be loaded."))),
                    _ => Task.FromResult(LibraryTestData.RegistryPage(
                        [LibraryTestData.GameOffer("recovered", displayName: "Recovered")],
                        cursor: null,
                        stamp: stamp)),
                };
            },
        };
        using var library = new LibraryViewModel(api);

        await library.EnsureLoadedAsync();

        library.HasLoaded.Should().BeTrue();
        library.Error.Should().BeNull();
        library.RegistryError!.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);
        library.RegistryError.SuggestedActions.Select(action => action.Kind)
            .Should().Equal(PresentedActionKinds.Retry);
        library.Stamp.Should().Be(stamp);
        library.RegistrySource.Should().BeNull();
        library.RegistryName.Should().BeNull();
        library.RegistryWarning.Should().BeNull();
        library.RegistryStale.Should().BeFalse();
        library.RegistrySources.Should().BeEmpty();
        library.RegistryHiddenForPlatform.Should().Be(0);
        library.AvailableGames.Should().BeEmpty();
        library.IsAvailableEmpty.Should().BeFalse();
        library.IsEmpty.Should().BeFalse();
        library.InstalledGames.Should().ContainSingle(row => row.GameId == "eco:rimworld");
        library.InstalledGames[0].Module!.Version.Should().Be("1.2.3");
        library.InstalledGames[0].Offer.Should().BeNull();
        registryRequests.Should().Equal((string?)null);

        phase = 2;
        await library.RefreshAsync();

        library.Error.Should().BeNull();
        library.RegistryError.Should().BeNull();
        library.AvailableGames.Select(row => row.OfferId).Should().Equal("hytale");
        library.RegistrySource.Should().NotBeNull();
        library.RegistryName.Should().Be("Test Registry");
        library.RegistrySources.Should().ContainSingle();
        library.IsAvailableEmpty.Should().BeFalse();

        phase = 3;
        await library.RefreshAsync();

        library.HasLoaded.Should().BeTrue();
        library.Error.Should().BeNull();
        library.RegistryError!.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);
        library.Stamp.Should().Be(stamp);
        library.AvailableGames.Should().BeEmpty(
            "no stale or partial offers survive a registry refusal");
        library.AllRows.Should().NotContain(row => row.Offer != null);
        library.RegistrySource.Should().BeNull();
        library.RegistryName.Should().BeNull();
        library.RegistryWarning.Should().BeNull();
        library.RegistryStale.Should().BeFalse();
        library.RegistrySources.Should().BeEmpty();
        library.RegistryHiddenForPlatform.Should().Be(0);
        library.InstalledGames.Should().ContainSingle(row => row.GameId == "eco:rimworld");
        library.InstalledGames[0].Module!.Version.Should().Be("1.2.3");
        library.InstalledGames[0].Offer.Should().BeNull();
        library.InstalledGames[0].UpdateAvailable.Should().BeFalse();
        library.IsAvailableEmpty.Should().BeFalse();

        phase = 4;
        await library.RefreshAsync();

        library.Error.Should().BeNull();
        library.RegistryError.Should().BeNull();
        library.AvailableGames.Select(row => row.OfferId).Should().Equal("recovered");
        library.RegistrySource.Should().NotBeNull();
        library.RegistryName.Should().Be("Test Registry");
        library.InstalledGames[0].Offer.Should().BeNull();
        library.InstalledGames[0].Module!.Version.Should().Be("1.2.3");
        registryRequests.Should().Equal(
            (string?)null,
            (string?)null,
            (string?)null,
            "r1",
            (string?)null);
    }

    [Fact]
    public async Task Registry_and_module_pagination_restarts_after_stale_cursor_and_dedupes_offers()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var api = new ScriptedApplicationApi();
        var moduleRequests = new List<(bool IncludeHealth, string? Cursor)>();
        var moduleCalls = 0;
        api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            moduleRequests.Add((query.IncludeHealth, query.Page?.Cursor));
            var call = Interlocked.Increment(ref moduleCalls);
            return call switch
            {
                1 => Task.FromResult(LibraryTestData.ModulesPage(
                    [LibraryTestData.Module("a")],
                    "m1",
                    stamp)),
                2 => Task.FromException<ModulesPage>(
                    new ApiException(new ApiError(ApiErrorCodes.StaleCursor, "stale module cursor"))),
                3 => Task.FromResult(LibraryTestData.ModulesPage(
                    [LibraryTestData.Module("a")],
                    "m1",
                    stamp)),
                4 => Task.FromResult(LibraryTestData.ModulesPage(
                    [LibraryTestData.Module("extension", kind: ModuleKinds.Extension, games: [])],
                    null,
                    stamp)),
                _ => throw new InvalidOperationException("unexpected module page request"),
            };
        };
        var registryRequests = new List<(bool Refresh, int Limit, string? Cursor)>();
        var registryCalls = 0;
        api.QueryModuleRegistry = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            registryRequests.Add((query.Refresh, query.Page?.Limit ?? 0, query.Page?.Cursor));
            var call = Interlocked.Increment(ref registryCalls);
            return call switch
            {
                1 => Task.FromResult(LibraryTestData.RegistryPage(
                    [
                        LibraryTestData.GameOffer("a", installed: true, installedVersion: "0.1.0"),
                        LibraryTestData.GameOffer("b"),
                    ],
                    "r1",
                    stamp)),
                2 => Task.FromException<ModuleRegistryPage>(
                    new ApiException(new ApiError(ApiErrorCodes.StaleCursor, "stale registry cursor"))),
                3 => Task.FromResult(LibraryTestData.RegistryPage(
                    [
                        LibraryTestData.GameOffer("a", installed: true, installedVersion: "0.1.0"),
                        LibraryTestData.GameOffer("b"),
                    ],
                    "r1",
                    stamp)),
                4 => Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("b"), LibraryTestData.GameOffer("c")],
                    "r2",
                    stamp)),
                5 => Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("c"), LibraryTestData.GameOffer("d")],
                    null,
                    stamp)),
                _ => throw new InvalidOperationException("unexpected registry page request"),
            };
        };
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:a")],
                stamp));
        };
        using var library = new LibraryViewModel(api, pageSize: 2);

        await library.EnsureLoadedAsync();

        library.Error.Should().BeNull();
        library.HasLoaded.Should().BeTrue();
        library.Stamp.Should().Be(stamp);
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:a");
        library.InstalledGames[0].Offer!.Installed.Should().BeTrue();
        library.InstalledGames[0].InstalledVersion.Should().Be("0.1.0");
        library.AvailableGames.Select(row => row.OfferId).Should().Equal("b", "c", "d");
        moduleRequests.Should().Equal(
            (false, (string?)null),
            (false, "m1"),
            (false, (string?)null),
            (false, "m1"));
        registryRequests.Should().Equal(
            (false, 2, (string?)null),
            (false, 2, "r1"),
            (false, 2, (string?)null),
            (false, 2, "r1"),
            (false, 2, "r2"));
    }

    [Fact]
    public async Task Registry_pagination_restarts_when_page_stamp_changes()
    {
        var firstStamp = new StateStamp("gen-1", 0, "epoch-1");
        var secondStamp = new StateStamp("gen-1", 1, "epoch-1");
        var api = new ScriptedApplicationApi();
        var registryRequests = new List<string?>();
        var registryCalls = 0;
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:a", stamp: secondStamp)],
                secondStamp));
        };
        api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage(
                [LibraryTestData.Module("a")],
                null,
                secondStamp));
        };
        api.QueryModuleRegistry = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            registryRequests.Add(query.Page?.Cursor);
            var call = Interlocked.Increment(ref registryCalls);
            return call switch
            {
                1 => Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("a", installed: true, installedVersion: "0.1.0")],
                    "r1",
                    firstStamp)),
                2 => Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("b")],
                    null,
                    secondStamp)),
                3 => Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("a", installed: true, installedVersion: "0.1.0")],
                    "r1",
                    secondStamp)),
                4 => Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("b")],
                    null,
                    secondStamp)),
                _ => throw new InvalidOperationException("unexpected registry page request"),
            };
        };
        using var library = new LibraryViewModel(api, pageSize: 2);

        await library.EnsureLoadedAsync();

        library.Error.Should().BeNull();
        library.Stamp.Should().Be(secondStamp);
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:a");
        library.AvailableGames.Select(row => row.OfferId).Should().Equal("b");
        registryRequests.Should().Equal(null, "r1", null, "r1");
    }

    [Fact]
    public async Task Malformed_cursors_repeat_blank_and_page_limit_are_bounded_errors()
    {
        async Task AssertMalformedAsync(
            ScriptedApplicationApi api,
            string expectedSurface,
            string expectedReason,
            string expectedPages,
            int maxPages = 64)
        {
            using var library = new LibraryViewModel(api, maxPages: maxPages);
            await library.EnsureLoadedAsync();
            library.HasLoaded.Should().BeFalse();
            library.Error.Should().NotBeNull();
            library.Error!.Code.Should().Be(ApiErrorCodes.InvalidCursor);
            library.Error.Details["surface"].Should().Be(expectedSurface);
            library.Error.Details["reason"].Should().Be(expectedReason);
            library.Error.Details["pages"].Should().Be(expectedPages);
            library.Error.SuggestedActions.Select(action => action.Kind)
                .Should().Contain(PresentedActionKinds.ResetPagination);
            library.AllRows.Should().BeEmpty();
        }

        static ScriptedApplicationApi NewApi()
        {
            var api = new ScriptedApplicationApi();
            api.GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.Overview([]));
            };
            return api;
        }

        var repeatedCalls = 0;
        var repeated = NewApi();
        repeated.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref repeatedCalls);
            return call switch
            {
                1 => Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("a"), LibraryTestData.GameOffer("b")],
                    "loop")),
                2 => Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("c")],
                    "loop")),
                _ => throw new InvalidOperationException("malformed cursor looped"),
            };
        };
        await AssertMalformedAsync(
            repeated,
            "module-registry",
            "repeated-next-cursor",
            "2");
        repeatedCalls.Should().Be(2);

        var blankCalls = 0;
        var blank = NewApi();
        blank.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref blankCalls);
            return Task.FromResult(LibraryTestData.RegistryPage(
                [LibraryTestData.GameOffer("a")],
                "   "));
        };
        await AssertMalformedAsync(blank, "module-registry", "blank-next-cursor", "1");
        blankCalls.Should().Be(1);

        var boundedCalls = 0;
        var bounded = NewApi();
        bounded.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref boundedCalls);
            return Task.FromResult(LibraryTestData.RegistryPage(
                [LibraryTestData.GameOffer("offer-" + call)],
                "cursor-" + call));
        };
        await AssertMalformedAsync(
            bounded,
            "module-registry",
            "page-limit",
            "2",
            maxPages: 2);
        boundedCalls.Should().Be(2);

        var moduleCalls = 0;
        var moduleCycle = NewApi();
        moduleCycle.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage(
                [LibraryTestData.GameOffer("a", installed: true, installedVersion: "0.1.0")]));
        };
        moduleCycle.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref moduleCalls);
            return call switch
            {
                1 => Task.FromResult(LibraryTestData.ModulesPage(
                    [LibraryTestData.Module("a")],
                    "m-loop")),
                2 => Task.FromResult(LibraryTestData.ModulesPage([], "m-loop")),
                _ => throw new InvalidOperationException("malformed module cursor looped"),
            };
        };
        await AssertMalformedAsync(moduleCycle, "modules", "repeated-next-cursor", "2");
        moduleCalls.Should().Be(2);
    }

    [Fact]
    public async Task Selection_and_install_request_seam_never_authorize_or_mutate()
    {
        var source = new MutableTriggerSource();
        source.Triggers.Add("app-installed:steam");
        var rimCard = LibraryTestData.Card("eco:rimworld", displayName: "RimWorld");
        var rimModule = LibraryTestData.Module("rimworld");
        var rimOffer = LibraryTestData.GameOffer(
            "rimworld",
            installed: true,
            installedVersion: "0.1.0",
            triggers: ["app-installed:steam"]);
        var hytaleOffer = LibraryTestData.GameOffer(
            "hytale",
            displayName: "Hytale",
            triggers: ["app-installed:steam"]);
        var script = new ScriptedLibraryApi(
            [rimCard],
            [rimModule],
            [rimOffer, hytaleOffer]);
        using var library = new LibraryViewModel(
            script.Api,
            activeTriggerSource: source);

        library.SelectedRowKey.Should().BeNull();
        library.SelectedRow.Should().BeNull();
        library.SelectGame("eco:rimworld");
        library.SelectedGameId.Should().Be("eco:rimworld");
        library.SelectedRow.Should().BeNull("selection is pending until the snapshot arrives");

        await library.EnsureLoadedAsync();

        library.SelectedRowKey.Should().Be("game:eco:rimworld");
        library.SelectedRow.Should().NotBeNull();
        library.SelectedRow!.IsInstalled.Should().BeTrue();
        library.SelectedGame.Should().NotBeNull();
        library.SelectedGame!.GameId.Should().Be("eco:rimworld");
        library.SelectedGame.DisplayName.Should().Be("RimWorld");
        library.SelectedGameId.Should().Be("eco:rimworld");
        library.SelectedOffer.Should().BeSameAs(rimOffer);
        library.SelectedOfferId.Should().Be("rimworld");
        library.SelectedModuleId.Should().Be("rimworld");

        library.SelectOffer("hytale");
        library.SelectedRowKey.Should().Be("offer:hytale");
        library.SelectedRow.Should().NotBeNull();
        library.SelectedRow!.IsAvailable.Should().BeTrue();
        library.SelectedRow.Suggested.Should().BeTrue();
        library.SelectedGame.Should().BeNull();
        library.SelectedGameId.Should().BeNull();
        library.SelectedOffer.Should().BeSameAs(hytaleOffer);
        library.SelectedOfferId.Should().Be("hytale");
        library.SelectedModuleId.Should().Be("hytale");

        var requests = new List<LibraryInstallRequest>();
        library.InstallRequested += requests.Add;
        var beforeCalls = (script.OverviewCalls, script.ModuleCalls, script.RegistryCalls);

        library.RequestInstallSelected().Should().BeTrue();

        requests.Should().ContainSingle();
        var request = requests[0];
        request.RowKey.Should().Be("offer:hytale");
        request.ModuleId.Should().Be("hytale");
        request.GameId.Should().BeNull();
        request.Offer.Should().BeSameAs(hytaleOffer);
        request.WasSuggested.Should().BeTrue();
        request.Version.Should().Be(hytaleOffer.Version);
        request.DisplayName.Should().Be(hytaleOffer.DisplayName);
        (script.OverviewCalls, script.ModuleCalls, script.RegistryCalls)
            .Should().Be(beforeCalls);

        library.RequestInstall("offer:missing").Should().BeFalse();
        requests.Should().ContainSingle();

        library.SelectGame("eco:rimworld");
        library.RequestInstallSelected().Should().BeFalse(
            "installed rows are not install requests");
        library.RequestInstall("game:eco:rimworld").Should().BeFalse();
        requests.Should().ContainSingle();

        library.RequestInstall("offer:hytale").Should().BeTrue();
        requests.Should().HaveCount(2);

        library.ClearSelection();
        library.SelectedRowKey.Should().BeNull();
        library.SelectedRow.Should().BeNull();
        library.SelectedGame.Should().BeNull();
        library.SelectedOffer.Should().BeNull();
        library.SelectedGameId.Should().BeNull();
        library.SelectedOfferId.Should().BeNull();
        library.SelectedModuleId.Should().BeNull();
    }

    [Fact]
    public async Task Selection_survives_refresh_remaps_offer_to_card_and_clears_when_absent()
    {
        var phase = 1;
        var api = new ScriptedApplicationApi();
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(phase switch
            {
                1 => LibraryTestData.Overview([LibraryTestData.Card("eco:rimworld")]),
                2 => LibraryTestData.Overview(
                [
                    LibraryTestData.Card("eco:rimworld"),
                    LibraryTestData.Card("eco:hytale", displayName: "Hytale"),
                ]),
                _ => LibraryTestData.Overview([LibraryTestData.Card("eco:rimworld")]),
            });
        };
        api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<ModuleInfo> modules = phase == 2
                ? [LibraryTestData.Module("rimworld"), LibraryTestData.Module("hytale")]
                : [LibraryTestData.Module("rimworld")];
            return Task.FromResult(LibraryTestData.ModulesPage(modules));
        };
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage(
            [
                LibraryTestData.GameOffer(
                    "rimworld",
                    installed: true,
                    installedVersion: "0.1.0"),
                LibraryTestData.GameOffer(
                    "hytale",
                    displayName: "Hytale",
                    installed: phase == 2,
                    installedVersion: phase == 2 ? "0.1.0" : null),
            ]));
        };
        using var library = new LibraryViewModel(api);
        await library.EnsureLoadedAsync();

        library.SelectOffer("hytale");
        library.SelectedRow!.IsAvailable.Should().BeTrue();
        library.SelectedModuleId.Should().Be("hytale");

        phase = 2;
        await library.RefreshAsync();

        library.SelectedRowKey.Should().Be("game:eco:hytale");
        library.SelectedRow.Should().NotBeNull();
        library.SelectedRow!.IsInstalled.Should().BeTrue();
        library.SelectedGame!.GameId.Should().Be("eco:hytale");
        library.SelectedOfferId.Should().Be("hytale");
        library.SelectedModuleId.Should().Be("hytale");
        library.AvailableGames.Should().BeEmpty();

        phase = 3;
        await library.RefreshAsync();

        library.SelectedRowKey.Should().BeNull();
        library.SelectedRow.Should().BeNull();
        library.SelectedGame.Should().BeNull();
        library.SelectedOffer.Should().BeNull();
    }

    [Fact]
    public async Task Separate_library_and_discover_search_filter_partitions_and_bound_discover_matches()
    {
        var offers = new List<ModuleOffer>
        {
            LibraryTestData.GameOffer("rimworld", installed: true, installedVersion: "0.1.0"),
            LibraryTestData.GameOffer("hytale", displayName: "Hytale", tags: ["fantasy"]),
        };
        for (var index = 1; index <= 7; index++)
        {
            offers.Add(LibraryTestData.GameOffer(
                $"match-{index}",
                displayName: $"Match {index}",
                summary: "match offer"));
        }
        var script = new ScriptedLibraryApi(
            [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld")],
            [LibraryTestData.Module("rimworld")],
            offers);
        using var library = new LibraryViewModel(script.Api);
        await library.EnsureLoadedAsync();

        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:rimworld");
        library.AvailableGames.Select(row => row.OfferId).Should().Equal(
            "hytale",
            "match-1",
            "match-2",
            "match-3",
            "match-4",
            "match-5",
            "match-6",
            "match-7");
        library.SuggestedGames.Should().BeEmpty();
        library.OtherAvailableGames.Select(row => row.OfferId).Should().Equal(
            "hytale",
            "match-1",
            "match-2",
            "match-3",
            "match-4",
            "match-5",
            "match-6",
            "match-7");
        library.LibraryDiscoverMatches.Should().BeEmpty(
            "an empty Library search must never dump available offers into Library");

        library.LibrarySearchText = "hytale";
        library.InstalledGames.Should().BeEmpty();
        library.HasNoInstalledMatches.Should().BeTrue();
        library.IsInstalledEmpty.Should().BeFalse();
        library.AvailableGames.Should().HaveCount(8, "the Library query filters only installed rows");
        library.LibraryDiscoverMatches.Select(row => row.OfferId).Should().Equal("hytale");

        library.LibrarySearchText = "match";
        library.InstalledGames.Should().BeEmpty();
        library.HasNoInstalledMatches.Should().BeTrue();
        library.LibraryDiscoverMatches.Select(row => row.OfferId).Should().Equal(
            "match-1",
            "match-2",
            "match-3",
            "match-4",
            "match-5");
        library.LibraryDiscoverMatches.Should().HaveCount(LibraryViewModel.MaximumLibraryDiscoverMatches);

        library.DiscoverSearchText = "match-7";
        library.AvailableGames.Select(row => row.OfferId).Should().Equal("match-7");
        library.SuggestedGames.Should().BeEmpty();
        library.OtherAvailableGames.Select(row => row.OfferId).Should().Equal("match-7");
        library.InstalledGames.Should().BeEmpty();
        library.LibraryDiscoverMatches.Select(row => row.OfferId).Should().Equal(
            "match-1",
            "match-2",
            "match-3",
            "match-4",
            "match-5");

        library.DiscoverSearchText = "not-found";
        library.AvailableGames.Should().BeEmpty();
        library.HasNoAvailableMatches.Should().BeTrue();
        library.IsAvailableEmpty.Should().BeFalse();

        var changed = 0;
        library.Changed += () => changed++;
        library.LibrarySearchText = string.Empty;
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:rimworld");
        library.LibraryDiscoverMatches.Should().BeEmpty(
            "clearing the Library query hides the Found in Discover block again");
        library.DiscoverSearchText = string.Empty;
        library.AvailableGames.Should().HaveCount(8);
        library.HasNoAvailableMatches.Should().BeFalse();
        changed.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Suggested_games_and_other_available_games_partition_trigger_suggestions()
    {
        var source = new MutableTriggerSource();
        source.Triggers.Add("app-installed:steam");
        var script = new ScriptedLibraryApi(
            [],
            [],
            [
                LibraryTestData.GameOffer(
                    "steam-game",
                    displayName: "Steam Game",
                    triggers: ["app-installed:steam"]),
                LibraryTestData.GameOffer(
                    "discord-game",
                    displayName: "Discord Game",
                    triggers: ["app-installed:discord"]),
                LibraryTestData.GameOffer("no-trigger", displayName: "No Trigger"),
            ]);
        using var library = new LibraryViewModel(script.Api, activeTriggerSource: source);
        await library.EnsureLoadedAsync();

        library.AvailableGames.Select(row => row.OfferId).Should().Equal(
            "steam-game",
            "discord-game",
            "no-trigger");
        library.SuggestedGames.Select(row => row.OfferId).Should().Equal("steam-game");
        library.OtherAvailableGames.Select(row => row.OfferId).Should().Equal(
            "discord-game",
            "no-trigger");
        library.SuggestedGames[0].Suggested.Should().BeTrue();
        library.SuggestedGames[0].MatchedTriggers.Should().Equal("app-installed:steam");
        library.OtherAvailableGames.Should().OnlyContain(row => !row.Suggested);
        library.IsAvailableEmpty.Should().BeFalse();
        library.IsInstalledEmpty.Should().BeTrue("no installed games exist even though available offers do");
        library.IsEmpty.Should().BeFalse("the aggregate library still has available rows");
    }

    [Fact]
    public async Task Installed_and_available_empty_states_are_partition_specific()
    {
        var onlyAvailable = new ScriptedLibraryApi([], [], [LibraryTestData.GameOffer("hytale")]);
        using (var library = new LibraryViewModel(onlyAvailable.Api))
        {
            await library.EnsureLoadedAsync();
            library.IsInstalledEmpty.Should().BeTrue();
            library.HasNoInstalledMatches.Should().BeFalse();
            library.IsAvailableEmpty.Should().BeFalse();
            library.HasNoAvailableMatches.Should().BeFalse();
            library.IsEmpty.Should().BeFalse();
            library.InstalledGames.Should().BeEmpty();
            library.AvailableGames.Select(row => row.OfferId).Should().Equal("hytale");
        }

        var onlyInstalled = new ScriptedLibraryApi(
            [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld")],
            [LibraryTestData.Module("rimworld")],
            [LibraryTestData.GameOffer("rimworld", installed: true, installedVersion: "0.1.0")]);
        using (var library = new LibraryViewModel(onlyInstalled.Api))
        {
            await library.EnsureLoadedAsync();
            library.IsInstalledEmpty.Should().BeFalse();
            library.IsAvailableEmpty.Should().BeTrue();
            library.AvailableGames.Should().BeEmpty();
            library.OtherAvailableGames.Should().BeEmpty();
            library.SuggestedGames.Should().BeEmpty();
        }
    }
}
