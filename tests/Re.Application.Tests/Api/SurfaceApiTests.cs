using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class SurfaceApiTests
{
    [Fact]
    public async Task Overview_reads_surfaces_only_when_requested_and_skips_unknown_versions()
    {
        var current = new FakeSurfaceProvider(Surface("library.catalog"));
        var future = new FakeSurfaceProvider(Surface("library.future", version: 2));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((current, null), (future, null)));

        var skipped = await runtime.Api.GetOverviewAsync();

        skipped.Surfaces.Should().BeEmpty();
        current.ReadCalled.Should().BeFalse();
        future.ReadCalled.Should().BeFalse();

        var requested = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });

        current.ReadCalled.Should().BeTrue();
        future.ReadCalled.Should().BeTrue();
        requested.Surfaces.Should().ContainSingle();
        requested.Surfaces[0].Id.Should().Be("library.catalog");
        requested.Surfaces[0].Version.Should().Be(1);
        requested.Surfaces[0].Catalog.Should().NotBeNull();
        requested.Surfaces[0].Catalog!.Games.Should().ContainSingle()
            .Which.GameId.Should().Be("eco:test");
        requested.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Overview_isolates_failed_and_malformed_providers()
    {
        var good = new FakeSurfaceProvider(Surface("library.catalog"));
        var broken = new FakeSurfaceProvider(Surface("library.broken"))
        {
            ReadFailure = new InvalidOperationException("failed token=supersecret"),
        };
        var dangerous = new FakeSurfaceProvider(Surface("not qualified"));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry(
                (good, null), (broken, null), (dangerous, null)));

        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });

        snapshot.Surfaces.Should().ContainSingle(surface => surface.Id == "library.catalog");
        snapshot.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceUnavailable
            && diagnostic.Details != null
            && diagnostic.Details["reason"].Contains("***", StringComparison.Ordinal)
            && !diagnostic.Details["reason"].Contains("supersecret", StringComparison.Ordinal));
        snapshot.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceInvalid);
    }

    [Fact]
    public async Task Overview_omits_ambiguous_surface_ids_and_redacts_display_text()
    {
        var first = new FakeSurfaceProvider(Surface(
            "library.catalog",
            title: "token=topsecret",
            gameTitle: "password=hunter2",
            itemSubtitle: "Bearer abcdef"));
        var second = new FakeSurfaceProvider(Surface("library.catalog"));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((first, null), (second, null)));

        var ambiguous = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });

        ambiguous.Surfaces.Should().BeEmpty();
        ambiguous.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceAmbiguous);

        var single = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((first, null)));
        var snapshot = await single.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });

        var surface = snapshot.Surfaces.Should().ContainSingle().Subject;
        surface.Title.Should().NotContain("topsecret");
        surface.Sections[0].Items[0].Subtitle.Should().NotContain("abcdef");
        surface.Catalog!.Games[0].Id.Should().Be("canon:a");
        surface.Catalog.Games[0].GameId.Should().Be("eco:test");
        surface.Catalog.Games[0].Title.Should().NotContain("hunter2");
    }

    [Fact]
    public async Task Module_catalog_role_requires_admitted_organizer_and_own_namespace()
    {
        var acme = new FakeSurfaceProvider(Surface("acme.catalog"));
        var acmeRegistry = Registry((acme, "acme"));
        var deniedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = acmeRegistry);
        var denied = await deniedRuntime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true)
            {
                IncludeSurfaces = true,
            });
        denied.Surfaces.Should().BeEmpty();
        denied.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceOwnerMismatch);
        var deniedEdit = () => ((ISurfaceApi)deniedRuntime.Api).EditSurfaceAsync(
            ImportEdit("acme.catalog"));
        (await deniedEdit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceOwnerMismatch);

        acmeRegistry.MarkOrganizer("acme");
        var allowedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = acmeRegistry);
        var allowed = await allowedRuntime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true)
            {
                IncludeSurfaces = true,
            });
        allowed.Surfaces.Should().ContainSingle(surface => surface.Id == "acme.catalog");
        var edited = await ((ISurfaceApi)allowedRuntime.Api).EditSurfaceAsync(
            ImportEdit("acme.catalog"));
        edited.Id.Should().Be("acme.catalog");
        acme.Edits.Should().ContainSingle();

        var wrongNamespace = new FakeSurfaceProvider(Surface("library.catalog"));
        var wrongRegistry = Registry((wrongNamespace, "acme"));
        wrongRegistry.MarkOrganizer("acme");
        var wrongRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = wrongRegistry);
        var mismatch = await wrongRuntime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true)
            {
                IncludeSurfaces = true,
            });
        mismatch.Surfaces.Should().BeEmpty();
        mismatch.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceOwnerMismatch);

        var hostFixture = new FakeSurfaceProvider(Surface("fixture.catalog"));
        var hostRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((hostFixture, null)));
        var hostSnapshot = await hostRuntime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true)
            {
                IncludeSurfaces = true,
            });
        hostSnapshot.Surfaces.Should().ContainSingle(surface => surface.Id == "fixture.catalog");
    }

    [Fact]
    public async Task Multiple_catalog_claims_are_denied_as_ambiguous()
    {
        var first = new FakeSurfaceProvider(Surface("a.catalog"));
        var second = new FakeSurfaceProvider(Surface("b.catalog"));
        var screen = new FakeSurfaceProvider(Surface("a.screen", catalog: false));
        var registry = Registry((first, "a"), (second, "b"), (screen, "a"));
        registry.MarkOrganizer("a");
        registry.MarkOrganizer("b");
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = registry);

        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true)
            {
                IncludeSurfaces = true,
            });

        snapshot.Surfaces.Should().ContainSingle(surface => surface.Id == "a.screen");
        snapshot.Diagnostics.Count(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceAmbiguous).Should().Be(2);
        var edit = () => ((ISurfaceApi)runtime.Api).EditSurfaceAsync(
            ImportEdit("a.catalog"));
        (await edit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceAmbiguous);
    }

    [Fact]
    public async Task Missing_registry_returns_no_surfaces_and_refuses_edits()
    {
        var runtime = ApiFixtures.Runtime([]);
        runtime.Api.Should().BeAssignableTo<ISurfaceApi>();
        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });
        snapshot.Surfaces.Should().BeEmpty();
        snapshot.Diagnostics.Should().BeEmpty();

        var edit = () => ((ISurfaceApi)runtime.Api).EditSurfaceAsync(
            new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "canon:a",
                Value = true,
            });
        (await edit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
    }

    [Fact]
    public async Task Edit_routes_to_the_owning_catalog_provider_and_invalidates_state()
    {
        var library = new FakeSurfaceProvider(Surface("library.catalog"));
        var other = new FakeSurfaceProvider(Surface("other.catalog", catalog: false));
        library.OnEdit = edit =>
        {
            library.Surface = library.Surface with
            {
                Catalog = library.Surface.Catalog! with
                {
                    Games =
                    [
                        library.Surface.Catalog.Games[0] with { Favorite = edit.Value!.Value },
                    ],
                },
            };
        };
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry(
                (library, "library"), (other, "other")));

        var edited = await ((ISurfaceApi)runtime.Api).EditSurfaceAsync(
            new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "canon:a",
                Value = false,
            });

        edited.Id.Should().Be("library.catalog");
        edited.Catalog!.Games[0].Favorite.Should().BeFalse();
        library.Edits.Should().ContainSingle();
        library.Edits[0].SurfaceId.Should().Be("library.catalog");
        library.Edits[0].Kind.Should().Be(SurfaceEditKinds.SetFavorite);
        other.Edits.Should().BeEmpty();
        runtime.State.Snapshot().Revision.Should().Be(1);

        var epoch = runtime.State.Snapshot().DaemonEpoch;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var events = await ApiFixtures.CollectUntilAsync(
            runtime.Api.WatchStateAsync(new StateCursor(0, "gen-1", epoch)),
            evt => evt is DomainChangedEvent,
            cts.Token);
        events.OfType<DomainChangedEvent>().Should().ContainSingle(evt =>
            evt.Domain == "surfaces" && evt.Revision == 1);
    }

    [Fact]
    public async Task Edit_refuses_unknown_non_catalog_ambiguous_and_read_failed_surfaces()
    {
        var screen = new FakeSurfaceProvider(Surface("library.screen", catalog: false));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((screen, "library")));

        var unknown = () => ((ISurfaceApi)runtime.Api).EditSurfaceAsync(
            new SurfaceEdit("library.missing", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "canon:a",
                Value = true,
            });
        (await unknown.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceNotFound);

        var notCatalog = () => ((ISurfaceApi)runtime.Api).EditSurfaceAsync(
            new SurfaceEdit("library.screen", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "canon:a",
                Value = true,
            });
        (await notCatalog.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceNotEditable);

        var ambiguousFirst = new FakeSurfaceProvider(Surface("library.catalog"));
        var ambiguousSecond = new FakeSurfaceProvider(Surface("library.catalog"));
        var ambiguousRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry(
                (ambiguousFirst, "library"), (ambiguousSecond, "library")));
        var ambiguous = () => ((ISurfaceApi)ambiguousRuntime.Api).EditSurfaceAsync(
            new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "canon:a",
                Value = true,
            });
        (await ambiguous.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceAmbiguous);

        var broken = new FakeSurfaceProvider(Surface("library.catalog"))
        {
            ReadFailure = new InvalidOperationException("store unavailable"),
        };
        var brokenRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((broken, "library")));
        var unavailable = () => ((ISurfaceApi)brokenRuntime.Api).EditSurfaceAsync(
            new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "canon:a",
                Value = true,
            });
        (await unavailable.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceUnavailable);
    }

    [Fact]
    public async Task Edit_refuses_unsupported_versions_and_invalid_edit_shapes()
    {
        var future = new FakeSurfaceProvider(Surface("library.catalog", version: 2));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry((future, "library")));

        var version = () => ((ISurfaceApi)runtime.Api).EditSurfaceAsync(
            new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "canon:a",
                Value = true,
            });
        (await version.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceVersionUnsupported);

        var editable = new FakeSurfaceProvider(Surface("library.catalog"));
        var editableRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry((editable, "library")));
        ISurfaceApi api = (ISurfaceApi)editableRuntime.Api;

        var invalid = new (SurfaceEdit Edit, string Field)[]
        {
            (new SurfaceEdit("library.catalog", "execute") { ItemId = "canon:a" }, "unknown kind"),
            (new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "canon:a",
            }, "missing value"),
            (new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
            {
                ItemId = "../danger",
                Value = true,
            }, "dangerous item id"),
            (new SurfaceEdit("library.catalog", SurfaceEditKinds.CreateCollection)
            {
                Collection = "Shelf",
                ItemId = "canon:a",
            }, "extra field"),
            (new SurfaceEdit("library.catalog", SurfaceEditKinds.SetMember)
            {
                Collection = "Shelf",
                ItemId = "canon:a",
            }, "missing member value"),
            (new SurfaceEdit("library.catalog", SurfaceEditKinds.Import)
            {
                Collections = [new SurfaceCollection("Shelf", ["bad/id"])],
            }, "dangerous member id"),
            (new SurfaceEdit("library.catalog", SurfaceEditKinds.Import), "empty import"),
        };
        foreach (var (edit, field) in invalid)
        {
            var action = () => api.EditSurfaceAsync(edit);
            (await action.Should().ThrowAsync<ApiException>(because: field))
                .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        }
        editable.Edits.Should().BeEmpty();
        editableRuntime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Edit_maps_provider_refusals_redacts_and_invalidates_after_bad_snapshot()
    {
        var readOnly = new FakeSurfaceProvider(Surface("library.catalog"))
        {
            EditFailure = new NotSupportedException("read only"),
        };
        var readOnlyRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry((readOnly, "library")));
        var unsupported = () => ((ISurfaceApi)readOnlyRuntime.Api).EditSurfaceAsync(
            ImportEdit("library.catalog"));
        (await unsupported.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceEditUnsupported);

        var typed = new FakeSurfaceProvider(Surface("library.catalog"))
        {
            EditFailure = new SurfaceEditException("surface.collection-exists", "password=hunter2"),
        };
        var typedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry((typed, "library")));
        var refusal = () => ((ISurfaceApi)typedRuntime.Api).EditSurfaceAsync(
            ImportEdit("library.catalog"));
        var typedError = (await refusal.Should().ThrowAsync<ApiException>()).Which.Error;
        typedError.Code.Should().Be("surface.collection-exists");
        typedError.Message.Should().NotContain("hunter2");
        typedRuntime.State.Snapshot().Revision.Should().Be(0);

        var generic = new FakeSurfaceProvider(Surface("library.catalog"))
        {
            EditFailure = new InvalidOperationException("token=abcdef"),
        };
        var genericRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry((generic, "library")));
        var rejected = () => ((ISurfaceApi)genericRuntime.Api).EditSurfaceAsync(
            ImportEdit("library.catalog"));
        var rejectedError = (await rejected.Should().ThrowAsync<ApiException>()).Which.Error;
        rejectedError.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected);
        rejectedError.Details!["reason"].Should().NotContain("abcdef");

        var malformed = new FakeSurfaceProvider(Surface("library.catalog"));
        malformed.OnEdit = _ =>
        {
            malformed.Surface = malformed.Surface with { Title = "bad\ttitle" };
        };
        var malformedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry((malformed, "library")));
        var badSnapshot = () => ((ISurfaceApi)malformedRuntime.Api).EditSurfaceAsync(
            ImportEdit("library.catalog"));
        (await badSnapshot.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceInvalid);
        malformedRuntime.State.Snapshot().Revision.Should().Be(1);
    }

    [Fact]
    public async Task Owners_and_authorization_are_verified_from_admission()
    {
        var wrongNamespace = new FakeSurfaceProvider(Surface("library.catalog"));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((wrongNamespace, "other")));
        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });
        snapshot.Surfaces.Should().BeEmpty();
        snapshot.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceOwnerMismatch);
        var edit = () => ((ISurfaceApi)runtime.Api).EditSurfaceAsync(
            ImportEdit("library.catalog"));
        (await edit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceOwnerMismatch);

        var ownerMismatch = new FakeSurfaceProvider(Surface("library.catalog"));
        var mismatchRuntime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry((ownerMismatch, "library"));
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "someone-else",
                };
            });
        var mismatch = () => ((ISurfaceApi)mismatchRuntime.Api).EditSurfaceAsync(
            ImportEdit("library.catalog"));
        (await mismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceOwnerMismatch);

        var refused = new FakeSurfaceProvider(Surface("library.catalog"));
        var refusedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry((refused, "library"));
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "library",
                    OnAuthorize = (_, operation) => throw new ApiException(new ApiError(
                        "sandbox.unavailable",
                        $"module '{operation}' is sandboxed")),
                };
            });
        var refusedOverview = await refusedRuntime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });
        refusedOverview.Surfaces.Should().BeEmpty();
        refusedOverview.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == "sandbox.unavailable");
        var refusedEdit = () => ((ISurfaceApi)refusedRuntime.Api).EditSurfaceAsync(
            ImportEdit("library.catalog"));
        (await refusedEdit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
    }

    [Fact]
    public async Task Mounts_and_glyph_accept_valid_slots_sections_and_animation()
    {
        var sixteen = Enumerable.Range(0, 16)
            .Select(index => new SurfaceMount($"nav-{index}", SurfaceSlots.Sidebar))
            .ToArray();
        (await IsAcceptedAsync(Screen(sixteen))).Should().BeTrue();
        (await IsAcceptedAsync(Screen())).Should().BeTrue();
        (await IsAcceptedAsync(Surface("library.screen", catalog: false))).Should().BeTrue();

        var glyph = new SurfaceGlyph("Layers")
        {
            Outline = "M12 2 L22 8 L12 14 L2 8 Z",
            Detail = "M2 13,12 19 L22,13",
            Rotation = 360,
            Lift = 2,
            DetailRotation = -360,
        };
        var mounts = new[]
        {
            new SurfaceMount("sidebar.library", SurfaceSlots.Sidebar)
            {
                SectionId = "shelf",
                Title = "Library",
                Glyph = glyph,
                Order = 0,
                HiddenByDefault = true,
            },
            new SurfaceMount("app-bar.library", SurfaceSlots.AppBar)
            {
                Title = "Open",
                Glyph = new SurfaceGlyph("Unknown")
                {
                    Outline = "M0 0 H24 V24 Q12 24 24 12 C0 0 24 24 12 12 0 0 1 1 2 2 Z",
                },
                Order = 1000,
            },
            new SurfaceMount("group.library", SurfaceSlots.Group) { SectionId = "shelf" },
            new SurfaceMount("game.library", SurfaceSlots.Game) { SectionId = "shelf" },
        };
        (await IsAcceptedAsync(Screen(mounts))).Should().BeTrue();

        var provider = new FakeSurfaceProvider(Screen(mounts));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, null)));
        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });
        var accepted = snapshot.Surfaces.Should().ContainSingle().Which;
        accepted.Mounts.Should().HaveCount(4);
        accepted.Mounts![0].Glyph!.DetailRotation.Should().Be(-360);
        accepted.Mounts![1].Order.Should().Be(1000);
    }

    [Theory]
    [InlineData("M0 0")]
    [InlineData("M12 2 L22 8 L12 14 L2 8 Z")]
    [InlineData("M0,0 24,24")]
    [InlineData("M 1.5 2.25 H 3 4 V 5.5 Q 1 2 3 4 5 6 7 8 C 1 2 3 4 5 6 7 8 9 10 11 12 Z")]
    [InlineData("M\t1\n2\r\nL 3 4")]
    [InlineData("M1 2 Z M3 4")]
    [InlineData("M1.0 24.00 L 0 0.5")]
    [InlineData(" M 1 2 ")]
    public async Task Glyph_path_accepts_supported_commands_and_numbers(string path)
    {
        var glyph = new SurfaceGlyph("Layers") { Outline = path };

        (await IsAcceptedAsync(GlyphSurface(glyph))).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("M")]
    [InlineData("M 1")]
    [InlineData("M 1 2 3")]
    [InlineData("M 1 2 L 3")]
    [InlineData("M 1 2 Q 1 2 3")]
    [InlineData("M 1 2 C 1 2 3 4 5")]
    [InlineData("M 1 2 H")]
    [InlineData("m 1 2")]
    [InlineData("L 1 2")]
    [InlineData("M 1 2 z")]
    [InlineData("M 25 0")]
    [InlineData("M 0 24.1")]
    [InlineData("M -1 0")]
    [InlineData("M +1 0")]
    [InlineData("M 1e1 2")]
    [InlineData("M 1E1 2")]
    [InlineData("M 1. 2")]
    [InlineData("M .5 2")]
    [InlineData("M 1.2.3 4")]
    [InlineData("M 1,2, L 3,4")]
    [InlineData("M 1,,2 L 3 4")]
    [InlineData("M,1 2")]
    [InlineData("M 1 2,")]
    [InlineData(",M 1 2")]
    [InlineData("M 1 2 Z 3")]
    [InlineData("M 1 2 L 3 4 ;")]
    [InlineData("M1-2")]
    [InlineData("M1 2L3-4")]
    [InlineData("M1 2 3-4")]
    [InlineData("M 1 2\u00a03 4")]
    [InlineData("M 1 2 L 3 4 X 1")]
    public async Task Glyph_path_rejects_malformed_syntax_and_bounds(string path)
    {
        var glyph = new SurfaceGlyph("Layers") { Outline = path };

        (await IsAcceptedAsync(GlyphSurface(glyph))).Should().BeFalse();
    }

    [Fact]
    public async Task Glyph_detail_requires_outline_and_paths_are_bounded()
    {
        (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph("Layers")
        {
            Detail = "M2 13 L12 19 L22 13",
        }))).Should().BeFalse();
        (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph("Layers")
        {
            Outline = "M1 1",
            Detail = "M2 2",
        }))).Should().BeTrue();

        var boundary = "M 1 2 H " + string.Concat(Enumerable.Repeat("1 ", 508));
        boundary.Length.Should().Be(1024);
        (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph("Layers") { Outline = boundary }))).Should().BeTrue();
        (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph("Layers") { Outline = boundary + "1" }))).Should().BeFalse();
        (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph("Layers") { Detail = boundary }))).Should().BeFalse();
        (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph("Layers")
        {
            Outline = "M1 1",
            Detail = boundary + "1",
        }))).Should().BeFalse();
    }

    [Fact]
    public async Task Glyph_name_and_transform_ranges_are_validated()
    {
        foreach (var name in new[] { "Layers", "Unknown", "a_b-c.d:e", new string('x', 512) })
            (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph(name)))).Should().BeTrue();
        foreach (var name in new[] { "", " ", "bad name", "bad/name", "../x", "bad\tname", new string('x', 513) })
            (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph(name)))).Should().BeFalse();
        (await IsAcceptedAsync(GlyphSurface(new SurfaceGlyph(null!)))).Should().BeFalse();

        var valid = new[]
        {
            new SurfaceGlyph("Layers") { Rotation = 360, DetailRotation = -360, Lift = 4 },
            new SurfaceGlyph("Layers") { Rotation = -360, DetailRotation = 360, Lift = -4 },
            new SurfaceGlyph("Layers") { Outline = "M0 0", Rotation = 0, DetailRotation = 0, Lift = 0 },
        };
        foreach (var glyph in valid)
            (await IsAcceptedAsync(GlyphSurface(glyph))).Should().BeTrue();

        var invalid = new[]
        {
            new SurfaceGlyph("Layers") { Rotation = 361 },
            new SurfaceGlyph("Layers") { Rotation = -361 },
            new SurfaceGlyph("Layers") { DetailRotation = 361 },
            new SurfaceGlyph("Layers") { DetailRotation = -361 },
            new SurfaceGlyph("Layers") { Lift = 5 },
            new SurfaceGlyph("Layers") { Lift = -5 },
        };
        foreach (var glyph in invalid)
            (await IsAcceptedAsync(GlyphSurface(glyph))).Should().BeFalse();
    }

    [Fact]
    public async Task Mounts_reject_invalid_ids_slots_sections_and_bounds()
    {
        var tooMany = Enumerable.Range(0, 17)
            .Select(index => new SurfaceMount($"nav-{index}", SurfaceSlots.Sidebar))
            .ToArray();
        var invalid = new (string Because, ModuleSurface Surface)[]
        {
            ("catalog cannot declare mounts", Surface("library.catalog") with { Mounts = [] }),
            ("too many mounts", Screen(tooMany)),
            ("duplicate mount ids", Screen(
                new SurfaceMount("nav", SurfaceSlots.Sidebar),
                new SurfaceMount("nav", SurfaceSlots.AppBar))),
            ("unsafe mount id", Screen(new SurfaceMount("bad id", SurfaceSlots.Sidebar))),
            ("unknown slot", Screen(new SurfaceMount("nav", "dialog"))),
            ("null mount", Screen([null!])),
            ("group missing section", Screen(new SurfaceMount("nav", SurfaceSlots.Group))),
            ("game missing section", Screen(new SurfaceMount("nav", SurfaceSlots.Game))),
            ("unknown section", Screen(new SurfaceMount("nav", SurfaceSlots.Sidebar)
            {
                SectionId = "missing",
            })),
            ("group unknown section", Screen(new SurfaceMount("nav", SurfaceSlots.Group)
            {
                SectionId = "missing",
            })),
            ("order below zero", Screen(new SurfaceMount("nav", SurfaceSlots.Sidebar) { Order = -1 })),
            ("order above maximum", Screen(new SurfaceMount("nav", SurfaceSlots.Sidebar) { Order = 1001 })),
            ("title control character", Screen(new SurfaceMount("nav", SurfaceSlots.Sidebar)
            {
                Title = "bad\ttitle",
            })),
            ("invalid glyph", Screen(new SurfaceMount("nav", SurfaceSlots.Sidebar)
            {
                Glyph = new SurfaceGlyph("bad name"),
            })),
        };
        foreach (var (because, surface) in invalid)
            (await IsAcceptedAsync(surface)).Should().BeFalse(because);
    }

    [Fact]
    public async Task Mounts_accept_game_tab_and_game_menu_only_with_game_items()
    {
        var valid = Screen(
            new SurfaceMount("tab.games", SurfaceSlots.GameTab) { SectionId = "shelf" },
            new SurfaceMount("menu.games", SurfaceSlots.GameMenu) { SectionId = "shelf" });
        (await IsAcceptedAsync(valid)).Should().BeTrue();

        var mixed = Surface("library.screen", catalog: false) with
        {
            Sections =
            [
                new SurfaceSection(
                    "shelf",
                    "Shelf",
                    [
                        new SurfaceItem("item:plain", "Plain"),
                        new SurfaceItem("item:game", "Game", null, "eco:test"),
                    ]),
            ],
            Mounts =
            [
                new SurfaceMount("tab.games", SurfaceSlots.GameTab) { SectionId = "shelf" },
                new SurfaceMount("menu.games", SurfaceSlots.GameMenu) { SectionId = "shelf" },
            ],
        };
        (await IsAcceptedAsync(mixed)).Should().BeTrue();

        foreach (var mount in new[]
        {
            new SurfaceMount("tab.games", SurfaceSlots.GameTab),
            new SurfaceMount("menu.games", SurfaceSlots.GameMenu),
            new SurfaceMount("tab.games", SurfaceSlots.GameTab) { SectionId = "plain" },
            new SurfaceMount("menu.games", SurfaceSlots.GameMenu) { SectionId = "plain" },
            new SurfaceMount("tab.games", SurfaceSlots.GameTab) { SectionId = "missing" },
        })
        {
            var candidate = Surface("library.screen", catalog: false) with
            {
                Sections =
                [
                    new SurfaceSection(
                        "plain",
                        "Plain",
                        [new SurfaceItem("item:plain", "Plain")]),
                ],
                Mounts = [mount],
            };
            (await IsAcceptedAsync(candidate)).Should().BeFalse();
        }

        var gameOnPlain = Surface("library.screen", catalog: false) with
        {
            Sections =
            [
                new SurfaceSection(
                    "plain",
                    "Plain",
                    [new SurfaceItem("item:plain", "Plain")]),
            ],
            Mounts = [new SurfaceMount("game.plain", SurfaceSlots.Game) { SectionId = "plain" }],
        };
        (await IsAcceptedAsync(gameOnPlain)).Should().BeTrue();

        var catalogMount = Surface("library.catalog") with
        {
            Mounts = [new SurfaceMount("tab.games", SurfaceSlots.GameTab) { SectionId = "shelf" }],
        };
        (await IsAcceptedAsync(catalogMount)).Should().BeFalse();
    }

    [Fact]
    public async Task Edit_rejects_malformed_mounts_before_provider_edit()
    {
        var provider = new FakeSurfaceProvider(Screen(new SurfaceMount("nav", "unknown")));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = OrganizedRegistry((provider, "library")));

        var edit = () => ((ISurfaceApi)runtime.Api).EditSurfaceAsync(
            ImportEdit("library.screen"));
        (await edit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceInvalid);
        provider.Edits.Should().BeEmpty();
        runtime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Item_target_id_requires_a_game_and_accepts_bounded_text_with_spaces()
    {
        var invalid = new (string Because, SurfaceItem Item)[]
        {
            ("target id without game", new SurfaceItem("item:a", "Row") { TargetId = "main" }),
            ("empty target id", new SurfaceItem("item:a", "Row", null, "eco:test")
            {
                TargetId = "",
            }),
            ("whitespace target id", new SurfaceItem("item:a", "Row", null, "eco:test")
            {
                TargetId = "   ",
            }),
            ("target id with control character", new SurfaceItem("item:a", "Row", null, "eco:test")
            {
                TargetId = "bad\ttarget",
            }),
            ("target id over the bound", new SurfaceItem("item:a", "Row", null, "eco:test")
            {
                TargetId = new string('t', 513),
            }),
        };
        foreach (var (because, item) in invalid)
            (await IsAcceptedAsync(ItemSurface(item))).Should().BeFalse(because);

        (await IsAcceptedAsync(ItemSurface(new SurfaceItem("item:a", "Row", null, "eco:test")
        {
            TargetId = new string('t', 512),
        }))).Should().BeTrue();
        (await IsAcceptedAsync(ItemSurface(new SurfaceItem("item:a", "Row", null, "eco:test"))))
            .Should().BeTrue();

        var provider = new FakeSurfaceProvider(ItemSurface(
            new SurfaceItem("item:a", "Row", null, "eco:test") { TargetId = "My Target 2" }));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, null)));
        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });
        snapshot.Surfaces.Should().ContainSingle();
        snapshot.Surfaces[0].Sections[0].Items[0].TargetId.Should().Be("My Target 2");
    }

    [Fact]
    public async Task Item_target_id_is_preserved_by_redaction_and_wire()
    {
        var provider = new FakeSurfaceProvider(ItemSurface(
            new SurfaceItem("item:a", "token=topsecret", "Bearer abcdef", "eco:test")
            {
                TargetId = "My Target 2",
            }));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, null)));

        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });

        var item = snapshot.Surfaces.Should().ContainSingle()
            .Subject.Sections[0].Items[0];
        item.Title.Should().NotContain("topsecret");
        item.Subtitle.Should().NotContain("abcdef");
        item.TargetId.Should().Be("My Target 2");

        var json = JsonSerializer.Serialize(
            snapshot, ApplicationApiJsonContext.Default.OverviewSnapshot);
        json.Should().Contain("\"targetId\":\"My Target 2\"")
            .And.NotContain("topsecret")
            .And.NotContain("abcdef");
        var received = JsonSerializer.Deserialize(
            json, ApplicationApiJsonContext.Default.OverviewSnapshot)!;
        received.Surfaces[0].Sections[0].Items[0].TargetId.Should().Be("My Target 2");
    }

    private static ModuleSurface ItemSurface(SurfaceItem item) =>
        Surface("library.screen", catalog: false) with
        {
            Sections = [new SurfaceSection("shelf", "Shelf", [item])],
        };

    private static async Task<bool> IsAcceptedAsync(ModuleSurface candidate)
    {
        var provider = new FakeSurfaceProvider(candidate);
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, null)));
        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });
        if (snapshot.Surfaces.Count == 1)
        {
            snapshot.Surfaces[0].Id.Should().Be(candidate.Id);
            snapshot.Diagnostics.Should().BeEmpty();
            return true;
        }
        snapshot.Surfaces.Should().BeEmpty();
        snapshot.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceInvalid);
        return false;
    }

    private static ModuleSurface GlyphSurface(SurfaceGlyph glyph) =>
        Screen(new SurfaceMount("nav.sidebar", SurfaceSlots.Sidebar) { Glyph = glyph });

    private static ModuleSurface Screen(params SurfaceMount[] mounts) =>
        Surface("library.screen", catalog: false) with { Mounts = mounts };

    private static SurfaceEdit ImportEdit(string surfaceId) =>
        new(surfaceId, SurfaceEditKinds.Import)
        {
            Favorites = ["canon:a"],
            Collections = [new SurfaceCollection("Favorites", ["canon:a"])],
        };

    private static ModuleSurfaceRegistry Registry(
        params (IModuleSurfaceProvider Provider, string? Owner)[] entries)
    {
        var registry = new ModuleSurfaceRegistry();
        foreach (var (provider, owner) in entries)
            registry.Register(provider, owner);
        return registry;
    }

    private static ModuleSurfaceRegistry OrganizedRegistry(
        params (IModuleSurfaceProvider Provider, string? Owner)[] entries)
    {
        var registry = Registry(entries);
        foreach (var (_, owner) in entries)
        {
            if (owner is not null)
                registry.MarkOrganizer(owner);
        }
        return registry;
    }

    private static ModuleSurface Surface(
        string id,
        int version = 1,
        bool catalog = true,
        string title = "Library",
        string gameTitle = "Game A",
        string? itemSubtitle = "Sub",
        bool favorite = true)
    {
        return new ModuleSurface(
            id,
            title,
            [
                new SurfaceSection(
                    "shelf",
                    "Shelf",
                    [new SurfaceItem("item:a", "Game A", itemSubtitle, "eco:test")]),
            ])
        {
            Version = version,
            Catalog = catalog
                ? new SurfaceCatalog(
                    [
                        new SurfaceGame("canon:a", "eco:test", gameTitle, Favorite: favorite, Hidden: false)
                        {
                            Aliases = ["eco:alias"],
                        },
                    ],
                    [new SurfaceCollection("Favorites", ["canon:a"])])
                : null,
        };
    }

    private sealed class FakeSurfaceProvider(ModuleSurface surface) : IModuleSurfaceProvider
    {
        public ModuleSurface Surface { get; set; } = surface;

        public Exception? ReadFailure { get; init; }

        public Exception? EditFailure { get; init; }

        public Action<SurfaceEdit>? OnEdit { get; set; }

        public bool ReadCalled { get; private set; }

        public List<SurfaceEdit> Edits { get; } = [];

        public Task<ModuleSurface> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalled = true;
            if (ReadFailure is not null)
                throw ReadFailure;
            return Task.FromResult(Surface);
        }

        public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Edits.Add(edit);
            if (EditFailure is not null)
                throw EditFailure;
            OnEdit?.Invoke(edit);
            return Task.FromResult(Surface);
        }
    }

    private sealed class FakeModuleDispatcher : IApplicationModuleDispatcher
    {
        public Func<object, string?> ModuleOwner { get; init; } = _ => null;

        public Action<object, string>? OnAuthorize { get; init; }

        public void Authorize(object contribution, string operation) =>
            OnAuthorize?.Invoke(contribution, operation);

        public string? ModuleIdOf(object contribution) => ModuleOwner(contribution);

        public Task<T> DispatchAsync<T>(
            object contribution,
            string operation,
            Func<CancellationToken, Task<T>> inProcess,
            CancellationToken ct = default) =>
            inProcess(ct);
    }
}
