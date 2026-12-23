using FluentAssertions;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class SurfaceInstallApiTests
{
    private static readonly string RevisionA = new('a', 128);
    private static readonly string RevisionB = new('b', 128);
    private const string SurfaceId = "proton.tools";
    private const string OfferItemId = "proton.offer:ge";

    [Fact]
    public async Task Plan_binds_offer_identity_and_install_reports_actual_stages()
    {
        var provider = new FakeSurfaceInstaller(OfferSurface())
        {
            Stages = ["downloading", "extracting", "verifying"],
        };
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, "proton")));
        var api = runtime.Api.Should().BeAssignableTo<ISurfaceInstallApi>().Which;
        var request = Request();

        var plan = await api.PlanSurfaceInstallAsync(request);

        plan.PlanId.Should().StartWith("surface.install:");
        plan.CanApply.Should().BeTrue();
        plan.Diagnostics.Should().BeEmpty();
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        plan.Effects.Should().Contain(effect =>
            effect.Kind == EffectKind.Write
            && effect.Scope == "surface:proton.tools/item:proton.offer:ge");
        plan.Effects.Should().Contain(effect =>
            effect.Kind == EffectKind.Network
            && effect.Scope == "surface:proton.tools/provider:proton-ge");
        provider.ReadCalled.Should().BeTrue();
        provider.InstallCalls.Should().Be(0);

        var consent = new ConsentGrant(
            plan.PlanId,
            plan.PlanHash,
            [EffectKind.Write, EffectKind.Network]);
        var handle = await api.InstallSurfacePackageAsync(request, consent);
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var events = ApiFixtures.CollectSync(handle.Watch(0));

        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.IsSuccess.Should().BeTrue();
        outcome.Value.Should().BeTrue();
        outcome.Error.Should().BeNull();
        provider.Installs.Should().ContainSingle();
        provider.Installs[0].ItemId.Should().Be(OfferItemId);
        provider.Installs[0].Revision.Should().Be(RevisionA);
        events.OfType<OperationProgressEvent>()
            .Select(evt => evt.Progress.Stage)
            .Should().Equal("downloading", "extracting", "verifying");
        events.OfType<OperationFinishedEvent>().Should().ContainSingle(evt =>
            evt.Status == OperationStatus.Succeeded && evt.Error == null);
        runtime.State.Snapshot().Revision.Should().BeGreaterThan(0);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stateEvents = await ApiFixtures.CollectUntilAsync(
            runtime.Api.WatchStateAsync(new StateCursor(0, "gen-1", runtime.State.Snapshot().DaemonEpoch)),
            evt => evt is DomainChangedEvent domain && domain.Domain == "surfaces",
            cts.Token);
        stateEvents.OfType<DomainChangedEvent>().Should().Contain(evt =>
            evt.Domain == "surfaces" && evt.OperationId == handle.OperationId);
    }

    [Fact]
    public async Task Install_requires_the_exact_reviewed_plan_before_any_provider_invocation()
    {
        var provider = new FakeSurfaceInstaller(OfferSurface());
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, "proton")));
        var api = (ISurfaceInstallApi)runtime.Api;
        var request = Request();
        var plan = await api.PlanSurfaceInstallAsync(request);

        var missing = () => api.InstallSurfacePackageAsync(request, new ConsentGrant());
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var wrongHash = () => api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(plan.PlanId, "wrong", [EffectKind.Write, EffectKind.Network]));
        (await wrongHash.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var wrongId = () => api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant("other-plan", plan.PlanHash, [EffectKind.Write, EffectKind.Network]));
        (await wrongId.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var missingNetwork = () => api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write]));
        (await missingNetwork.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        provider.InstallCalls.Should().Be(0);
        (await runtime.Api.QueryOperationsAsync(new OperationsQuery())).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Install_is_idempotent_while_live_and_conflicts_on_changed_consent()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeSurfaceInstaller(OfferSurface())
        {
            OnInstall = async ct =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct);
            },
        };
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, "proton")));
        var api = (ISurfaceInstallApi)runtime.Api;
        var request = Request();
        var plan = await api.PlanSurfaceInstallAsync(request);
        var consent = new ConsentGrant(
            plan.PlanId,
            plan.PlanHash,
            [EffectKind.Write, EffectKind.Network]);

        var first = await api.InstallSurfacePackageAsync(
            request, consent, idempotencyKey: "surface-install-key");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var joined = await api.InstallSurfacePackageAsync(
            request, consent, idempotencyKey: "surface-install-key");
        joined.AlreadyRunning.Should().BeTrue();
        joined.OperationId.Should().Be(first.OperationId);

        var changedConsent = new ConsentGrant(
            plan.PlanId,
            plan.PlanHash,
            [EffectKind.Write, EffectKind.Network, EffectKind.Read]);
        var conflict = () => api.InstallSurfacePackageAsync(
            request, changedConsent, idempotencyKey: "surface-install-key");
        (await conflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        release.TrySetResult();
        var outcome = await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        provider.Installs.Should().ContainSingle();
    }

    [Fact]
    public async Task Stale_and_changed_offer_requests_are_refused_without_installing()
    {
        var provider = new FakeSurfaceInstaller(OfferSurface());
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, "proton")));
        var api = (ISurfaceInstallApi)runtime.Api;
        var request = Request();

        var plan = await api.PlanSurfaceInstallAsync(request);
        var consent = new ConsentGrant(
            plan.PlanId,
            plan.PlanHash,
            [EffectKind.Write, EffectKind.Network]);

        var staleRevision = () => api.PlanSurfaceInstallAsync(
            request with { Revision = RevisionB });
        (await staleRevision.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceInstallCodes.Stale);

        runtime.State.PublishDomain("unrelated");
        var stalePlan = () => api.InstallSurfacePackageAsync(request, consent);
        (await stalePlan.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        provider.Surface = OfferSurface(revision: RevisionB);
        var changedOffer = () => api.InstallSurfacePackageAsync(request, consent);
        (await changedOffer.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceInstallCodes.Stale);

        provider.InstallCalls.Should().Be(0);
    }

    [Fact]
    public async Task Malformed_unknown_and_non_offer_requests_fail_without_installing()
    {
        var provider = new FakeSurfaceInstaller(OfferSurface());
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, "proton")));
        var api = (ISurfaceInstallApi)runtime.Api;

        var malformed = new (SurfaceInstallRequest Request, string Because)[]
        {
            (new("not qualified", OfferItemId, RevisionA), "unqualified surface id"),
            (new(SurfaceId, "bad id", RevisionA), "unsafe item id"),
            (new(SurfaceId, OfferItemId, new string('A', 128)), "uppercase revision"),
            (new(SurfaceId, OfferItemId, new string('a', 127)), "short revision"),
            (new(SurfaceId, OfferItemId, new string('g', 128)), "non-hex revision"),
        };
        foreach (var (request, because) in malformed)
        {
            var plan = () => api.PlanSurfaceInstallAsync(request);
            (await plan.Should().ThrowAsync<ApiException>(because: because))
                .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
            var install = () => api.InstallSurfacePackageAsync(request, new ConsentGrant());
            (await install.Should().ThrowAsync<ApiException>(because: because))
                .Which.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        }
        provider.ReadCalled.Should().BeFalse();
        provider.InstallCalls.Should().Be(0);

        var unknownItem = () => api.PlanSurfaceInstallAsync(Request(itemId: "proton.offer:missing"));
        (await unknownItem.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceInstallCodes.ItemNotFound);

        var plainProvider = new FakePlainProvider(OfferSurface());
        var plainRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((plainProvider, "proton")));
        var notInstaller = () => ((ISurfaceInstallApi)plainRuntime.Api)
            .PlanSurfaceInstallAsync(Request());
        (await notInstaller.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceInstallCodes.Unsupported);
        plainProvider.EditCalls.Should().Be(0);

        var noPackageProvider = new FakeSurfaceInstaller(SurfaceWithItem(
            new SurfaceItem(OfferItemId, "Informational", "No package")));
        var noPackageRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((noPackageProvider, "proton")));
        var noPackage = () => ((ISurfaceInstallApi)noPackageRuntime.Api)
            .PlanSurfaceInstallAsync(Request());
        (await noPackage.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceInstallCodes.Unsupported);
        noPackageProvider.InstallCalls.Should().Be(0);
    }

    [Fact]
    public async Task Surface_resolution_rejects_ambiguous_duplicate_owner_and_unavailable_providers()
    {
        var request = Request();

        var ambiguousFirst = new FakeSurfaceInstaller(OfferSurface());
        var ambiguousSecond = new FakeSurfaceInstaller(OfferSurface());
        var ambiguousRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry(
                (ambiguousFirst, "proton"), (ambiguousSecond, "proton")));
        var ambiguous = () => ((ISurfaceInstallApi)ambiguousRuntime.Api)
            .PlanSurfaceInstallAsync(request);
        (await ambiguous.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceAmbiguous);
        ambiguousFirst.InstallCalls.Should().Be(0);
        ambiguousSecond.InstallCalls.Should().Be(0);

        var duplicateItemSurface = new ModuleSurface(
            SurfaceId,
            "Proton",
            [
                new SurfaceSection(
                    "proton.offers",
                    "Available builds",
                    [OfferItem(), OfferItem()]),
            ]);
        var duplicateProvider = new FakeSurfaceInstaller(duplicateItemSurface);
        var duplicateRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((duplicateProvider, "proton")));
        var duplicate = () => ((ISurfaceInstallApi)duplicateRuntime.Api)
            .PlanSurfaceInstallAsync(request);
        (await duplicate.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceInvalid);
        duplicateProvider.InstallCalls.Should().Be(0);

        var ownerMismatchProvider = new FakeSurfaceInstaller(OfferSurface());
        var ownerMismatchRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((ownerMismatchProvider, "other")));
        var ownerMismatch = () => ((ISurfaceInstallApi)ownerMismatchRuntime.Api)
            .PlanSurfaceInstallAsync(request);
        (await ownerMismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceOwnerMismatch);
        ownerMismatchProvider.InstallCalls.Should().Be(0);

        var admittedMismatchProvider = new FakeSurfaceInstaller(OfferSurface());
        var admittedMismatchRuntime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry((admittedMismatchProvider, "proton"));
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "someone-else",
                };
            });
        var admittedMismatch = () => ((ISurfaceInstallApi)admittedMismatchRuntime.Api)
            .PlanSurfaceInstallAsync(request);
        (await admittedMismatch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceOwnerMismatch);
        admittedMismatchProvider.InstallCalls.Should().Be(0);

        var unavailableProvider = new FakeSurfaceInstaller(OfferSurface())
        {
            ReadFailure = new InvalidOperationException("store unavailable token=secret"),
        };
        var unavailableRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((unavailableProvider, "proton")));
        var unavailable = () => ((ISurfaceInstallApi)unavailableRuntime.Api)
            .PlanSurfaceInstallAsync(request);
        var unavailableError = (await unavailable.Should().ThrowAsync<ApiException>()).Which.Error;
        unavailableError.Code.Should().Be(SurfaceErrorCodes.SurfaceUnavailable);
        unavailableError.Message.Should().NotContain("secret");
        unavailableProvider.InstallCalls.Should().Be(0);

        var refusedProvider = new FakeSurfaceInstaller(OfferSurface());
        var refusedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry((refusedProvider, "proton"));
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "proton",
                    OnAuthorize = (_, _) => throw new ApiException(new ApiError(
                        "sandbox.unavailable",
                        "module is sandboxed")),
                };
            });
        var refused = () => ((ISurfaceInstallApi)refusedRuntime.Api)
            .PlanSurfaceInstallAsync(request);
        (await refused.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        refusedProvider.InstallCalls.Should().Be(0);
    }

    [Fact]
    public async Task Non_offer_conditions_and_missing_registry_fail_closed()
    {
        var request = Request();
        var noRegistry = ApiFixtures.Runtime([]);
        noRegistry.Api.Should().BeAssignableTo<ISurfaceInstallApi>();
        var planMissing = () => ((ISurfaceInstallApi)noRegistry.Api)
            .PlanSurfaceInstallAsync(request);
        (await planMissing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        var installMissing = () => ((ISurfaceInstallApi)noRegistry.Api)
            .InstallSurfacePackageAsync(request, new ConsentGrant());
        (await installMissing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);

        var unknownProvider = new FakeSurfaceInstaller(OfferSurface("other.surface"));
        var unknownRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((unknownProvider, null)));
        var unknownSurface = () => ((ISurfaceInstallApi)unknownRuntime.Api)
            .PlanSurfaceInstallAsync(request);
        (await unknownSurface.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceNotFound);
        unknownProvider.InstallCalls.Should().Be(0);

        var incompatible = new FakeSurfaceInstaller(
            OfferSurface(compatible: false));
        var incompatibleRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((incompatible, "proton")));
        var incompatibleApi = (ISurfaceInstallApi)incompatibleRuntime.Api;
        var incompatiblePlan = await incompatibleApi.PlanSurfaceInstallAsync(request);
        incompatiblePlan.CanApply.Should().BeFalse();
        incompatiblePlan.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceInstallCodes.Incompatible);
        var incompatibleInstall = () => incompatibleApi.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(
                incompatiblePlan.PlanId,
                incompatiblePlan.PlanHash,
                [EffectKind.Write, EffectKind.Network]));
        (await incompatibleInstall.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        incompatible.InstallCalls.Should().Be(0);

        var installed = new FakeSurfaceInstaller(OfferSurface(installed: true));
        var installedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((installed, "proton")));
        var installedApi = (ISurfaceInstallApi)installedRuntime.Api;
        var installedPlan = await installedApi.PlanSurfaceInstallAsync(request);
        installedPlan.CanApply.Should().BeFalse();
        installedPlan.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceInstallCodes.Installed);
        var installedInstall = () => installedApi.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(
                installedPlan.PlanId,
                installedPlan.PlanHash,
                [EffectKind.Write, EffectKind.Network]));
        (await installedInstall.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        installed.InstallCalls.Should().Be(0);
    }

    [Fact]
    public async Task Package_metadata_bounds_and_ascii_revision_are_validated_on_reads()
    {
        var validPackage = new SurfacePackage(
            new string('v', 128),
            new string('p', 128),
            new string('c', 64),
            new string('a', 64),
            0,
            RevisionA,
            Compatible: true,
            Installed: false)
        {
            Target = "Steam",
            ReleaseTag = "GE-Proton9-25",
            UpdateFrom = "GE-Proton9-20",
            CanRemove = true,
        };
        var validProvider = new FakeSurfaceInstaller(SurfaceWithPackage(validPackage));
        var validRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((validProvider, "proton")));
        var validPlan = await ((ISurfaceInstallApi)validRuntime.Api)
            .PlanSurfaceInstallAsync(Request());
        validPlan.CanApply.Should().BeTrue();
        var validWrite = validPlan.Effects.Should().ContainSingle(
            effect => effect.Kind == EffectKind.Write).Which;
        validWrite.Detail.Should().Contain("Steam").And.Contain("GE-Proton9-25");

        var secretPackage = validPackage with
        {
            Target = "Steam password=hidden-target",
            UpdateFrom = "old secret=hidden-source",
        };
        var secretProvider = new FakeSurfaceInstaller(SurfaceWithPackage(secretPackage));
        var secretRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((secretProvider, "proton")));
        var secretPlan = await ((ISurfaceInstallApi)secretRuntime.Api)
            .PlanSurfaceInstallAsync(Request());
        var secretDetail = secretPlan.Effects.Should().ContainSingle(
            effect => effect.Kind == EffectKind.Write).Which.Detail;
        secretDetail.Should().NotContain("hidden-target").And.NotContain("hidden-source");
        secretDetail.Should().Contain("***");

        var invalidPackages = new (string Because, SurfacePackage Package)[]
        {
            ("short revision", validPackage with { Revision = new string('a', 127) }),
            ("uppercase revision", validPackage with { Revision = new string('A', 128) }),
            ("non-hex revision", validPackage with { Revision = new string('g', 128) }),
            ("non-ascii revision", validPackage with { Revision = new string('a', 127) + "\u00e9" }),
            ("negative bytes", validPackage with { Bytes = -1 }),
            ("version too long", validPackage with { Version = new string('v', 129) }),
            ("provider too long", validPackage with { Provider = new string('p', 129) }),
            ("channel too long", validPackage with { Channel = new string('c', 65) }),
            ("architecture too long", validPackage with { Architecture = new string('a', 65) }),
            ("path in version", validPackage with { Version = "../GE-Proton" }),
            ("non-ascii provider", validPackage with { Provider = "proton\u00e9" }),
            ("target too long", validPackage with { Target = new string('t', 65) }),
            ("target control", validPackage with { Target = "Steam\nInjected" }),
            ("release tag URL", validPackage with { ReleaseTag = "https://example.test/tag" }),
            ("release tag too long", validPackage with { ReleaseTag = new string('t', 129) }),
            ("release tag scheme", validPackage with { ReleaseTag = "http:tag" }),
            ("update from too long", validPackage with { UpdateFrom = new string('u', 129) }),
            ("update from control", validPackage with { UpdateFrom = "old\u0000" }),
        };
        foreach (var (because, package) in invalidPackages)
        {
            var provider = new FakeSurfaceInstaller(SurfaceWithPackage(package));
            var runtime = ApiFixtures.Runtime(
                [],
                configure: deps => deps.Surfaces = Registry((provider, "proton")));
            var snapshot = await runtime.Api.GetOverviewAsync(
                new OverviewQuery(IncludeAccounts: true, IncludeStats: true)
                {
                    IncludeSurfaces = true,
                });
            snapshot.Surfaces.Should().BeEmpty(because);
            snapshot.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == SurfaceErrorCodes.SurfaceInvalid, because);

            var plan = () => ((ISurfaceInstallApi)runtime.Api)
                .PlanSurfaceInstallAsync(Request());
            (await plan.Should().ThrowAsync<ApiException>(because: because))
                .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceInvalid);
            provider.InstallCalls.Should().Be(0);
        }

        var invalidRelated = new FakeSurfaceInstaller(SurfaceWithItem(
            new SurfaceItem(OfferItemId, "GE-Proton 11-18", "Stable")
            {
                Package = validPackage,
                RelatedItemId = "bad related id",
            }));
        var invalidRelatedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((invalidRelated, "proton")));
        var invalidRelatedSnapshot = await invalidRelatedRuntime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true)
            {
                IncludeSurfaces = true,
            });
        invalidRelatedSnapshot.Surfaces.Should().BeEmpty();
        invalidRelatedSnapshot.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceInvalid);
        var invalidRelatedPlan = () => ((ISurfaceInstallApi)invalidRelatedRuntime.Api)
            .PlanSurfaceInstallAsync(Request());
        (await invalidRelatedPlan.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceInvalid);
    }

    [Fact]
    public async Task Provider_refusals_are_redacted_and_cancellation_is_reported()
    {
        var request = Request();

        var typedProvider = new FakeSurfaceInstaller(OfferSurface())
        {
            InstallFailure = new SurfaceEditException(
                "surface.install-stale", "token=supersecret"),
        };
        var typedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((typedProvider, "proton")));
        var typedHandle = await StartInstallAsync(typedRuntime, request);
        var typedOutcome = await typedHandle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        typedOutcome.Status.Should().Be(OperationStatus.Failed);
        typedOutcome.Error!.Code.Should().Be("surface.install-stale");
        typedOutcome.Error.Message.Should().NotContain("supersecret");
        typedOutcome.Error.Message.Should().Contain("***");

        var genericProvider = new FakeSurfaceInstaller(OfferSurface())
        {
            InstallFailure = new InvalidOperationException("password=hunter2"),
        };
        var genericRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((genericProvider, "proton")));
        var genericHandle = await StartInstallAsync(genericRuntime, request);
        var genericOutcome = await genericHandle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        genericOutcome.Status.Should().Be(OperationStatus.Failed);
        genericOutcome.Error!.Code.Should().Be(SurfaceInstallCodes.Rejected);
        genericOutcome.Error.Message.Should().NotContain("hunter2");
        genericOutcome.Error.Details!["reason"].Should().NotContain("hunter2");

        var unsupportedProvider = new FakeSurfaceInstaller(OfferSurface())
        {
            InstallFailure = new NotSupportedException("unavailable locally"),
        };
        var unsupportedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((unsupportedProvider, "proton")));
        var unsupportedHandle = await StartInstallAsync(unsupportedRuntime, request);
        var unsupportedOutcome = await unsupportedHandle.WaitAsync()
            .WaitAsync(TimeSpan.FromSeconds(5));
        unsupportedOutcome.Status.Should().Be(OperationStatus.Failed);
        unsupportedOutcome.Error!.Code.Should().Be(SurfaceInstallCodes.Unsupported);

        var cancelStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelProvider = new FakeSurfaceInstaller(OfferSurface())
        {
            OnInstall = async ct =>
            {
                cancelStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            },
        };
        var cancelRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((cancelProvider, "proton")));
        var cancelHandle = await StartInstallAsync(cancelRuntime, request);
        await cancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var cancel = await cancelRuntime.Api.CancelOperationAsync(cancelHandle.OperationId);
        cancel.Accepted.Should().BeTrue();
        var canceledOutcome = await cancelHandle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        canceledOutcome.Status.Should().Be(OperationStatus.Canceled);
        canceledOutcome.Error.Should().BeNull();
        cancelProvider.InstallCalls.Should().Be(1);
        cancelRuntime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Authorized_module_placement_runs_the_installer()
    {
        var provider = new FakeSurfaceInstaller(OfferSurface());
        var operations = new List<string>();
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry((provider, "proton"));
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "proton",
                    OnAuthorize = (_, operation) => operations.Add(operation),
                };
            });
        var request = Request();
        var api = (ISurfaceInstallApi)runtime.Api;
        var plan = await api.PlanSurfaceInstallAsync(request);
        var handle = await api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(
                plan.PlanId,
                plan.PlanHash,
                [EffectKind.Write, EffectKind.Network]));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        provider.InstallCalls.Should().Be(1);
        operations.Should().Contain("surface.install");
    }

    [Fact]
    public async Task Plan_hash_binds_package_metadata_and_separates_remove_kind()
    {
        var baseItem = OfferItem();
        var provider = new FakeSurfaceInstaller(SurfaceWithItem(baseItem));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, "proton")));
        var api = (ISurfaceInstallApi)runtime.Api;
        var basePlan = await api.PlanSurfaceInstallAsync(Request());

        var variants = new (string Because, SurfacePackage Package)[]
        {
            ("target", baseItem.Package! with { Target = "Rook" }),
            ("release tag", baseItem.Package! with { ReleaseTag = "GE-Proton11-18" }),
            ("update from", baseItem.Package! with { UpdateFrom = "GE-Proton11-17" }),
            ("can remove", baseItem.Package! with { CanRemove = true }),
        };
        foreach (var (because, package) in variants)
        {
            provider.Surface = SurfaceWithItem(new SurfaceItem(
                baseItem.Id,
                baseItem.Title,
                baseItem.Subtitle,
                baseItem.GameId)
            {
                Package = package,
            });
            var variantPlan = await api.PlanSurfaceInstallAsync(Request());
            variantPlan.PlanHash.Should().NotBe(basePlan.PlanHash, "because {0} changed", because);
        }

        provider.Surface = RemovableSurface();
        var removePlan = await api.PlanSurfaceInstallAsync(Request() with { Remove = true });
        removePlan.PlanId.Should().StartWith("surface.remove:");
        removePlan.PlanHash.Should().NotBe(basePlan.PlanHash);
    }

    [Fact]
    public async Task Remove_plan_is_distinct_delete_and_apply_calls_remover()
    {
        var provider = new FakeSurfaceInstaller(RemovableSurface())
        {
            RemoveStages = ["checking-usage", "removing"],
        };
        var operations = new List<string>();
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry((provider, "proton"));
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "proton",
                    OnAuthorize = (_, operation) => operations.Add(operation),
                };
            });
        var api = (ISurfaceInstallApi)runtime.Api;
        var request = Request() with { Remove = true };

        var plan = await api.PlanSurfaceInstallAsync(request);

        plan.PlanId.Should().StartWith("surface.remove:");
        plan.CanApply.Should().BeTrue();
        plan.Diagnostics.Should().BeEmpty();
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Delete]);
        var effect = plan.Effects.Should().ContainSingle().Which;
        effect.Kind.Should().Be(EffectKind.Delete);
        effect.Scope.Should().Be("surface:proton.tools/item:proton.offer:ge");
        effect.Detail.Should().Contain("GE-Proton11-18").And.Contain("Rook");
        provider.RemoveCalls.Should().Be(0);

        var missingDelete = () => api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write]));
        (await missingDelete.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        provider.RemoveCalls.Should().Be(0);

        var handle = await api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Delete]));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var events = ApiFixtures.CollectSync(handle.Watch(0));

        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().BeTrue();
        provider.Removes.Should().ContainSingle();
        provider.Removes[0].ItemId.Should().Be(OfferItemId);
        provider.Removes[0].Revision.Should().Be(RevisionA);
        provider.InstallCalls.Should().Be(0);
        operations.Should().Contain("surface.remove");
        events.OfType<OperationProgressEvent>()
            .Select(evt => evt.Progress.Stage)
            .Should().Equal("checking-usage", "removing");
        runtime.State.Snapshot().Revision.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Remove_rejects_missing_capability_non_removable_and_provider_refusals()
    {
        var installOnly = new FakeInstallOnlyInstaller(RemovableSurface());
        var installOnlyRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((installOnly, "proton")));
        var unsupported = () => ((ISurfaceInstallApi)installOnlyRuntime.Api)
            .PlanSurfaceInstallAsync(Request() with { Remove = true });
        (await unsupported.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceInstallCodes.RemoveUnsupported);
        installOnly.InstallCalls.Should().Be(0);

        var notInstalled = new FakeSurfaceInstaller(
            RemovableSurface(installed: false, canRemove: true));
        var notInstalledRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((notInstalled, "proton")));
        var notInstalledApi = (ISurfaceInstallApi)notInstalledRuntime.Api;
        var notInstalledPlan = await notInstalledApi.PlanSurfaceInstallAsync(
            Request() with { Remove = true });
        notInstalledPlan.CanApply.Should().BeFalse();
        notInstalledPlan.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceInstallCodes.RemoveNotInstalled);
        var notInstalledApply = () => notInstalledApi.InstallSurfacePackageAsync(
            Request() with { Remove = true },
            new ConsentGrant(
                notInstalledPlan.PlanId,
                notInstalledPlan.PlanHash,
                [EffectKind.Delete]));
        (await notInstalledApply.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        notInstalled.RemoveCalls.Should().Be(0);

        var locked = new FakeSurfaceInstaller(
            RemovableSurface(installed: true, canRemove: false));
        var lockedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((locked, "proton")));
        var lockedApi = (ISurfaceInstallApi)lockedRuntime.Api;
        var lockedPlan = await lockedApi.PlanSurfaceInstallAsync(
            Request() with { Remove = true });
        lockedPlan.CanApply.Should().BeFalse();
        lockedPlan.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceInstallCodes.RemoveUnsupported);
        locked.RemoveCalls.Should().Be(0);

        var missingItem = () => ((ISurfaceInstallApi)lockedRuntime.Api)
            .PlanSurfaceInstallAsync(
                Request(itemId: "proton.offer:missing") with { Remove = true });
        (await missingItem.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceInstallCodes.ItemNotFound);

        var staleRevision = () => ((ISurfaceInstallApi)lockedRuntime.Api)
            .PlanSurfaceInstallAsync(
                Request(revision: RevisionB) with { Remove = true });
        (await staleRevision.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceInstallCodes.Stale);

        var typed = new FakeSurfaceInstaller(RemovableSurface())
        {
            RemoveFailure = new SurfaceEditException(
                "surface.remove-in-use", "token=supersecret"),
        };
        var typedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((typed, "proton")));
        var typedOutcome = await StartRemoveAsync(typedRuntime, Request() with { Remove = true });
        var typedOutcomeResult = await typedOutcome.WaitAsync()
            .WaitAsync(TimeSpan.FromSeconds(5));
        typedOutcomeResult.Status.Should().Be(OperationStatus.Failed);
        typedOutcomeResult.Error!.Code.Should().Be("surface.remove-in-use");
        typedOutcomeResult.Error.Message.Should().NotContain("supersecret");

        var generic = new FakeSurfaceInstaller(RemovableSurface())
        {
            RemoveFailure = new InvalidOperationException("password=hunter2"),
        };
        var genericRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((generic, "proton")));
        var genericOutcome = await StartRemoveAsync(
            genericRuntime, Request() with { Remove = true });
        var genericOutcomeResult = await genericOutcome.WaitAsync()
            .WaitAsync(TimeSpan.FromSeconds(5));
        genericOutcomeResult.Status.Should().Be(OperationStatus.Failed);
        genericOutcomeResult.Error!.Code.Should().Be(SurfaceInstallCodes.RemoveRejected);
        genericOutcomeResult.Error.Message.Should().NotContain("hunter2");

        var unsupportedProvider = new FakeSurfaceInstaller(RemovableSurface())
        {
            RemoveFailure = new NotSupportedException("unavailable locally"),
        };
        var unsupportedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((unsupportedProvider, "proton")));
        var unsupportedOutcome = await StartRemoveAsync(
            unsupportedRuntime, Request() with { Remove = true });
        var unsupportedOutcomeResult = await unsupportedOutcome.WaitAsync()
            .WaitAsync(TimeSpan.FromSeconds(5));
        unsupportedOutcomeResult.Status.Should().Be(OperationStatus.Failed);
        unsupportedOutcomeResult.Error!.Code.Should().Be(SurfaceInstallCodes.RemoveUnsupported);

        var refused = new FakeSurfaceInstaller(RemovableSurface());
        var refusedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry((refused, "proton"));
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "proton",
                    OnAuthorize = (_, _) => throw new ApiException(new ApiError(
                        "sandbox.unavailable",
                        "module is sandboxed")),
                };
            });
        var refusedPlan = () => ((ISurfaceInstallApi)refusedRuntime.Api)
            .PlanSurfaceInstallAsync(Request() with { Remove = true });
        (await refusedPlan.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        refused.RemoveCalls.Should().Be(0);
    }

    [Fact]
    public async Task Update_offer_installs_alongside_previous_version_without_delete()
    {
        var previous = new SurfaceItem("proton.tool:ge", "GE-Proton 9-20", "Rook")
        {
            Package = new SurfacePackage(
                "GE-Proton9-20",
                "proton-ge",
                "stable",
                "x86_64",
                1,
                RevisionA,
                Compatible: true,
                Installed: true)
            {
                Target = "Rook",
                ReleaseTag = "GE-Proton9-20",
                CanRemove = true,
            },
        };
        var gameRow = new SurfaceItem(
            "proton.game:eco",
            "Eco",
            "GE-Proton 9-25")
        {
            RelatedItemId = "proton.tool:ge",
        };
        var offer = new SurfaceItem(OfferItemId, "GE-Proton 9-25", "Update")
        {
            Package = new SurfacePackage(
                "GE-Proton9-25",
                "proton-ge",
                "stable",
                "x86_64",
                2,
                RevisionB,
                Compatible: true,
                Installed: false)
            {
                Target = "Rook",
                ReleaseTag = "GE-Proton9-25",
                UpdateFrom = "GE-Proton 9-20",
            },
        };
        var surface = new ModuleSurface(
            SurfaceId,
            "Proton",
            [
                new SurfaceSection(
                    "proton.games.rook",
                    "Games",
                    [gameRow]),
                new SurfaceSection("proton.rook.tools", "Installed", [previous]),
                new SurfaceSection("proton.rook.offers", "Available", [offer]),
            ]);
        var provider = new FakeSurfaceInstaller(surface);
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry((provider, "proton")));
        var api = (ISurfaceInstallApi)runtime.Api;
        var request = new SurfaceInstallRequest(SurfaceId, OfferItemId, RevisionB);

        var plan = await api.PlanSurfaceInstallAsync(request);

        plan.PlanId.Should().StartWith("surface.install:");
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        plan.Effects.Should().NotContain(effect => effect.Kind == EffectKind.Delete);
        var write = plan.Effects.Should().ContainSingle(
            effect => effect.Kind == EffectKind.Write).Which;
        write.Detail.Should()
            .Contain("GE-Proton9-25")
            .And.Contain("Rook")
            .And.Contain("GE-Proton 9-20")
            .And.Contain("previous stays installed");

        var handle = await api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write, EffectKind.Network]));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        outcome.Status.Should().Be(OperationStatus.Succeeded);
        provider.Installs.Should().ContainSingle();
        provider.Installs[0].ItemId.Should().Be(OfferItemId);
        provider.Installs[0].Revision.Should().Be(RevisionB);
        provider.Removes.Should().BeEmpty();
        var items = provider.Surface.Sections.SelectMany(section => section.Items).ToArray();
        items.Should().Contain(item =>
            item.Id == "proton.tool:ge" && item.Package!.Installed);
        items.Should().Contain(item =>
            item.Id == OfferItemId && item.Package!.Installed);
    }

    private static async Task<OperationHandle<bool>> StartRemoveAsync(
        ApplicationRuntime runtime, SurfaceInstallRequest request)
    {
        var api = (ISurfaceInstallApi)runtime.Api;
        var plan = await api.PlanSurfaceInstallAsync(request);
        return await api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Delete]));
    }

    private static ModuleSurface RemovableSurface(
        bool installed = true,
        bool canRemove = true) =>
        SurfaceWithItem(new SurfaceItem(OfferItemId, "GE-Proton 11-18", "Installed tool")
        {
            Package = new SurfacePackage(
                "GE-Proton11-18",
                "proton-ge",
                "stable",
                "x86_64",
                598_890_723,
                RevisionA,
                Compatible: true,
                Installed: installed)
            {
                Target = "Rook",
                ReleaseTag = "GE-Proton11-18",
                CanRemove = canRemove,
            },
        });

    private static async Task<OperationHandle<bool>> StartInstallAsync(
        ApplicationRuntime runtime, SurfaceInstallRequest request)
    {
        var api = (ISurfaceInstallApi)runtime.Api;
        var plan = await api.PlanSurfaceInstallAsync(request);
        return await api.InstallSurfacePackageAsync(
            request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write, EffectKind.Network]));
    }

    private static SurfaceInstallRequest Request(
        string surfaceId = SurfaceId,
        string itemId = OfferItemId,
        string? revision = null) =>
        new(surfaceId, itemId, revision ?? RevisionA);

    private static SurfaceItem OfferItem(
        string? revision = null,
        bool compatible = true,
        bool installed = false) =>
        new(OfferItemId, "GE-Proton 11-18", "Stable · x86_64 · 571 MiB")
        {
            Package = new SurfacePackage(
                "GE-Proton11-18",
                "proton-ge",
                "stable",
                "x86_64",
                598_890_723,
                revision ?? RevisionA,
                compatible,
                installed),
        };

    private static ModuleSurface OfferSurface(
        string surfaceId = SurfaceId,
        string? revision = null,
        bool compatible = true,
        bool installed = false) =>
        SurfaceWithItem(OfferItem(revision, compatible, installed), surfaceId);

    private static ModuleSurface SurfaceWithPackage(SurfacePackage package) =>
        SurfaceWithItem(new SurfaceItem(OfferItemId, "GE-Proton 11-18", "Stable")
        {
            Package = package,
        });

    private static ModuleSurface SurfaceWithItem(
        SurfaceItem item,
        string surfaceId = SurfaceId) =>
        new(
            surfaceId,
            "Proton",
            [new SurfaceSection("proton.offers", "Available builds", [item])]);

    private static ModuleSurfaceRegistry Registry(
        params (IModuleSurfaceProvider Provider, string? Owner)[] entries)
    {
        var registry = new ModuleSurfaceRegistry();
        foreach (var (provider, owner) in entries)
            registry.Register(provider, owner);
        return registry;
    }

    private sealed class FakeSurfaceInstaller(ModuleSurface surface) : ISurfacePackageRemover
    {
        public ModuleSurface Surface { get; set; } = surface;

        public Exception? ReadFailure { get; init; }

        public Exception? InstallFailure { get; init; }

        public Exception? RemoveFailure { get; init; }

        public IReadOnlyList<string> Stages { get; init; } = [];

        public IReadOnlyList<string> RemoveStages { get; init; } = [];

        public Func<CancellationToken, Task>? OnInstall { get; init; }

        public Func<CancellationToken, Task>? OnRemove { get; init; }

        public bool ReadCalled { get; private set; }

        public List<(string ItemId, string Revision)> Installs { get; } = [];

        public List<(string ItemId, string Revision)> Removes { get; } = [];

        public int InstallCalls => Installs.Count;

        public int RemoveCalls => Removes.Count;

        public Task<ModuleSurface> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalled = true;
            if (ReadFailure is not null)
                throw ReadFailure;
            return Task.FromResult(Surface);
        }

        public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct) =>
            throw new NotSupportedException();

        public async Task InstallAsync(
            string itemId,
            string revision,
            Action<string> report,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Installs.Add((itemId, revision));
            foreach (var stage in Stages)
            {
                ct.ThrowIfCancellationRequested();
                report(stage);
                await Task.Yield();
            }
            if (OnInstall is not null)
                await OnInstall(ct).ConfigureAwait(false);
            if (InstallFailure is not null)
                throw InstallFailure;
            Surface = SetInstalled(Surface, itemId, installed: true);
        }

        public async Task RemoveAsync(
            string itemId,
            string revision,
            Action<string> report,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Removes.Add((itemId, revision));
            foreach (var stage in RemoveStages)
            {
                ct.ThrowIfCancellationRequested();
                report(stage);
                await Task.Yield();
            }
            if (OnRemove is not null)
                await OnRemove(ct).ConfigureAwait(false);
            if (RemoveFailure is not null)
                throw RemoveFailure;
            Surface = SetInstalled(Surface, itemId, installed: false);
        }

        private static ModuleSurface SetInstalled(
            ModuleSurface surface, string itemId, bool installed) =>
            surface with
            {
                Sections = surface.Sections
                    .Select(section => section with
                    {
                        Items = section.Items
                            .Select(item => string.Equals(
                                    item.Id, itemId, StringComparison.Ordinal)
                                && item.Package is { } package
                                ? item with { Package = package with { Installed = installed } }
                                : item)
                            .ToArray(),
                    })
                    .ToArray(),
            };
    }

    private sealed class FakeInstallOnlyInstaller(ModuleSurface surface) : ISurfacePackageInstaller
    {
        public int InstallCalls { get; private set; }

        public Task<ModuleSurface> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(surface);
        }

        public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task InstallAsync(
            string itemId, string revision, Action<string> report, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            InstallCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakePlainProvider(ModuleSurface surface) : IModuleSurfaceProvider
    {
        public int EditCalls { get; private set; }

        public Task<ModuleSurface> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(surface);
        }

        public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct)
        {
            EditCalls++;
            throw new NotSupportedException();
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
