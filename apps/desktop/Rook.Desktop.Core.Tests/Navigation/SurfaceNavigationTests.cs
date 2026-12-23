using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Navigation;

public sealed class SurfaceNavigationTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static ModuleSurface Screen(
        string id,
        string title = "Screen",
        int version = 1,
        params SurfaceSection[] sections) =>
        new(id, title, sections) { Version = version };

    private static ModuleSurface Catalog(string id, params SurfaceSection[] sections) =>
        new(id, "Catalog", sections) { Catalog = new SurfaceCatalog([], []) };

    private static void ConfigureFeeds(ScriptedApplicationApi api)
    {
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ModuleRegistryPage(
                [],
                null,
                Stamp.CatalogGeneration,
                Stamp.Revision,
                Stamp.DaemonEpoch,
                "fixture",
                "Fixture registry",
                WorkspaceTestData.At,
                WorkspaceTestData.At.AddDays(1),
                false,
                null,
                [],
                0));
        };
        api.QueryApplicationInstallTriggers = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                Array.Empty<string>(),
                WorkspaceTestData.At,
                false));
        };
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, Stamp));
        };
        api.QueryCheckpoints = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, Stamp));
        };
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, Stamp));
        };
        api.QueryContentUpdates = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, Stamp));
        };
    }

    [Fact]
    public void Surface_route_token_round_trips_and_rejects_blank_ids()
    {
        var route = new SurfaceRoute("gallery.ext/one two");
        var token = ShellRouteCodec.ToToken(route);

        token.Should().StartWith("surface:");
        token.Contains(' ').Should().BeFalse();
        ShellRouteCodec.TryParse(token, out var parsed).Should().BeTrue();
        parsed.Should().Be(route);

        ShellRouteCodec.TryParse("surface:", out _).Should().BeFalse();
        ShellRouteCodec.TryParse("surface:%20%20", out _).Should().BeFalse();
        ShellRouteCodec.TryParse("Surface:gallery", out _).Should().BeFalse();
        Action blank = () => ShellRouteCodec.ToToken(new SurfaceRoute(" "));
        blank.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Surface_routing_selects_v1_ordinary_screens_and_first_v1_catalog()
    {
        var surfaces = new[]
        {
            Screen("first"),
            Screen("first"),
            Screen("future", version: 2),
            new ModuleSurface(" ", "Blank", []) { Version = 1 },
            Catalog("library.catalog"),
            Screen("second", title: "Second"),
            new ModuleSurface("future.catalog", "Future catalog", [])
            {
                Version = 2,
                Catalog = new SurfaceCatalog([], []),
            },
        };

        SurfaceRouting.Screens(surfaces).Select(surface => surface.Id).Should().Equal("first", "second");
        SurfaceRouting.Screens(surfaces).Select(surface => surface.Title).Should().Equal("Screen", "Second");
        SurfaceRouting.Screens(new ModuleSurface[] { null! }).Should().BeEmpty();

        SurfaceRouting.Catalog(surfaces)!.Id.Should().Be("library.catalog");
        SurfaceRouting.Catalog(new[] { surfaces[6] }).Should().BeNull("version 2 catalogs are unsupported");
        SurfaceRouting.Catalog(new[] { surfaces[3] }).Should().BeNull("a surface without a catalog is not a catalog surface");
        SurfaceRouting.FindScreen(surfaces, "future").Should().BeNull();
        SurfaceRouting.FindAny(surfaces, "future")!.Version.Should().Be(2);
        SurfaceRouting.IsScreen(surfaces[4]).Should().BeFalse("a catalog surface maps to Library/Play, not a standalone screen");
        SurfaceRouting.IsCatalog(surfaces[4]).Should().BeTrue();
        SurfaceRouting.IsCatalog(surfaces[6]).Should().BeFalse("version 2 catalogs are unsupported");
    }

    [Fact]
    public async Task Shell_loads_shared_library_for_surface_route_and_exposes_surface_screens()
    {
        var screen = Screen(
            "gallery.extensions",
            "Extensions",
            sections: new[] { new SurfaceSection("tools", "Tools", new[] { new SurfaceItem("open", "Open game", GameId: "eco:test") }) });
        var catalog = Catalog("library.catalog");
        var future = Screen("future.screen", "Future", version: 2);
        var surfaces = new[] { screen, catalog, future };
        var includeSurfaces = false;
        var api = new ScriptedApplicationApi();
        api.GetOverview = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            includeSurfaces = query?.IncludeSurfaces == true;
            return Task.FromResult(WorkspaceTestData.SnapshotAt([], Stamp) with { Surfaces = surfaces });
        };
        ConfigureFeeds(api);
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using var navigation = new NavigationCoordinator(store);
        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.IsSurfaceRouteActive.Should().BeFalse();
        shell.NavigateTo(new SurfaceRoute("gallery.extensions"));
        await shell.LastSurfaceActivation.TimeoutAsync();

        includeSurfaces.Should().BeTrue("surface reads request the shared overview surfaces");
        shell.CurrentRoute.Should().Be(new SurfaceRoute("gallery.extensions"));
        shell.IsSurfaceRouteActive.Should().BeTrue();
        shell.Library.HasLoaded.Should().BeTrue();
        shell.Library.Error.Should().BeNull();
        shell.SurfaceScreens.Select(item => item.Id).Should().Equal("gallery.extensions");
        shell.ActiveSurface.Should().BeSameAs(screen);
        shell.CatalogSurface.Should().BeSameAs(catalog);
        shell.ErrorBanner.Should().BeNull();
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("surface:gallery.extensions");
    }

    [Fact]
    public async Task Saved_surface_route_restores_and_subsequent_surfaces_keep_route_while_removed_surface_falls_back()
    {
        var screen = Screen(
            "gallery.extensions",
            "Extensions",
            sections: new[] { new SurfaceSection("tools", "Tools", new[] { new SurfaceItem("open", "Open game", GameId: "eco:test") }) });
        var catalog = Catalog("library.catalog");
        var surfaces = new List<ModuleSurface> { screen, catalog };
        var api = new ScriptedApplicationApi();
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.SnapshotAt([], Stamp) with { Surfaces = surfaces.ToArray() });
        };
        ConfigureFeeds(api);
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        await store.SaveAsync(new DesktopPreferences { LastRoute = "surface:gallery.extensions" });
        using var navigation = new NavigationCoordinator(store);
        await navigation.RestoreAsync();
        navigation.CurrentRoute.Should().Be(new SurfaceRoute("gallery.extensions"));

        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastSurfaceActivation.TimeoutAsync();
        await AsyncWait.UntilAsync(
            () => shell.IsSurfaceRouteActive && shell.Library.HasLoaded && shell.ActiveSurface is not null,
            because: "the restored surface route stays active once the shared surfaces arrive");
        shell.ErrorBanner.Should().BeNull();

        surfaces.Remove(screen);
        await shell.RefreshCurrentRouteAsync();
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.IsSurfaceRouteActive.Should().BeFalse();
        shell.ActiveSurface.Should().BeNull();
        shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteSurfaceMissing);
        shell.ErrorBanner.Details["surfaceId"].Should().Be("gallery.extensions");
        shell.Diagnostics.Warnings.Should().ContainSingle(item =>
            item.Code == DesktopErrorCodes.RouteSurfaceMissing);
        navigation.CanGoBack.Should().BeFalse();
        navigation.CanGoForward.Should().BeFalse();
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("overview");
    }

    [Fact]
    public async Task Missing_unsupported_and_catalog_surface_routes_fall_back_safely()
    {
        var screen = Screen("gallery.extensions", "Extensions");
        var future = Screen("future.screen", "Future", version: 2);
        var catalog = Catalog("library.catalog");
        var surfaces = new[] { screen, future, catalog };
        var api = new ScriptedApplicationApi();
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.SnapshotAt([], Stamp) with { Surfaces = surfaces });
        };
        ConfigureFeeds(api);
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using var navigation = new NavigationCoordinator(store);
        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.NavigateTo(new SurfaceRoute("gallery.extensions"));
        await shell.LastSurfaceActivation.TimeoutAsync();
        shell.SurfaceScreens.Select(item => item.Id).Should().Equal("gallery.extensions");

        shell.NavigateTo(new SurfaceRoute("absent.screen"));
        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteSurfaceMissing);
        shell.ErrorBanner.Details["surfaceId"].Should().Be("absent.screen");

        shell.NavigateTo(new SurfaceRoute("future.screen"));
        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteSurfaceUnsupported);
        shell.ErrorBanner.Details["surfaceId"].Should().Be("future.screen");

        shell.NavigateTo(new SurfaceRoute("library.catalog"));
        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteSurfaceUnsupported);
        shell.ErrorBanner.Details["surfaceId"].Should().Be("library.catalog");
        shell.CatalogSurface.Should().BeSameAs(catalog);
        shell.IsSurfaceRouteActive.Should().BeFalse();
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("overview");
    }
}
