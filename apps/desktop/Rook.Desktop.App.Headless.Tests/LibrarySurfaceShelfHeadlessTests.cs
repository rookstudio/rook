using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.State;
using Rook.Desktop.Library;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class LibrarySurfaceShelfHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");
    private const string SurfaceId = "library.catalog";

    private static void ConfigureLibrary(
        ScriptedApplicationApi api,
        IReadOnlyList<GameCard> cards,
        MutableSurfaceCatalog? mutable = null,
        IReadOnlyList<ModuleSurface>? surfaces = null)
    {
        IReadOnlyList<ModuleSurface> CurrentSurfaces() =>
            mutable is not null ? [mutable.Current] : surfaces ?? [];
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.SnapshotAt(
            cards,
            Stamp,
            surfaces: CurrentSurfaces()));
        if (mutable is not null)
            api.EditSurface = (edit, ct) => mutable.EditAsync(edit, ct);
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(
            [],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "permissive",
            "/tmp/modules",
            [],
            new ModuleAuditSummary(true, [], [], "none", "test", "/tmp/trust", 0),
            [],
            [],
            true,
            WorkspaceTestData.At));
        api.QueryModuleRegistry = (_, _) => Task.FromResult(new ModuleRegistryPage(
            [],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "fixture",
            "Fixture Registry",
            WorkspaceTestData.At,
            WorkspaceTestData.At.AddDays(1),
            false,
            null,
            [],
            0));
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, Stamp));
    }

    private static async Task<UiTestHost> OpenLibraryAsync(
        ScriptedApplicationApi api,
        TempDirectory? temp = null,
        string? preferencesPath = null)
    {
        var host = await UiTestHost.CreateAsync(api, temp: temp, preferencesPath: preferencesPath);
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);
        await host.PumpAsync();
        return host;
    }

    private static LibraryView FindLibraryView(UiTestHost host) =>
        host.Window!.GetVisualDescendants().OfType<LibraryView>().Single();

    private static IReadOnlyList<string> RenderedTexts(Control view) =>
        view.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text ?? string.Empty)
            .Where(text => text.Length > 0)
            .ToArray();

    private static GameCard Card(string id, string name) =>
        WorkspaceTestData.Card(id, displayName: name);

    [AvaloniaFact]
    public async Task Catalog_projects_order_hidden_merged_aliases_and_overrides_into_library_and_play()
    {
        using var temp = new TempDirectory();
        var cover = temp.File("cover.png");
        var backdrop = temp.File("backdrop.png");
        var bytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        File.WriteAllBytes(cover, bytes);
        File.WriteAllBytes(backdrop, bytes);
        var image = new ImageRef(ImageRole.Generic, cover);
        var branding = new GameBranding { Backdrop = new ImageRef(ImageRole.Generic, backdrop) };
        var mutable = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            SurfaceId,
            "Library",
            [
                SurfaceTestData.Game("charlie", "eco:three", "Charlie Override", favorite: true,
                    image: image, branding: branding),
                SurfaceTestData.Game("merged", "eco:one", "Atlas Merged", aliases: ["eco:two"]),
                SurfaceTestData.Game("hidden", "eco:four", "Hidden Game", favorite: true, hidden: true),
                SurfaceTestData.Game("missing", "eco:missing", "Missing Game"),
            ],
            [SurfaceTestData.Collection("Mixed", "charlie", "merged", "ghost")]));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api,
        [
            Card("eco:one", "Card One"),
            Card("eco:two", "Card Two"),
            Card("eco:three", "Card Three"),
            Card("eco:four", "Card Four"),
        ], mutable);

        await using var host = await OpenLibraryAsync(api, temp);
        var library = host.ViewModel.Library;
        library.InstalledGames.Select(row => row.DisplayName).Should().Equal("Charlie Override", "Atlas Merged");
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:three", "game:eco:one");
        library.Total.Should().Be(2);
        library.FavoriteCount.Should().Be(1);
        library.InstalledGames[0].IsFavorite.Should().BeTrue();
        library.InstalledGames[0].SurfaceEntryId.Should().Be("charlie");
        library.InstalledGames[1].SurfaceEntryId.Should().Be("merged");
        library.InstalledGames[0].Artwork!.Source.Should().Be(cover);
        library.InstalledGames[0].Card!.Branding.Should().Be(branding);
        library.Collections.Should().ContainSingle("only real collections are projected")
            .Which.Should().BeEquivalentTo(new LibraryCollection("Mixed", 2, false));
        library.InstalledGames.Should().NotContain(row => row.DisplayName == "Hidden Game" || row.DisplayName == "Missing Game");

        var libraryTexts = RenderedTexts(FindLibraryView(host));
        libraryTexts.Should().Contain("Charlie Override");
        libraryTexts.Should().Contain("Atlas Merged");
        libraryTexts.Should().NotContain("Hidden Game");
        libraryTexts.Should().NotContain("Card One");
        libraryTexts.Should().NotContain("Card Two");

        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive && host.PlayModel().HasGame);
        await host.PumpAsync();
        var play = host.PlayModel();
        var playGame = play.Current!;
        playGame.DisplayName.Should().Be("Charlie Override");
        playGame.Card!.Branding.Should().Be(branding);
        playGame.Artwork!.Source.Should().Be(cover);
        play.Groups.Single(group => group.Key == "installed").Games.Select(game => game.DisplayName)
            .Should().Equal("Charlie Override", "Atlas Merged");
        play.Groups.Single(group => group.Key == "favorites").Games.Select(game => game.DisplayName)
            .Should().Equal("Charlie Override");
        play.Groups.Single(group => group.Key == "collection:Mixed").Games.Select(game => game.DisplayName)
            .Should().Equal("Charlie Override", "Atlas Merged");
        var playPage = host.Window!.PresentationPage;
        var titleButton = playPage.FindControl<Button>("TitleButton")!;
        Avalonia.Automation.AutomationProperties.GetName(titleButton).Should().Be("Charlie Override");
    }

    [AvaloniaFact]
    public async Task Absent_catalog_keeps_installed_games_and_present_empty_catalog_is_authoritative()
    {
        var cards = new[] { Card("eco:one", "One"), Card("eco:two", "Two") };
        var absentApi = new ScriptedApplicationApi();
        ConfigureLibrary(absentApi, cards);
        await using (var absentHost = await OpenLibraryAsync(absentApi))
        {
            var library = absentHost.ViewModel.Library;
            library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");
            library.FavoriteCount.Should().Be(0);
            library.Collections.Should().BeEmpty();
        }

        var emptySurface = SurfaceTestData.Catalog(SurfaceId, "Library", []);
        var emptyApi = new ScriptedApplicationApi();
        ConfigureLibrary(emptyApi, cards, surfaces: [emptySurface]);
        await using var emptyHost = await OpenLibraryAsync(emptyApi);
        var emptyLibrary = emptyHost.ViewModel.Library;
        emptyLibrary.InstalledGames.Should().BeEmpty();
        emptyLibrary.Total.Should().Be(0);
        emptyLibrary.IsEmpty.Should().BeTrue();
        emptyLibrary.CatalogSurfaceId.Should().Be(SurfaceId);
        emptyHost.ViewModel.NavigatePlayCommand.Execute(null);
        await emptyHost.PumpUntilAsync(() => emptyHost.ViewModel.IsPlayActive);
        await emptyHost.PumpAsync();
        emptyHost.PlayModel().HasGame.Should().BeFalse();
        emptyHost.PlayModel().Tiles.Should().ContainSingle();
    }

    [AvaloniaFact]
    public async Task Favorite_and_collection_edits_use_canonical_ids_serialize_and_preserve_authoritative_state_on_errors()
    {
        var mutable = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            SurfaceId,
            "Library",
            [
                SurfaceTestData.Game("canon-one", "eco:one", "One"),
                SurfaceTestData.Game("canon-two", "eco:two", "Two"),
            ],
            [SurfaceTestData.Collection("Weekend", "canon-two")]));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")], mutable);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        api.EditSurface = async (edit, ct) =>
        {
            Interlocked.Increment(ref calls);
            await release.Task.WaitAsync(ct).ConfigureAwait(true);
            return await mutable.EditAsync(edit, ct).ConfigureAwait(true);
        };
        await using var host = await OpenLibraryAsync(api);
        var library = host.ViewModel.Library;
        var oneKey = library.InstalledGames.Single(game => game.DisplayName == "One").Key;

        var first = library.ToggleFavoriteAsync(oneKey);
        var second = library.ToggleFavoriteAsync(oneKey);
        library.IsEditPending.Should().BeTrue();
        library.InstalledGames.Single(game => game.Key == oneKey).IsFavorite.Should().BeFalse(
            "no optimistic state is shown before the authoritative snapshot returns");
        release.SetResult();
        (await first).Should().BeTrue();
        (await second).Should().BeTrue();
        await host.PumpUntilAsync(() => !library.IsEditPending);
        library.InstalledGames.Single(game => game.Key == oneKey).IsFavorite.Should().BeFalse();
        library.FavoriteCount.Should().Be(0);
        calls.Should().Be(2);
        var favoriteEdits = mutable.Edits.Where(edit => edit.Kind == SurfaceEditKinds.SetFavorite).ToArray();
        favoriteEdits.Should().HaveCount(2);
        favoriteEdits[0].ItemId.Should().Be("canon-one");
        favoriteEdits[0].Value.Should().BeTrue();
        favoriteEdits[1].ItemId.Should().Be("canon-one");
        favoriteEdits[1].Value.Should().BeFalse();

        var beforeMember = mutable.Edits.Count;
        var add = await library.ToggleCollectionAsync("Weekend", oneKey);
        add.Should().BeTrue();
        var memberEdit = mutable.Edits.Skip(beforeMember).Single();
        memberEdit.Kind.Should().Be(SurfaceEditKinds.SetMember);
        memberEdit.Collection.Should().Be("Weekend");
        memberEdit.ItemId.Should().Be("canon-one");
        memberEdit.Value.Should().BeTrue();
        library.Collections.Single(collection => collection.Name == "Weekend").Count.Should().Be(2);
        library.Contains("Weekend", oneKey).Should().BeTrue();

        var create = await library.CreateCollectionAsync("Backlog");
        create.Should().BeTrue();
        var created = mutable.Edits.Last();
        created.Kind.Should().Be(SurfaceEditKinds.CreateCollection);
        created.Collection.Should().Be("Backlog");
        created.NewName.Should().BeNull();
        created.Value.Should().BeNull();
        library.Collections.Select(collection => collection.Name).Should().Contain("Backlog");
        var rename = await library.RenameCollectionAsync("Backlog", "Later");
        rename.Should().BeTrue();
        var renamed = mutable.Edits.Last();
        renamed.Kind.Should().Be(SurfaceEditKinds.RenameCollection);
        renamed.Collection.Should().Be("Backlog");
        renamed.NewName.Should().Be("Later");
        library.Collections.Select(collection => collection.Name).Should().Contain("Later");
        library.Collections.Select(collection => collection.Name).Should().NotContain("Backlog");
        var delete = await library.DeleteCollectionAsync("Later");
        delete.Should().BeTrue();
        mutable.Edits.Last().Kind.Should().Be(SurfaceEditKinds.DeleteCollection);
        library.Collections.Select(collection => collection.Name).Should().NotContain("Later");

        var editCount = mutable.Edits.Count;
        mutable.Intercept = (_, _) => new ApiException(new ApiError(
            SurfaceErrorCodes.SurfaceEditRejected,
            "The catalog refused the edit."));
        library.Error.Should().BeNull();
        var failed = await library.ToggleFavoriteAsync(oneKey);
        failed.Should().BeFalse();
        library.Error.Should().NotBeNull();
        library.HasError.Should().BeTrue();
        library.InstalledGames.Single(game => game.Key == oneKey).IsFavorite.Should().BeFalse();
        library.FavoriteCount.Should().Be(0);
        mutable.Edits.Count.Should().Be(editCount);
        host.Shell.ErrorBanner.Should().NotBeNull();

        mutable.Intercept = null;
        var retried = await library.ToggleFavoriteAsync(oneKey);
        retried.Should().BeTrue();
        library.HasError.Should().BeFalse();
        library.InstalledGames.Single(game => game.Key == oneKey).IsFavorite.Should().BeTrue();
        library.FavoriteCount.Should().Be(1);
    }

    [AvaloniaFact]
    public async Task Legacy_migration_maps_aliases_preserves_missing_entries_clears_prefs_and_is_repeat_safe()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        await File.WriteAllTextAsync(preferencesPath,
            """
            {
              "library": {
                "layout": "list",
                "favorites": ["game:eco:one", "canon-two", "eco:legacy-three", "game:eco:missing"],
                "collections": {
                  "Weekend": ["game:eco:one", "canon-two", "game:eco:ghost"],
                  "Empty": []
                },
                "pins": ["game:eco:two"]
              }
            }
            """);
        var mutable = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            SurfaceId,
            "Library",
            [
                SurfaceTestData.Game("one", "eco:one", "One"),
                SurfaceTestData.Game("canon-two", "eco:two", "Two", favorite: true),
                SurfaceTestData.Game("three", "eco:three", "Three", aliases: ["eco:legacy-three"]),
            ],
            [SurfaceTestData.Collection("Existing", "one")]));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two"), Card("eco:three", "Three")], mutable);

        await using var host = await OpenLibraryAsync(api, temp, preferencesPath);
        var library = host.ViewModel.Library;
        await host.PumpUntilAsync(() => mutable.Edits.Count == 1);
        var import = mutable.Edits.Single();
        import.Kind.Should().Be(SurfaceEditKinds.Import);
        import.Favorites!.Should().Equal("one", "canon-two", "three", "eco:missing");
        import.Collections.Should().NotBeNull();
        import.Collections!.Select(collection => collection.Name).Should().Equal("Weekend", "Empty");
        var weekend = import.Collections!.Single(collection => collection.Name == "Weekend");
        weekend.Members.Should().Equal("one", "canon-two", "eco:ghost");
        var empty = import.Collections!.Single(collection => collection.Name == "Empty");
        empty.Members.Should().BeEmpty();

        await host.PumpUntilAsync(() => library.FavoriteCount == 3);
        library.InstalledGames.Select(row => row.DisplayName).Should().Equal("One", "Two", "Three");
        library.Collections.Single(collection => collection.Name == "Weekend").Count.Should().Be(2);
        mutable.Current.Catalog!.Collections.Single(collection => collection.Name == "Weekend")
            .Members.Should().Equal("one", "canon-two", "eco:ghost");
        mutable.Current.Catalog.Collections.Should().Contain(collection => collection.Name == "Empty");
        mutable.Current.Catalog.Collections.Single(collection => collection.Name == "Existing")
            .Members.Should().Equal("one");

        await host.ViewModel.FlushPreferencesAsync();
        var saved = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        saved.Favorites.Should().BeNull();
        saved.Collections.Should().BeNull();
        saved.Pins.Should().Equal("game:eco:two");
        saved.Layout.Should().Be("list");

        await library.RefreshCommand.ExecuteAsync();
        await host.PumpAsync();
        mutable.Edits.Count.Should().Be(1, "cleared legacy prefs cannot re-import on refresh");
        library.FavoriteCount.Should().Be(3);
    }

    [AvaloniaFact]
    public async Task Failed_legacy_migration_keeps_preferences_and_retries_on_explicit_refresh()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        await File.WriteAllTextAsync(preferencesPath,
            """
            {
              "library": {
                "favorites": ["game:eco:one"],
                "collections": { "Weekend": ["game:eco:two"] }
              }
            }
            """);
        var mutable = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            SurfaceId,
            "Library",
            [SurfaceTestData.Game("one", "eco:one", "One"), SurfaceTestData.Game("two", "eco:two", "Two")]));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")], mutable);
        mutable.Intercept = (_, _) => new ApiException(new ApiError(
            SurfaceErrorCodes.SurfaceEditRejected,
            "Import refused."));

        await using var host = await OpenLibraryAsync(api, temp, preferencesPath);
        var library = host.ViewModel.Library;
        await host.PumpUntilAsync(() => library.HasError);
        mutable.Edits.Should().BeEmpty();
        library.FavoriteCount.Should().Be(0);
        library.Collections.Should().BeEmpty();
        await host.ViewModel.FlushPreferencesAsync();
        var retained = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        retained.Favorites!.Should().Equal("game:eco:one");
        retained.Collections!["Weekend"].Should().Equal("game:eco:two");

        mutable.Intercept = null;
        await library.RefreshCommand.ExecuteAsync();
        await host.PumpUntilAsync(() => mutable.Edits.Count == 1);
        await host.PumpUntilAsync(() => !library.HasError && library.FavoriteCount == 1);
        mutable.Edits.Single().Kind.Should().Be(SurfaceEditKinds.Import);
        await host.ViewModel.FlushPreferencesAsync();
        var migrated = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        migrated.Favorites.Should().BeNull();
        migrated.Collections.Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Play_refresh_restores_remembered_group_selection_and_search_after_route_toggle()
    {
        var mutable = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            SurfaceId,
            "Library",
            [
                SurfaceTestData.Game("one", "eco:one", "One"),
                SurfaceTestData.Game("two", "eco:two", "Two"),
            ]));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")], mutable);
        await using var host = await OpenLibraryAsync(api);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive && host.PlayModel().HasGame);
        host.PlayModel().Choose(1);
        host.PlayModel().Current!.DisplayName.Should().Be("Two");

        host.ViewModel.NavigateLibraryCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive);
        host.PlayModel().Current!.DisplayName.Should().Be("Two");

        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive);
        await host.PumpAsync();
        host.PlayModel().Current!.DisplayName.Should().Be("Two");
        host.PlayModel().Index.Should().Be(1);

        host.PlayModel().Search("Two");
        host.ViewModel.NavigateLibraryCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive);
        await host.PumpAsync();
        host.PlayModel().Searching.Should().BeTrue();
        host.PlayModel().Current!.DisplayName.Should().Be("Two");
    }

    [AvaloniaFact]
    public async Task Missing_provider_keeps_installed_access_and_legacy_prefs_without_alternate_writes()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        await File.WriteAllTextAsync(preferencesPath,
            """
            {
              "library": {
                "layout": "grid",
                "favorites": ["game:eco:one"],
                "collections": { "Weekend": ["game:eco:two"] },
                "pins": ["game:eco:one"]
              }
            }
            """);
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")]);

        await using var host = await OpenLibraryAsync(api, temp, preferencesPath);
        var library = host.ViewModel.Library;
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one");
        library.Collections.Should().BeEmpty();
        library.FavoriteCount.Should().Be(0);
        library.CatalogSurfaceId.Should().BeNull();

        var key = library.InstalledGames.Single(row => row.Key == "game:eco:one").Key;
        var favorite = await library.ToggleFavoriteAsync(key);
        favorite.Should().BeFalse();
        library.Error.Should().NotBeNull();
        var create = await library.CreateCollectionAsync("Weekend");
        create.Should().BeFalse();
        library.Error.Should().NotBeNull();

        await host.ViewModel.FlushPreferencesAsync();
        var saved = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        saved.Favorites!.Should().Equal("game:eco:one");
        saved.Collections!["Weekend"].Should().Equal("game:eco:two");
        saved.Pins.Should().Equal("game:eco:one");
        library.Collections.Should().BeEmpty();
        library.FavoriteCount.Should().Be(0);
    }
}
