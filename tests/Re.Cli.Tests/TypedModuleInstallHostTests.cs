using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Abi;
using Re.Application;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.Cli.Tests;

/// <summary>Host-level coverage for the typed module install seam: signed-registry resolution,
/// official-addon inventory refresh and content-addressed store promotion, consent/idempotency,
/// generation reload and truthful reload-failure outcomes. All profiles and keys are throwaway.</summary>
public sealed class TypedModuleInstallHostTests
{
    private static readonly string[] EnvironmentVariables =
    [
        "RL_MODULES",
        "RL_RELEASE_INVENTORY",
        "RL_RELEASE_ROOT",
        "RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY",
        "RL_MODULE_TRUST_MODE",
        "RL_MODULE_PLACEMENT",
        "RL_MODULE_TRUST_KEY",
        "RL_MODULE_TRUST_KEYS",
        "RL_MODULE_REVOCATIONS",
        "RL_MODULE_REVOCATIONS_URL",
        "RL_MODULE_ENROLLMENT",
        "RL_REVOCATION_TRUST_KEY",
        "RL_ENROLLMENT_TRUST_KEY",
        "RL_UPDATE_TRUST_KEY",
        "RL_UPDATE_PREVIOUS_TRUST_KEY",
        "RL_OFFICIAL_ADDONS_CHANNEL",
        "RL_OFFICIAL_ADDONS_INVENTORY",
        "RL_OFFICIAL_ADDONS_URL",
        "RL_REGISTRY_TRUST_KEY",
        "RL_REGISTRY",
    ];

