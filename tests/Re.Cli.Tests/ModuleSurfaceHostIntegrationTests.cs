using FluentAssertions;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;

namespace Re.Cli.Tests;

/// <summary>Integration guards for the production surface path: a real module assembly loaded by
/// the production launcher loader registers a surface provider for its generation, the typed API
/// reads it through the opt-in overview field and dispatches edits back to the owner, and a reload
/// withdraws a stale provider instead of retaining its surface or routing edits to it.</summary>
public sealed class ModuleSurfaceHostIntegrationTests
{
    private const string FixtureAssembly = "Re.Cli.Tests.SurfaceModuleFixture.dll";
    private const string FixtureEntry = "Re.Cli.Tests.SurfaceModuleFixture.SurfaceFixtureModule";
    private const string FirstModuleId = "surface-fixture";
    private const string FirstSurfaceId = FirstModuleId + ".catalog";
    private const string ReloadedEntry =
        "Re.Cli.Tests.SurfaceModuleFixture.SurfaceReloadedFixtureModule";
    private const string ReloadedModuleId = "surface-fixture-reloaded";
    private const string ReloadedSurfaceId = ReloadedModuleId + ".catalog";

    [Fact]
    public async Task Loaded_module_surface_is_readable_editable_and_invalidates_state()
    {
        var moduleRoot = Directory.CreateTempSubdirectory("rook-surface-modules-").FullName;
        try
        {
            WriteModule(moduleRoot, FirstModuleId, FirstModuleId, FixtureEntry);
            await using var fixture = await CreateProductionFixtureAsync(moduleRoot);

            fixture.Current.Modules.Errors.Should().BeEmpty(
                string.Join("; ", fixture.Current.Modules.Errors));
            fixture.Current.Modules.Modules.Should()
                .ContainSingle(module => module.Module.Id == FirstModuleId);

            var registry = fixture.Current.Services.Find<IModuleSurfaceRegistry>();
            registry.Should().NotBeNull();
            var registration = registry!.Snapshot().Should().ContainSingle().Subject;
            registration.Owner.Should().Be(FirstModuleId);
            registration.CanOrganizeCatalog.Should().BeTrue(
                "the sole admitted library-capability module holds the catalog organizer role");

            var api = fixture.Current.Api;
            api.Should().BeAssignableTo<ISurfaceApi>();
            var surfaceApi = (ISurfaceApi)api;

            var withoutSurfaces = await api.GetOverviewAsync(
                new OverviewQuery(IncludeAccounts: false, IncludeStats: false));
            withoutSurfaces.Surfaces.Should().BeEmpty(
                "surfaces stay opt-in for callers that did not request them");

            var overview = await api.GetOverviewAsync(
                new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
                {
                    IncludeSurfaces = true,
                });
            overview.Diagnostics.Should().NotContain(diagnostic =>
                diagnostic.Code.StartsWith("surface.", StringComparison.Ordinal));
            var surface = overview.Surfaces.Should().ContainSingle().Subject;
            surface.Id.Should().Be(FirstSurfaceId);
            surface.Title.Should().Be("Fixture Surface");
            surface.Version.Should().Be(1);
            var section = surface.Sections.Should().ContainSingle().Subject;
            section.Id.Should().Be("main");
            section.Items.Should().ContainSingle().Which.Id.Should().Be("item-one");
            section.Items[0].GameId.Should().Be("eco:one");
            surface.Catalog.Should().NotBeNull();
            var catalog = surface.Catalog!;
            catalog.Games.Select(game => game.Id).Should().Equal("canonical-one", "canonical-two");
            catalog.Games[0].Aliases.Should().Equal("eco:legacy");
            catalog.Games[1].Hidden.Should().BeTrue();
            catalog.Collections.Should().ContainSingle().Which.Name.Should().Be("Starter");

            var before = fixture.Launcher.Core.State.Snapshot();
            var edited = await surfaceApi.EditSurfaceAsync(
                new SurfaceEdit(FirstSurfaceId, SurfaceEditKinds.SetFavorite)
                {
                    ItemId = "canonical-one",
                    Value = true,
                });
            edited.Id.Should().Be(FirstSurfaceId);
            edited.Catalog.Should().NotBeNull();
            edited.Catalog!.Games.Single(game => game.Id == "canonical-one").Favorite
                .Should().BeTrue();
            fixture.Launcher.Core.State.Snapshot().Revision
                .Should().BeGreaterThan(before.Revision);

            await using (var watcher = api.WatchStateAsync(
                    new StateCursor(before.Revision, before.CatalogGeneration, before.DaemonEpoch),
                    new StateQuery(["surfaces"]),
                    CancellationToken.None)
                .GetAsyncEnumerator())
            {
                (await watcher.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
                    .Should().BeTrue();
                watcher.Current.Should().BeOfType<DomainChangedEvent>()
                    .Which.Domain.Should().Be("surfaces");
            }

            var created = await surfaceApi.EditSurfaceAsync(
                new SurfaceEdit(FirstSurfaceId, SurfaceEditKinds.CreateCollection)
                {
                    Collection = "Favorites",
                });
            created.Catalog!.Collections.Should().Contain(collection =>
                collection.Name == "Favorites" && collection.Members.Count == 0);
            var withMember = await surfaceApi.EditSurfaceAsync(
                new SurfaceEdit(FirstSurfaceId, SurfaceEditKinds.SetMember)
                {
                    Collection = "Favorites",
                    ItemId = "canonical-two",
                    Value = true,
                });
            withMember.Catalog!.Collections.Single(collection => collection.Name == "Favorites")
                .Members.Should().Equal("canonical-two");

            var refreshed = await api.GetOverviewAsync(
                new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
                {
                    IncludeSurfaces = true,
                });
            var updated = refreshed.Surfaces.Should().ContainSingle().Subject;
            updated.Catalog!.Games.Single(game => game.Id == "canonical-one").Favorite
                .Should().BeTrue("the provider's authoritative snapshot backs the next overview");
            updated.Catalog.Collections.Should().Contain(collection =>
                collection.Name == "Favorites");
            updated.Catalog.Collections.Single(collection => collection.Name == "Favorites")
                .Members.Should().Equal("canonical-two");

            var invalid = () => surfaceApi.EditSurfaceAsync(
                new SurfaceEdit(FirstSurfaceId, "unknown-edit-kind"));
            var invalidError = (await invalid.Should().ThrowAsync<ApiException>()).Which;
            invalidError.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        }
        finally
        {
            TryDelete(moduleRoot);
        }
    }

    [Fact]
    public async Task Reload_withdraws_stale_surface_provider_and_rejects_old_owner_edits()
    {
        var moduleRoot = Directory.CreateTempSubdirectory("rook-surface-reload-").FullName;
        try
        {
            WriteModule(moduleRoot, FirstModuleId, FirstModuleId, FixtureEntry);
            await using var fixture = await CreateProductionFixtureAsync(moduleRoot);

            var initialApi = fixture.Current.Api;
            var initialSurfaceApi = (ISurfaceApi)initialApi;
            var initialOverview = await initialApi.GetOverviewAsync(
                new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
                {
                    IncludeSurfaces = true,
                });
            initialOverview.Surfaces.Should().ContainSingle(surface =>
                surface.Id == FirstSurfaceId);
            var initialEdit = await initialSurfaceApi.EditSurfaceAsync(
                new SurfaceEdit(FirstSurfaceId, SurfaceEditKinds.SetFavorite)
                {
                    ItemId = "canonical-one",
                    Value = true,
                });
            initialEdit.Catalog!.Games.Single(game => game.Id == "canonical-one").Favorite
                .Should().BeTrue();

            Directory.Delete(Path.Combine(moduleRoot, FirstModuleId), recursive: true);
            var afterRemoval = await fixture.Launcher.Generations.ReloadAsync();
            afterRemoval.Modules.Modules.Should().BeEmpty();
            afterRemoval.Services.Find<IModuleSurfaceRegistry>()!.Snapshot().Should().BeEmpty(
                "the retired generation's provider is not kept by the next generation");

            var removedApi = fixture.Current.Api;
            var removedSurfaceApi = (ISurfaceApi)removedApi;
            var removedOverview = await removedApi.GetOverviewAsync(
                new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
                {
                    IncludeSurfaces = true,
                });
            removedOverview.Surfaces.Should().BeEmpty(
                "no stale surface survives a reload after its module is removed");
            var staleEdit = () => removedSurfaceApi.EditSurfaceAsync(
                new SurfaceEdit(FirstSurfaceId, SurfaceEditKinds.SetFavorite)
                {
                    ItemId = "canonical-one",
                    Value = false,
                });
            var staleError = (await staleEdit.Should().ThrowAsync<ApiException>()).Which;
            staleError.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceNotFound);
            staleError.Error.Details!["surfaceId"].Should().Be(FirstSurfaceId);

            WriteModule(moduleRoot, ReloadedModuleId, ReloadedModuleId, ReloadedEntry);
            var afterReplacement = await fixture.Launcher.Generations.ReloadAsync();
            afterReplacement.Modules.Errors.Should().BeEmpty(
                string.Join("; ", afterReplacement.Modules.Errors));
            afterReplacement.Modules.Modules.Should()
                .ContainSingle(module => module.Module.Id == ReloadedModuleId);
            var replacementRegistry = afterReplacement.Services.Find<IModuleSurfaceRegistry>();
            replacementRegistry.Should().NotBeNull();
            var replacementRegistration =
                replacementRegistry!.Snapshot().Should().ContainSingle().Subject;
            replacementRegistration.Owner.Should().Be(ReloadedModuleId);
            replacementRegistration.CanOrganizeCatalog.Should().BeTrue(
                "the replacement fixture module is the sole admitted catalog organizer");

            var replacementApi = fixture.Current.Api;
            var replacementSurfaceApi = (ISurfaceApi)replacementApi;
            var replacementOverview = await replacementApi.GetOverviewAsync(
                new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
                {
                    IncludeSurfaces = true,
                });
            var replacement = replacementOverview.Surfaces.Should().ContainSingle().Subject;
            replacement.Id.Should().Be(ReloadedSurfaceId);
            replacement.Title.Should().Be("Reloaded Fixture Surface");
            replacement.Version.Should().Be(1);
            replacement.Catalog!.Games.Single(game => game.Id == "canonical-one").Favorite
                .Should().BeFalse("the replacement provider starts from its own state");

            var oldOwnerEdit = () => replacementSurfaceApi.EditSurfaceAsync(
                new SurfaceEdit(FirstSurfaceId, SurfaceEditKinds.SetFavorite)
                {
                    ItemId = "canonical-one",
                    Value = true,
                });
            var oldOwnerError = (await oldOwnerEdit.Should().ThrowAsync<ApiException>()).Which;
            oldOwnerError.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceNotFound);
            oldOwnerError.Error.Details!["surfaceId"].Should().Be(FirstSurfaceId);

            var replacementEdit = await replacementSurfaceApi.EditSurfaceAsync(
                new SurfaceEdit(ReloadedSurfaceId, SurfaceEditKinds.SetFavorite)
                {
                    ItemId = "canonical-one",
                    Value = true,
                });
            replacementEdit.Id.Should().Be(ReloadedSurfaceId);
            replacementEdit.Catalog!.Games.Single(game => game.Id == "canonical-one").Favorite
                .Should().BeTrue();
        }
        finally
        {
            TryDelete(moduleRoot);
        }
    }

    private static Task<LauncherGenerationFixture> CreateProductionFixtureAsync(string moduleRoot) =>
        LauncherGenerationFixture.CreateAsync(
            async (launcher, trust, ct) =>
                await LauncherGenerationFactory.PrepareAsync(
                    launcher.Runtime, trust, launcher.Time, ct),
            modulesRoot: moduleRoot);

    private static void WriteModule(
        string moduleRoot,
        string directoryName,
        string moduleId,
        string entry)
    {
        var source = Path.Combine(AppContext.BaseDirectory, FixtureAssembly);
        File.Exists(source).Should().BeTrue(
            $"the surface fixture module reference must copy {FixtureAssembly} to the test output");
        var directory = Path.Combine(moduleRoot, directoryName);
        Directory.CreateDirectory(directory);
        File.Copy(source, Path.Combine(directory, FixtureAssembly), overwrite: true);
        File.WriteAllText(Path.Combine(directory, "module.json"), $$"""
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "{{moduleId}}",
              "version": "1.0.0",
              "assembly": "{{FixtureAssembly}}",
              "entry": "{{entry}}",
              "minHostApi": 5,
              "capabilities": ["library:catalog", "library:organize"],
              "contributes": {
                "commandRoots": ["library"]
              }
            }
            """);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