    [Fact]
    public async Task Official_addon_install_refreshes_inventory_reloads_generation_and_publishes_catalog_event()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false, writeCache: false);
            var registryPath = fixture.WriteRegistry("official-addons", fixture.PackageDirectory);
            ApplyEnvironment(fixture, registryPath);

            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            var oldGeneration = host.Current;
            var oldState = host.Launcher.Core.State.Snapshot();
            var revisionBefore = ProductCatalogRevision.Read(host.Runtime.Paths);
            using var watchCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var watcher = host.Current.Api.WatchStateAsync(
                    new StateCursor(
                        oldState.Revision,
                        oldState.CatalogGeneration,
                        oldState.DaemonEpoch),
                    filter: null,
                    watchCts.Token)
                .GetAsyncEnumerator(watchCts.Token);
            var nextEvent = watcher.MoveNextAsync().AsTask();
            var oldServedDuringReload = false;
            host.Launcher.Generations.AfterSwapHook = next =>
            {
                try
                {
                    var page = oldGeneration.Api.QueryModulesAsync(
                            new ModulesQuery(IncludeHealth: false))
                        .GetAwaiter()
                        .GetResult();
                    oldServedDuringReload = !oldGeneration.IsRetired
                        && !oldGeneration.IsDisposed
                        && page.Items.All(item =>
                            !string.Equals(
                                item.Id,
                                OfficialAddonHostFixture.AddonId,
                                StringComparison.Ordinal));
                }
                catch (Exception)
                {
                    oldServedDuringReload = false;
                }
            };
            try
            {
                var request = new ModuleInstallRequest(
                    OfficialAddonHostFixture.AddonId,
                    Version: "1.0.0");
                var plan = await host.Current.Api.PlanModuleInstallAsync(request)
                    .WaitAsync(watchCts.Token);

                var cachePaths = OfficialAddonCachePaths.ForDataRoot(
                    host.Runtime.Paths.Data, "stable");
                File.Exists(cachePaths.SnapshotPath).Should().BeTrue(
                    "the plan preflight must refresh a missing official add-on inventory");
                File.Exists(cachePaths.WatermarkPath).Should().BeTrue();
                plan.ModuleId.Should().Be(OfficialAddonHostFixture.AddonId);
                plan.ResolvedVersion.Should().Be("1.0.0");
                plan.OfficialAddon.Should().BeTrue();
                plan.AlreadyInstalled.Should().BeFalse();
                plan.CanApply.Should().BeTrue();
                plan.Effects.Select(effect => effect.Kind).Should().Contain(
                    [EffectKind.Network, EffectKind.Write, EffectKind.Execute]);
                plan.RequiredGrants.Should().Equal(
                    EffectKind.Write, EffectKind.Network, EffectKind.Execute);

                var consent = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
                var handle = await host.Current.Api.InstallModuleAsync(
                        request, consent, idempotencyKey: "typed-install-success")
                    .WaitAsync(watchCts.Token);
                var outcome = await handle.WaitAsync(watchCts.Token);
                outcome.Status.Should().Be(OperationStatus.Succeeded, outcome.Error?.Message);
                outcome.IsSuccess.Should().BeTrue();
                outcome.Error.Should().BeNull();
                outcome.Value.Should().NotBeNull();
                var value = outcome.Value!;
                value.ModuleId.Should().Be(OfficialAddonHostFixture.AddonId);
                value.Version.Should().Be("1.0.0");
                value.Installed.Should().BeTrue();
                value.Changed.Should().BeTrue();
                value.Activated.Should().BeTrue();
                value.RestartRequired.Should().BeFalse();
                value.OfficialAddon.Should().BeTrue();
                value.CatalogGeneration.Should().NotBe(oldState.CatalogGeneration);
                value.ReloadDiagnostics.Should().NotBeEmpty();

                var reloaded = host.Current;
                reloaded.Should().NotBeSameAs(oldGeneration);
                reloaded.CatalogGeneration.Should().Be(value.CatalogGeneration);
                reloaded.Modules.Modules.Should().ContainSingle()
                    .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);
                reloaded.Modules.Plugins.Should()
                    .Contain(plugin => plugin.Id == new PluginId("re.sample.external"));
                var reloadedModules = await reloaded.Api.QueryModulesAsync(
                    new ModulesQuery(IncludeHealth: false));
                reloadedModules.Items.Should().ContainSingle()
                    .Which.Id.Should().Be(OfficialAddonHostFixture.AddonId);
                var revisionAfter = ProductCatalogRevision.Read(host.Runtime.Paths);
                revisionAfter.Should().NotBeNull().And.NotBe(revisionBefore);
                ModuleInventoryReadModelStore.ForPaths(host.Runtime.Paths)
                    .TryRead(
                        ReadModelCompatibilityContext.ForModuleInventory(host.Runtime.Paths),
                        out var passiveInventory,
                        out var passiveInventoryError)
                    .Should().BeTrue(passiveInventoryError);
                passiveInventory!.Modules.Should().ContainSingle()
                    .Which.Id.Should().Be(OfficialAddonHostFixture.AddonId);
                oldGeneration.IsRetired.Should().BeTrue();
                oldServedDuringReload.Should().BeTrue(
                    "the previous generation must keep serving while the install reload runs");
                await oldGeneration.Disposed.WaitAsync(TimeSpan.FromSeconds(5));

                OfficialAddonStore.TryReadActive(
                        host.Runtime.Paths.UserModules,
                        OfficialAddonHostFixture.AddonId,
                        out var active,
                        out var activeError)
                    .Should().BeTrue(activeError);
                active!.Version.Should().Be("1.0.0");
                Directory.Exists(Path.Combine(
                        host.Runtime.Paths.UserModules,
                        OfficialAddonHostFixture.AddonId))
                    .Should().BeFalse("official add-ons live only in the content-addressed store");

                (await nextEvent.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
                var catalogEvent = watcher.Current.Should().BeOfType<CatalogChangedEvent>().Subject;
                catalogEvent.CatalogGeneration.Should().Be(value.CatalogGeneration);
                catalogEvent.ChangedModules.Should().Contain(OfficialAddonHostFixture.AddonId);
                var state = host.Launcher.Core.State.Snapshot();
                state.CatalogGeneration.Should().Be(value.CatalogGeneration);
                ModuleCatalogStore.ForPaths(host.Runtime.Paths)
                    .TryReadCurrentGeneration(out var diskGeneration)
                    .Should().BeTrue();
                diskGeneration.Should().Be(value.CatalogGeneration);
            }
            finally
            {
                host.Launcher.Generations.AfterSwapHook = null;
                await watcher.DisposeAsync();
            }
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Module_install_reload_failure_keeps_previous_generation_and_reports_installed_not_activated()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false);
            var registryPath = fixture.WriteRegistry("official-addons", fixture.PackageDirectory);
            ApplyEnvironment(fixture, registryPath);
            var failReload = true;
            var loads = 0;
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                {
                    var load = Interlocked.Increment(ref loads);
                    if (load == 2 && Volatile.Read(ref failReload))
                        throw new InvalidOperationException("injected install reload failure");
                    return await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct);
                },
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            var oldGeneration = host.Current;
            var oldState = host.Launcher.Core.State.Snapshot();
            ModuleCatalogStore.ForPaths(host.Runtime.Paths)
                .TryReadCurrentGeneration(out var catalogBefore)
                .Should().BeTrue();
            var inventoryPath = Path.Combine(
                host.Runtime.Paths.Data,
                "catalog",
                "v1",
                "read-models",
                "module-inventory.json");
            var inventoryBefore = File.Exists(inventoryPath)
                ? File.ReadAllBytes(inventoryPath)
                : null;

            var request = new ModuleInstallRequest(
                OfficialAddonHostFixture.AddonId,
                Version: "1.0.0");
            var plan = await host.Current.Api.PlanModuleInstallAsync(request);
            var consent = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
            var handle = await host.Current.Api.InstallModuleAsync(
                request, consent, idempotencyKey: "typed-install-reload-failure");
            var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));

            outcome.Status.Should().Be(OperationStatus.Failed);
            outcome.IsSuccess.Should().BeFalse();
            outcome.Error.Should().NotBeNull();
            outcome.Error!.Code.Should().Be(ModuleErrorCodes.ReloadFailed);
            outcome.Error.Details!["installed"].Should().Be("true");
            outcome.Error.Details["activated"].Should().Be("false");
            outcome.Value.Should().NotBeNull();
            var value = outcome.Value!;
            value.Installed.Should().BeTrue();
            value.Changed.Should().BeTrue();
            value.Activated.Should().BeFalse();
            value.RestartRequired.Should().BeTrue();
            value.OfficialAddon.Should().BeTrue();
            value.CatalogGeneration.Should().Be(oldState.CatalogGeneration);
            value.ReloadDiagnostics.Should().ContainSingle()
                .Which.Code.Should().Be(ModuleErrorCodes.ReloadFailed);
            outcome.Diagnostics.Should().Contain(item =>
                item.Code == ModuleErrorCodes.ReloadFailed);

            host.Current.Should().BeSameAs(oldGeneration);
            host.Current.CatalogGeneration.Should().Be(oldState.CatalogGeneration);
            var stateAfter = host.Launcher.Core.State.Snapshot();
            stateAfter.CatalogGeneration.Should().Be(oldState.CatalogGeneration);
            stateAfter.CatalogDigest.Should().Be(oldState.CatalogDigest);
            ModuleCatalogStore.ForPaths(host.Runtime.Paths)
                .TryReadCurrentGeneration(out var catalogAfter)
                .Should().BeTrue();
            catalogAfter.Should().Be(catalogBefore);
            if (inventoryBefore is not null)
                File.ReadAllBytes(inventoryPath).Should().Equal(inventoryBefore);
            oldGeneration.Modules.Modules.Should().BeEmpty();

            OfficialAddonStore.TryReadActive(
                    host.Runtime.Paths.UserModules,
                    OfficialAddonHostFixture.AddonId,
                    out var active,
                    out var activeError)
                .Should().BeTrue(activeError);
            active!.Version.Should().Be("1.0.0");

            Volatile.Write(ref failReload, false);
            var recovered = await host.Launcher.Generations.ReloadAsync();
            recovered.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);
            host.Current.Should().BeSameAs(recovered);
            host.Launcher.Core.State.Snapshot().CatalogGeneration
                .Should().Be(recovered.CatalogGeneration);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Concurrent_module_install_stale_request_replans_and_refuses_without_second_mutation()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false);
            var registryPath = fixture.WriteRegistry("official-addons", fixture.PackageDirectory);
            ApplyEnvironment(fixture, registryPath);
            var loads = 0;
            var reloadEntered = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var reloadRelease = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                {
                    var load = Interlocked.Increment(ref loads);
                    if (load == 2)
                    {
                        reloadEntered.TrySetResult();
                        await reloadRelease.Task.WaitAsync(ct);
                    }
                    return await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct);
                },
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            try
            {
                var request = new ModuleInstallRequest(
                    OfficialAddonHostFixture.AddonId,
                    Version: "1.0.0");
                var firstPlan = await host.Current.Api.PlanModuleInstallAsync(request);
                var secondPlan = await host.Current.Api.PlanModuleInstallAsync(request);
                var firstConsent = new ConsentGrant(
                    firstPlan.PlanId, firstPlan.PlanHash, firstPlan.RequiredGrants);
                var secondConsent = new ConsentGrant(
                    secondPlan.PlanId, secondPlan.PlanHash, secondPlan.RequiredGrants);

                var firstHandle = await host.Current.Api.InstallModuleAsync(
                    request, firstConsent, idempotencyKey: "typed-install-concurrent-1");
                await reloadEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

                ApiException? secondRefusal = null;
                OperationHandle<ModuleInstallOutcome>? secondHandle = null;
                try
                {
                    secondHandle = await host.Current.Api.InstallModuleAsync(
                            request, secondConsent, idempotencyKey: "typed-install-concurrent-2")
                        .WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (ApiException exception)
                {
                    secondRefusal = exception;
                }
                reloadRelease.TrySetResult();

                var firstOutcome = await firstHandle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                firstOutcome.Status.Should().Be(OperationStatus.Succeeded, firstOutcome.Error?.Message);
                firstOutcome.Value!.Activated.Should().BeTrue();
                if (secondRefusal is not null)
                {
                    secondRefusal.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
                }
                else
                {
                    secondHandle.Should().NotBeNull();
                    var secondOutcome = await secondHandle!.WaitAsync()
                        .WaitAsync(TimeSpan.FromSeconds(15));
                    secondOutcome.Status.Should().Be(OperationStatus.Failed);
                    secondOutcome.Error!.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
                    secondOutcome.Value.Should().BeNull();
                }
                host.Current.Modules.Modules.Should().ContainSingle()
                    .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);
            }
            finally
            {
                reloadRelease.TrySetResult();
            }
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Module_install_refuses_a_reserved_release_id_before_registry_or_authority()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false, writeCache: false);
            var registry = fixture.WriteRegistry("reserved", fixture.PackageDirectory);
            ApplyEnvironment(fixture, registry);
            var releaseRoot = Path.Combine(fixture.Work, "release-root");
            Directory.CreateDirectory(releaseRoot);
            CopyDirectory(
                fixture.PackageDirectory,
                Path.Combine(releaseRoot, OfficialAddonHostFixture.AddonId));
            var inventory = ModuleReleaseInventory.Generate(
                releaseRoot,
                "typed-install-reserved-test",
                "linux-x64");
            var inventoryPath = Path.Combine(fixture.Work, "release-inventory.json");
            inventory.Write(inventoryPath);
            Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", inventoryPath);
            Environment.SetEnvironmentVariable("RL_RELEASE_ROOT", releaseRoot);

            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);
            host.Runtime.ReleaseAuthority.Should().NotBeNull();
            var error = await CaptureApiExceptionAsync(
                () => host.Current.Api.PlanModuleInstallAsync(
                    new ModuleInstallRequest(OfficialAddonHostFixture.AddonId)));
            error.Error.Code.Should().Be(ModuleErrorCodes.ReservedId);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Module_install_plan_accepts_signed_third_party_and_refuses_local_paths_unsigned_registry_unknown_and_platform()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false);
            var thirdParty = fixture.CreatePackage("third-party-module", "1.0.0");
            var signedRegistry = fixture.WriteRegistry(
                "with-third-party",
                [fixture.PackageDirectory, thirdParty]);
            ApplyEnvironment(fixture, signedRegistry);
            Environment.SetEnvironmentVariable("RL_MODULE_TRUST_MODE", "permissive");

            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);
            var api = host.Current.Api;

            foreach (var invalid in new[] { "../outside", "./module", "/tmp/module", "https://example.invalid/module" })
            {
                var error = await CaptureApiExceptionAsync(
                    () => api.PlanModuleInstallAsync(new ModuleInstallRequest(invalid)));
                error.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid, invalid);
            }

            var unknown = await CaptureApiExceptionAsync(
                () => api.PlanModuleInstallAsync(new ModuleInstallRequest("missing-module")));
            unknown.Error.Code.Should().Be(ModuleErrorCodes.OfferNotFound);

            var thirdPartyPlan = await api.PlanModuleInstallAsync(
                new ModuleInstallRequest("third-party-module", Version: "1.0.0"));
            thirdPartyPlan.ModuleId.Should().Be("third-party-module");
            thirdPartyPlan.OfficialAddon.Should().BeFalse();
            thirdPartyPlan.CanApply.Should().BeTrue();
            thirdPartyPlan.Effects.Should().Contain(effect =>
                effect.Kind == EffectKind.Execute
                && effect.Scope == "module:third-party-module/activation");

            var platformPackage = fixture.CreatePackage("platform-module", "1.0.0");
            var platformRegistry = fixture.WriteRegistry(
                "platform-only",
                [platformPackage],
                signed: true,
                platforms: ["windows"]);
            File.Copy(platformRegistry, signedRegistry, overwrite: true);
            var platform = await CaptureApiExceptionAsync(
                () => api.PlanModuleInstallAsync(
                    new ModuleInstallRequest("platform-module", Version: "1.0.0")));
            platform.Error.Code.Should().Be(ModuleErrorCodes.PlatformUnsupported);

            var unsignedRegistry = fixture.WriteRegistry(
                "unsigned",
                [fixture.PackageDirectory],
                signed: false);
            File.Copy(unsignedRegistry, signedRegistry, overwrite: true);
            var unsigned = await CaptureApiExceptionAsync(
                () => api.PlanModuleInstallAsync(
                    new ModuleInstallRequest(
                        OfficialAddonHostFixture.AddonId,
                        Version: "1.0.0")));
            unsigned.Error.Code.Should().Be(ModuleErrorCodes.RegistryUnsigned);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Module_install_refuses_revoked_offer_and_tampered_or_unsigned_package()
    {
        using (var revokedFixture = new OfficialAddonHostFixture())
        {
            var previous = SaveEnvironment();
            try
            {
                revokedFixture.Prepare([revokedFixture.PackageDirectory], installIntoStore: false);
                revokedFixture.WriteRevocation(
                    DateTimeOffset.UtcNow,
                    [new ModuleRevocationV2Entry(
                        OfficialAddonHostFixture.AddonId,
                        Version: "1.0.0",
                        Reason: "withdrawn")]);
                var registry = revokedFixture.WriteRegistry(
                    "revoked", revokedFixture.PackageDirectory);
                ApplyEnvironment(revokedFixture, registry);
                await using var host = await LauncherGenerationFixture.CreateAsync(
                    async (launcher, trust, ct) =>
                        await LauncherGenerationFactory.PrepareAsync(
                            launcher.Runtime, trust, launcher.Time, ct),
                    profileRoot: revokedFixture.Paths.ProfileRoot!,
                    keepProfileOnDispose: true);
                var revoked = await CaptureApiExceptionAsync(
                    () => host.Current.Api.PlanModuleInstallAsync(
                        new ModuleInstallRequest(
                            OfficialAddonHostFixture.AddonId,
                            Version: "1.0.0")));
                revoked.Error.Code.Should().Be(ModuleErrorCodes.Revoked);
            }
            finally
            {
                RestoreEnvironment(previous);
            }
        }

        using (var tamperedFixture = new OfficialAddonHostFixture())
        {
            var previous = SaveEnvironment();
            try
            {
                tamperedFixture.Prepare([tamperedFixture.PackageDirectory], installIntoStore: false);
                var registry = tamperedFixture.WriteRegistry(
                    "tampered", tamperedFixture.PackageDirectory);
                ApplyEnvironment(tamperedFixture, registry);
                await using var host = await LauncherGenerationFixture.CreateAsync(
                    async (launcher, trust, ct) =>
                        await LauncherGenerationFactory.PrepareAsync(
                            launcher.Runtime, trust, launcher.Time, ct),
                    profileRoot: tamperedFixture.Paths.ProfileRoot!,
                    keepProfileOnDispose: true);
                var request = new ModuleInstallRequest(
                    OfficialAddonHostFixture.AddonId,
                    Version: "1.0.0");
                var revisionBeforeTampered = ProductCatalogRevision.Read(host.Runtime.Paths);
                var plan = await host.Current.Api.PlanModuleInstallAsync(request);
                var archive = Path.Combine(
                    tamperedFixture.Work,
                    "registries",
                    "tampered",
                    "packages",
                    OfficialAddonHostFixture.AddonId + "-1.0.0.tar.gz");
                File.Exists(archive).Should().BeTrue();
                File.WriteAllBytes(archive, [1, 2, 3, 4]);
                var handle = await host.Current.Api.InstallModuleAsync(
                    request,
                    new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
                    idempotencyKey: "typed-install-tampered");
                var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                outcome.Status.Should().Be(OperationStatus.Failed);
                outcome.Error!.Code.Should().Be(ModuleErrorCodes.PackageTampered);
                outcome.Value.Should().BeNull();
                ProductCatalogRevision.Read(host.Runtime.Paths).Should().Be(revisionBeforeTampered);
                OfficialAddonStore.TryReadActive(
                        host.Runtime.Paths.UserModules,
                        OfficialAddonHostFixture.AddonId,
                        out var tamperedActive,
                        out var tamperedActiveError)
                    .Should().BeTrue(tamperedActiveError);
                tamperedActive.Should().BeNull();
            }
            finally
            {
                RestoreEnvironment(previous);
            }
        }

        using (var unsignedFixture = new OfficialAddonHostFixture())
        {
            var previous = SaveEnvironment();
            try
            {
                unsignedFixture.Prepare([unsignedFixture.PackageDirectory], installIntoStore: false);
                var unsignedPackage = CopyUnsignedPackage(unsignedFixture);
                var registry = unsignedFixture.WriteRegistry("unsigned-package", unsignedPackage);
                ApplyEnvironment(unsignedFixture, registry);
                await using var host = await LauncherGenerationFixture.CreateAsync(
                    async (launcher, trust, ct) =>
                        await LauncherGenerationFactory.PrepareAsync(
                            launcher.Runtime, trust, launcher.Time, ct),
                    profileRoot: unsignedFixture.Paths.ProfileRoot!,
                    keepProfileOnDispose: true);
                var request = new ModuleInstallRequest(
                    OfficialAddonHostFixture.AddonId,
                    Version: "1.0.0");
                var plan = await host.Current.Api.PlanModuleInstallAsync(request);
                var handle = await host.Current.Api.InstallModuleAsync(
                    request,
                    new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
                    idempotencyKey: "typed-install-unsigned-package");
                var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                outcome.Status.Should().Be(OperationStatus.Failed);
                outcome.Error!.Code.Should().Be(ModuleErrorCodes.PackageUnsigned);
                outcome.Value.Should().BeNull();
                OfficialAddonStore.TryReadActive(
                        host.Runtime.Paths.UserModules,
                        OfficialAddonHostFixture.AddonId,
                        out var tamperedActive,
                        out var tamperedActiveError)
                    .Should().BeTrue(tamperedActiveError);
                tamperedActive.Should().BeNull();
            }
            finally
            {
                RestoreEnvironment(previous);
            }
        }
    }

    [Fact]
    public async Task Third_party_root_depending_on_approved_official_addon_activates_through_placement()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false, writeCache: true);
            var rootPackage = fixture.CreatePackage(
                "fixture",
                "1.0.0",
                moduleType: typeof(Re.Sandbox.Guest.Fixture.InstallFixtureModule));
            var releasePackage = fixture.CreatePackage("release-only", "1.0.0");
            var registry = fixture.WriteRegistry(
                "mixed-official",
                [rootPackage, fixture.PackageDirectory],
                dependencies: new Dictionary<string, IReadOnlyList<ModuleRegistryDependency>>(
                    StringComparer.Ordinal)
                {
                    ["fixture"] =
                    [
                        new ModuleRegistryDependency(
                            OfficialAddonHostFixture.AddonId,
                            ">=1.0.0"),
                    ],
                });
            ApplyEnvironment(fixture, registry);
            ConfigureReleaseAuthority(fixture, "release-only", releasePackage);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            var request = new ModuleInstallRequest("fixture", Version: "1.0.0");
            var plan = await host.Current.Api.PlanModuleInstallAsync(request);
            plan.ModuleId.Should().Be("fixture");
            plan.OfficialAddon.Should().BeFalse();
            plan.Effects.Should().Contain(effect =>
                effect.Kind == EffectKind.Execute
                && effect.Scope == $"module:{OfficialAddonHostFixture.AddonId}/activation");
            plan.Effects.Should().Contain(effect =>
                effect.Kind == EffectKind.Execute
                && effect.Scope == "module:fixture/activation");
            plan.RequiredGrants.Should().Contain(EffectKind.Execute);

            var handle = await host.Current.Api.InstallModuleAsync(
                request,
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
                idempotencyKey: "typed-install-mixed-official-dependency");
            var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            outcome.Status.Should().Be(OperationStatus.Succeeded, outcome.Error?.Message);
            var value = outcome.Value!;
            value.ModuleId.Should().Be("fixture");
            value.Installed.Should().BeTrue();
            value.Changed.Should().BeTrue();
            value.Activated.Should().BeTrue();
            value.RestartRequired.Should().BeFalse();
            value.OfficialAddon.Should().BeFalse();
            value.Warnings.Should().NotContain(warning =>
                warning.Contains("guest-only", StringComparison.OrdinalIgnoreCase));
            Directory.Exists(Path.Combine(
                    host.Runtime.Paths.UserModules,
                    "fixture"))
                .Should().BeTrue("the third-party root stays in the user module root");
            OfficialAddonStore.TryReadActive(
                    host.Runtime.Paths.UserModules,
                    OfficialAddonHostFixture.AddonId,
                    out var active,
                    out var activeError)
                .Should().BeTrue(activeError);
            active!.Version.Should().Be("1.0.0");
            host.Current.Modules.Modules.Select(module => module.Module.Id)
                .Should().Contain(OfficialAddonHostFixture.AddonId)
                .And.Contain("fixture");

            var dependency = OfficialAddonHostFixture.AddonId;
            var items = (await host.Current.Api.QueryModulesAsync(new ModulesQuery())).Items;
            items.Single(m => m.Id == dependency).Maintenance!.ActiveDependents.Should().Equal("fixture");
            async Task Blocked(string id, ModulePackageAction action, string blocker)
            {
                var refusal = await CaptureApiExceptionAsync(() => host.Current.Api.PlanModuleInstallAsync(
                    new ModuleInstallRequest(id, "1.0.0") { Action = action }));
                refusal.Error.Message.Should().Contain(blocker);
            }
            await Blocked(dependency, ModulePackageAction.Disable, "fixture");
            await Blocked(dependency, ModulePackageAction.Remove, "fixture");
            await ChangeAsync(host, "fixture", "1.0.0", ModulePackageAction.Disable);
            await ChangeAsync(host, dependency, "1.0.0", ModulePackageAction.Disable);
            await Blocked(dependency, ModulePackageAction.Remove, "fixture");
            await Blocked("fixture", ModulePackageAction.Enable, dependency);
            await ChangeAsync(host, "fixture", "1.0.0", ModulePackageAction.Remove);
            await ChangeAsync(host, dependency, "1.0.0", ModulePackageAction.Enable);
            await ChangeAsync(host, dependency, "1.0.0", ModulePackageAction.Remove);
            (await host.Current.Api.QueryModulesAsync(new ModulesQuery())).Items.Should().BeEmpty();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Module_install_plan_refuses_unapproved_official_namespace_dependency()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false, writeCache: true);
            var rootPackage = fixture.CreatePackage("third-party-root", "1.0.0");
            var unapprovedId = OfficialAddonHostFixture.AddonId + ".unapproved";
            var unapprovedPackage = fixture.CreatePackage(unapprovedId, "1.0.0");
            var releasePackage = fixture.CreatePackage("release-only", "1.0.0");
            var registry = fixture.WriteRegistry(
                "unapproved-official-dependency",
                [rootPackage, unapprovedPackage],
                dependencies: new Dictionary<string, IReadOnlyList<ModuleRegistryDependency>>(
                    StringComparer.Ordinal)
                {
                    ["third-party-root"] =
                    [
                        new ModuleRegistryDependency(unapprovedId, ">=1.0.0"),
                    ],
                });
            ApplyEnvironment(fixture, registry);
            ConfigureReleaseAuthority(fixture, "release-only", releasePackage);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            var error = await CaptureApiExceptionAsync(
                () => host.Current.Api.PlanModuleInstallAsync(
                    new ModuleInstallRequest("third-party-root", Version: "1.0.0")));
            error.Error.Code.Should().Be(ModuleErrorCodes.OfficialNotApproved);
            Directory.EnumerateFileSystemEntries(host.Runtime.Paths.UserModules).Should().BeEmpty();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Third_party_unsigned_package_with_approved_official_dependency_refuses_package_unsigned()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false, writeCache: true);
            var rootPackage = fixture.CreatePackage("unsigned-third-party", "1.0.0");
            var unsignedPackage = CopyUnsignedPackage(
                fixture,
                rootPackage,
                "unsigned-third-party-package");
            var releasePackage = fixture.CreatePackage("release-only", "1.0.0");
            var registry = fixture.WriteRegistry(
                "unsigned-mixed",
                [unsignedPackage, fixture.PackageDirectory],
                dependencies: new Dictionary<string, IReadOnlyList<ModuleRegistryDependency>>(
                    StringComparer.Ordinal)
                {
                    ["unsigned-third-party"] =
                    [
                        new ModuleRegistryDependency(
                            OfficialAddonHostFixture.AddonId,
                            ">=1.0.0"),
                    ],
                });
            ApplyEnvironment(fixture, registry);
            Environment.SetEnvironmentVariable("RL_MODULE_TRUST_MODE", "permissive");
            ConfigureReleaseAuthority(fixture, "release-only", releasePackage);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            var request = new ModuleInstallRequest("unsigned-third-party", Version: "1.0.0");
            var plan = await host.Current.Api.PlanModuleInstallAsync(request);
            var handle = await host.Current.Api.InstallModuleAsync(
                request,
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
                idempotencyKey: "typed-install-unsigned-mixed");
            var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            outcome.Status.Should().Be(OperationStatus.Failed);
            outcome.Error!.Code.Should().Be(ModuleErrorCodes.PackageUnsigned);
            outcome.Value.Should().BeNull();
            Directory.EnumerateFileSystemEntries(host.Runtime.Paths.UserModules).Should().BeEmpty();
            OfficialAddonStore.TryReadActive(
                    host.Runtime.Paths.UserModules,
                    OfficialAddonHostFixture.AddonId,
                    out var active,
                    out var activeError)
                .Should().BeTrue(activeError);
            active.Should().BeNull();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Signed_registry_dependency_change_after_plan_refuses_consent_mismatch_before_mutation()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false, writeCache: true);
            var rootPackage = fixture.CreatePackage("dependency-root", "1.0.0");
            var dependencyPackage = fixture.CreatePackage("dependency-child", "1.0.0");
            var releasePackage = fixture.CreatePackage("release-only", "1.0.0");
            var dependencies = new Dictionary<string, IReadOnlyList<ModuleRegistryDependency>>(
                StringComparer.Ordinal)
            {
                ["dependency-root"] =
                [
                    new ModuleRegistryDependency("dependency-child", ">=1.0.0 <3.0.0"),
                ],
            };
            var registry = fixture.WriteRegistry(
                "dependency-change",
                [rootPackage, dependencyPackage],
                dependencies: dependencies);
            ApplyEnvironment(fixture, registry);
            ConfigureReleaseAuthority(fixture, "release-only", releasePackage);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            var request = new ModuleInstallRequest("dependency-root", Version: "1.0.0");
            var plan = await host.Current.Api.PlanModuleInstallAsync(request);
            var consent = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
            var dependencyUpdate = fixture.CreatePackage("dependency-child", "1.1.0");
            fixture.WriteRegistry(
                "dependency-change",
                [rootPackage, dependencyPackage, dependencyUpdate],
                dependencies: dependencies);

            ApiException? refusal = null;
            OperationHandle<ModuleInstallOutcome>? handle = null;
            try
            {
                handle = await host.Current.Api.InstallModuleAsync(
                    request,
                    consent,
                    idempotencyKey: "typed-install-dependency-change");
            }
            catch (ApiException exception)
            {
                refusal = exception;
            }
            if (refusal is not null)
            {
                refusal.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
            }
            else
            {
                var outcome = await handle!.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                outcome.Status.Should().Be(OperationStatus.Failed);
                outcome.Error!.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
                outcome.Value.Should().BeNull();
            }
            Directory.Exists(Path.Combine(host.Runtime.Paths.UserModules, "dependency-root"))
                .Should().BeFalse();
            Directory.Exists(Path.Combine(host.Runtime.Paths.UserModules, "dependency-child"))
                .Should().BeFalse();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Already_installed_official_plan_requires_network_and_write_grants_when_cache_is_missing()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            var registry = fixture.WriteRegistry("official-addons", fixture.PackageDirectory);
            ApplyEnvironment(fixture, registry);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);
            host.Current.Modules.Modules.Select(module => module.Module.Id)
                .Should().Contain(OfficialAddonHostFixture.AddonId);

            var cachePaths = OfficialAddonCachePaths.ForDataRoot(
                host.Runtime.Paths.Data, "stable");
            foreach (var path in new[]
                     {
                         cachePaths.SnapshotPath,
                         cachePaths.PrimarySignaturePath,
                         cachePaths.NextSignaturePath,
                         cachePaths.WatermarkPath,
                     })
            {
                if (File.Exists(path))
                    File.Delete(path);
            }

            var request = new ModuleInstallRequest(
                OfficialAddonHostFixture.AddonId,
                Version: "1.0.0");
            var plan = await host.Current.Api.PlanModuleInstallAsync(request);
            plan.AlreadyInstalled.Should().BeTrue();
            plan.Effects.Select(effect => effect.Kind).Should().Contain(
                [EffectKind.Network, EffectKind.Write]);
            plan.Effects.Should().NotContain(effect => effect.Kind == EffectKind.Execute);
            plan.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Network);
            File.Exists(cachePaths.SnapshotPath).Should().BeTrue(
                "the official inventory refresh is the declared network preflight");

            var emptyGrant = await CaptureApiExceptionAsync(
                () => host.Current.Api.InstallModuleAsync(
                    request,
                    new ConsentGrant(plan.PlanId, plan.PlanHash, [])));
            emptyGrant.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
            emptyGrant.Error.Details!["missing"].Should().Contain("network");
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Already_installed_degraded_official_module_no_op_reports_not_activated_and_restart_required()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            var registry = fixture.WriteRegistry("official-addons", fixture.PackageDirectory);
            ApplyEnvironment(fixture, registry);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);
            var health = host.Current.Services.Require<ModuleHealthRegistry>();
            using (var broken = new LauncherModuleSet())
            {
                broken.Errors.Add($"Module '{OfficialAddonHostFixture.AddonId}' failed after load");
                health.Observe(broken);
            }

            var request = new ModuleInstallRequest(
                OfficialAddonHostFixture.AddonId,
                Version: "1.0.0");
            var plan = await host.Current.Api.PlanModuleInstallAsync(request);
            plan.AlreadyInstalled.Should().BeTrue();
            plan.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Network);
            var handle = await host.Current.Api.InstallModuleAsync(
                request,
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
                idempotencyKey: "typed-install-degraded-noop");
            var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            outcome.Status.Should().Be(OperationStatus.Succeeded, outcome.Error?.Message);
            var value = outcome.Value!;
            value.Installed.Should().BeFalse();
            value.Changed.Should().BeFalse();
            value.Activated.Should().BeFalse();
            value.RestartRequired.Should().BeTrue();
            value.OfficialAddon.Should().BeTrue();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    private static async Task<ModuleInstallOutcome> ChangeAsync(LauncherGenerationFixture host, string id,
        string version, ModulePackageAction action)
    {
        var api = host.Current.Api;
        var request = new ModuleInstallRequest(id, version) { Action = action };
        var plan = await api.PlanModuleInstallAsync(request);
        plan.Action.Should().Be(action);
        var result = await (await api.InstallModuleAsync(request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants), Guid.NewGuid().ToString("N")))
            .WaitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        result.Status.Should().Be(OperationStatus.Succeeded, result.Error?.Message);
        result.Value!.Action.Should().Be(action);
        return result.Value;
    }

    [Fact]
    public async Task Signed_versions_switch_restore_and_remain_manageable_while_disabled()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false, writeCache: true);
            var type = typeof(Re.Sandbox.Guest.Fixture.InstallFixtureModule);
            var first = fixture.CreatePackage("fixture", "1.0.0", moduleType: type);
            var next = fixture.CreatePackage("fixture", "1.1.0", moduleType: type);
            var release = fixture.CreatePackage("release-only", "1.0.0");
            ApplyEnvironment(fixture, fixture.WriteRegistry("versions", [first, next]));
            ConfigureReleaseAuthority(fixture, "release-only", release);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) => await LauncherGenerationFactory.PrepareAsync(
                    launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!, keepProfileOnDispose: true);
            async Task<ModuleInfo> Installed() =>
                (await host.Current.Api.QueryModulesAsync(new ModulesQuery())).Items.Single();
            var catalog = await host.Current.Api.QueryModuleRegistryAsync(new ModuleRegistryQuery());
            catalog.Items.Single().Versions.Should().Equal("1.1.0", "1.0.0");
            await ChangeAsync(host, "fixture", "1.0.0", ModulePackageAction.Install);
            await ChangeAsync(host, "fixture", "1.1.0", ModulePackageAction.Install);
            (await Installed()).Maintenance!.RollbackVersion.Should().Be("1.0.0");
            await ChangeAsync(host, "fixture", "1.0.0", ModulePackageAction.Rollback);
            (await Installed()).Version.Should().Be("1.0.0");
            await ChangeAsync(host, "fixture", "1.1.0", ModulePackageAction.Install);
            await ChangeAsync(host, "fixture", "1.0.0", ModulePackageAction.SwitchVersion);
            (await Installed()).Version.Should().Be("1.0.0");
            var disable = new ModuleInstallRequest("fixture", "1.0.0") { Action = ModulePackageAction.Disable };
            var plan = await host.Current.Api.PlanModuleInstallAsync(disable);
            var wrongAction = await CaptureApiExceptionAsync(() => host.Current.Api.InstallModuleAsync(
                disable with { Action = ModulePackageAction.Remove },
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)));
            wrongAction.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
            await ChangeAsync(host, "fixture", "1.0.0", ModulePackageAction.Disable);
            (await Installed()).Maintenance.Should().Match<ModuleMaintenance>(state => state.Disabled && !state.Active);
            host.Current.Modules.Modules.Should().BeEmpty();
            await ChangeAsync(host, "fixture", "1.0.0", ModulePackageAction.Enable);
            (await Installed()).Maintenance!.Active.Should().BeTrue();
            await ChangeAsync(host, "fixture", "1.0.0", ModulePackageAction.Remove);
            (await host.Current.Api.QueryModulesAsync(new ModulesQuery())).Items.Should().BeEmpty();
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Already_installed_third_party_module_no_op_reports_activation_and_no_restart()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false, writeCache: true);
            var rootPackage = fixture.CreatePackage(
                "fixture",
                "1.0.0",
                moduleType: typeof(Re.Sandbox.Guest.Fixture.InstallFixtureModule));
            var releasePackage = fixture.CreatePackage("release-only", "1.0.0");
            var registry = fixture.WriteRegistry("third-party", [rootPackage]);
            ApplyEnvironment(fixture, registry);
            ConfigureReleaseAuthority(fixture, "release-only", releasePackage);
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime, trust, launcher.Time, ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            var request = new ModuleInstallRequest("fixture", Version: "1.0.0");
            var initialPlan = await host.Current.Api.PlanModuleInstallAsync(request);
            var initial = await (await host.Current.Api.InstallModuleAsync(
                    request,
                    new ConsentGrant(
                        initialPlan.PlanId,
                        initialPlan.PlanHash,
                        initialPlan.RequiredGrants),
                    idempotencyKey: "typed-install-guest-initial"))
                .WaitAsync()
                .WaitAsync(TimeSpan.FromSeconds(15));
            initial.Status.Should().Be(OperationStatus.Succeeded, initial.Error?.Message);
            initial.Value!.Installed.Should().BeTrue();
            initial.Value.Changed.Should().BeTrue();
            initial.Value.Activated.Should().BeTrue();
            initial.Value.RestartRequired.Should().BeFalse();
            initial.Value.OfficialAddon.Should().BeFalse();
            var revisionAfterInitial = ProductCatalogRevision.Read(host.Runtime.Paths);
            revisionAfterInitial.Should().NotBeNull();

            var noOpPlan = await host.Current.Api.PlanModuleInstallAsync(request);
            noOpPlan.AlreadyInstalled.Should().BeTrue();
            noOpPlan.Effects.Should().NotContain(effect => effect.Kind == EffectKind.Execute);
            noOpPlan.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Network);
            var noOp = await (await host.Current.Api.InstallModuleAsync(
                    request,
                    new ConsentGrant(noOpPlan.PlanId, noOpPlan.PlanHash, noOpPlan.RequiredGrants),
                    idempotencyKey: "typed-install-guest-noop"))
                .WaitAsync()
                .WaitAsync(TimeSpan.FromSeconds(15));
            noOp.Status.Should().Be(OperationStatus.Succeeded, noOp.Error?.Message);
            noOp.Value!.Installed.Should().BeFalse();
            noOp.Value.Changed.Should().BeFalse();
            noOp.Value!.Activated.Should().BeTrue();
            noOp.Value.RestartRequired.Should().BeFalse();
            noOp.Value.OfficialAddon.Should().BeFalse();
            ProductCatalogRevision.Read(host.Runtime.Paths).Should().Be(revisionAfterInitial);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
                CopyDirectory(entry, target);
            else
                File.Copy(entry, target, overwrite: true);
        }
    }

    private static void ConfigureReleaseAuthority(
        OfficialAddonHostFixture fixture,
        string reservedId,
        string packageDirectory)
    {
        var releaseRoot = Path.Combine(fixture.Work, "release-root");
        if (Directory.Exists(releaseRoot))
            Directory.Delete(releaseRoot, recursive: true);
        Directory.CreateDirectory(releaseRoot);
        CopyDirectory(packageDirectory, Path.Combine(releaseRoot, reservedId));
        var inventory = ModuleReleaseInventory.Generate(
            releaseRoot,
            "typed-install-release-test",
            "linux-x64");
        var inventoryPath = Path.Combine(fixture.Work, "release-inventory.json");
        inventory.Write(inventoryPath);
        Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", inventoryPath);
        Environment.SetEnvironmentVariable("RL_RELEASE_ROOT", releaseRoot);
    }

    private static string CopyUnsignedPackage(OfficialAddonHostFixture fixture) =>
        CopyUnsignedPackage(fixture, fixture.PackageDirectory, "unsigned-package");

    private static string CopyUnsignedPackage(
        OfficialAddonHostFixture fixture,
        string sourceDirectory,
        string name)
    {
        var target = Path.Combine(fixture.Work, name);
        if (Directory.Exists(target))
            Directory.Delete(target, recursive: true);
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(sourceDirectory))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }
        var manifestPath = Path.Combine(target, ModuleManifest.FileName);
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        foreach (var field in new[]
                 {
                     "sha256", "signature", "signatureAlgorithm", "signatureVersion", "files",
                 })
        {
            manifest.Remove(field);
        }
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        return target;
    }

    private static async Task<ApiException> CaptureApiExceptionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (ApiException exception)
        {
            return exception;
        }
        throw new Xunit.Sdk.XunitException("Expected an ApiException.");
    }

    private static Dictionary<string, string?> SaveEnvironment()
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in EnvironmentVariables)
            values[key] = Environment.GetEnvironmentVariable(key);
        return values;
    }

    private static void RestoreEnvironment(Dictionary<string, string?> previous)
    {
        foreach (var (key, value) in previous)
            Environment.SetEnvironmentVariable(key, value);
    }

    private static void ApplyEnvironment(
        OfficialAddonHostFixture fixture,
        string registryPath)
    {
        foreach (var key in EnvironmentVariables)
            Environment.SetEnvironmentVariable(key, null);
        fixture.SetEnvironment();
        Environment.SetEnvironmentVariable("RL_REGISTRY", registryPath);
    }
}
