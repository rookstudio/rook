using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application;
using Re.Application.ContentUpdates;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Host;
using Re.Kernel;
using Re.LauncherHost;
using Re.Modules;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class LauncherGenerationTests
{
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task DaemonRuntimeExposesInProcessApiQueriesPlanConsentAndLedger()
    {
        FixtureGame? game = null;
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-{loads}", game));
            });

        var hostPlugins = fixture.Runtime.Host.InstalledPlugins
            .Select(plugin => plugin.Id.Value)
            .ToArray();
        hostPlugins.Should().NotContain("re.cli");
        hostPlugins.Should().NotContain("re.daemon");
        fixture.Runtime.Host.IsComponentRegistered(StoreOperationStore.ComponentIds[0])
            .Should().BeTrue("the duplicate operation store aggregate is registered on the process host");
        fixture.Runtime.Host.IsComponentRegistered(StoreOperationStore.ComponentIds[1])
            .Should().BeTrue("the idempotency index is registered on the process host");
        fixture.Current.Host.InstalledPlugins.Should().NotContain(plugin =>
            plugin.Id.Value == "re.cli" || plugin.Id.Value == "re.daemon");

        var api = fixture.Current.Api;
        var targets = await api.QueryTargetsAsync(
            new TargetsQuery(GameId: FixtureGame.GameIdValue));
        targets.Items.Should().ContainSingle(target => target.Id == "alt");

        var plan = await api.PlanTargetSwitchAsync(FixtureGame.GameIdValue, "alt");
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().Contain(EffectKind.Write);

        var noConsent = () => api.SelectTargetAsync(
            new TargetSelectCommand(FixtureGame.GameIdValue, "alt", new ConsentGrant()));
        (await noConsent.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var grant = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        var handle = await api.SelectTargetAsync(
            new TargetSelectCommand(FixtureGame.GameIdValue, "alt", grant),
            idempotencyKey: "select-alt-1");
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value!.Id.Should().Be("alt");
        game!.SelectCalls.Should().Be(1);

        var summary = await api.GetOperationAsync(handle.OperationId);
        summary.Should().NotBeNull();
        summary!.Kind.Should().Be("target.select");
        summary.IdempotencyKey.Should().Be("select-alt-1");
        var recorded = await api.GetOperationOutcomeAsync<GameTarget>(handle.OperationId);
        recorded.Should().NotBeNull();
        recorded!.IsSuccess.Should().BeTrue();
        recorded.Value!.Id.Should().Be("alt");
        (await fixture.Launcher.OperationStore.LoadEventsAsync(handle.OperationId, 0))
            .Should().Contain(item => item is OperationFinishedEvent);
    }

    [Fact]
    public async Task HostedOperationReportsProgressLogsPromptsAndCancelsInProcess()
    {
        FixtureGame? game = null;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-hosted", game));
            });
        var generation = fixture.Current;
        var api = generation.Api;
        var handle = await generation.StartOperationAsync(
            "prompted-key",
            "prompted-fp",
            "Prompted fixture operation",
            "test.prompted",
            async (context, token) =>
            {
                context.ReportProgress(new OperationProgress(
                    context.OperationId,
                    OperationStatus.Running,
                    "stage-1",
                    "Stage one",
                    0.25,
                    1,
                    4,
                    0,
                    0));
                context.Log("info", "line one");
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Text,
                        "Enter a value",
                        RequiresAnswer: true),
                    token).ConfigureAwait(false);
                context.Log("info", $"answer={answer.Text}");
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                return HostedOperationOutcome<string>.Success("unreachable");
            });

        var collected = new List<OperationEvent>();
        var promptSeen = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var watch = Task.Run(async () =>
        {
            await foreach (var item in api.WatchOperationAsync(handle.OperationId, 0))
            {
                lock (collected)
                    collected.Add(item);
                if (item is OperationPromptEvent prompt)
                    promptSeen.TrySetResult(prompt.Prompt.PromptId);
                if (item is OperationFinishedEvent)
                    break;
            }
        });

        var promptId = await promptSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        (await api.AnswerPromptAsync(
                handle.OperationId,
                new PromptAnswer(promptId, Text: "ok")))
            .Accepted.Should().BeTrue();
        await WaitForAsync(
            () =>
            {
                lock (collected)
                {
                    return collected.OfType<OperationLogEvent>()
                        .Any(item => item.Message == "answer=ok");
                }
            },
            TimeSpan.FromSeconds(5));
        (await api.CancelOperationAsync(handle.OperationId)).Accepted.Should().BeTrue();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Canceled);
        await watch.WaitAsync(TimeSpan.FromSeconds(5));

        lock (collected)
        {
            collected.Should().Contain(item => item is OperationProgressEvent);
            collected.OfType<OperationLogEvent>().Should()
                .Contain(log => log.Message == "line one");
            collected.OfType<OperationPromptEvent>().Should()
                .Contain(prompt => prompt.Prompt.PromptId == promptId);
            collected.OfType<OperationLogEvent>().Should()
                .Contain(log => log.Message == "answer=ok");
            collected.OfType<OperationFinishedEvent>().Should().ContainSingle()
                .Which.Status.Should().Be(OperationStatus.Canceled);
        }
        var stored = await fixture.Launcher.OperationStore.LoadEventsAsync(handle.OperationId, 0);
        stored.OfType<OperationFinishedEvent>().Should().ContainSingle()
            .Which.Status.Should().Be(OperationStatus.Canceled);
        generation.ActiveLeases.Should().Be(0);
    }

    [Fact]
    public async Task ReloadRetainsOldGenerationUntilInFlightOperationLeaseReleases()
    {
        var games = new List<FixtureGame>();
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                var next = new FixtureGame();
                lock (games)
                    games.Add(next);
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-{games.Count}", next));
            });
        var oldGeneration = fixture.Current;
        var oldGame = games[0];
        oldGame.SelectEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        oldGame.SelectRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = await oldGeneration.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var handle = await oldGeneration.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            idempotencyKey: "lease-1");
        await oldGame.SelectEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        oldGeneration.ActiveLeases.Should().Be(1);
        oldGeneration.IsDisposed.Should().BeFalse();
        var stateBeforeReload = fixture.Launcher.Core.State.Snapshot();

        var newGeneration = await fixture.Launcher.Generations.ReloadAsync();
        newGeneration.Should().NotBeSameAs(oldGeneration);
        fixture.Current.Should().BeSameAs(newGeneration);
        oldGeneration.IsRetired.Should().BeTrue(
            "new requests bind the new generation immediately");
        oldGeneration.Disposed.IsCompleted.Should().BeFalse(
            "the in-flight operation still holds a lease on the old generation");
        newGeneration.CatalogGeneration.Should().NotBe(oldGeneration.CatalogGeneration);
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var currentCatalog).Should().BeTrue();
        currentCatalog.Should().Be(newGeneration.CatalogGeneration);
        var stateAfterReload = fixture.Launcher.Core.State.Snapshot();
        stateAfterReload.CatalogGeneration.Should().Be(newGeneration.CatalogGeneration);
        stateAfterReload.Revision.Should().BeGreaterThan(stateBeforeReload.Revision);
        var refused = () => oldGeneration.Api.GetOverviewAsync();
        await refused.Should().ThrowAsync<ObjectDisposedException>();

        oldGame.SelectRelease.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value!.Id.Should().Be("alt");
        await oldGeneration.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
        oldGeneration.IsDisposed.Should().BeTrue();
        oldGeneration.ActiveLeases.Should().Be(0);
        oldGame.SelectCalls.Should().Be(1);
    }

    [Fact]
    public async Task ReloadFailureKeepsOldGenerationAndCatalogPointer()
    {
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                if (loads > 1)
                    throw new InvalidOperationException("injected generation load failure");
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-initial", new FixtureGame()));
            });
        var oldGeneration = fixture.Current;
        var stateBefore = fixture.Launcher.Core.State.Snapshot();
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var catalogBefore).Should().BeTrue();

        var reload = () => fixture.Launcher.Generations.ReloadAsync();
        await reload.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*injected generation load failure*");

        fixture.Current.Should().BeSameAs(oldGeneration);
        oldGeneration.IsRetired.Should().BeFalse();
        oldGeneration.IsDisposed.Should().BeFalse();
        fixture.Launcher.Core.State.Snapshot().Should().Be(stateBefore);
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var catalogAfter).Should().BeTrue();
        catalogAfter.Should().Be(catalogBefore).And.Be(oldGeneration.CatalogGeneration);
        var overview = await fixture.Current.Api.GetOverviewAsync();
        overview.Should().NotBeNull();
    }

    [Fact]
    public async Task ScheduledUpdateCreatesOneLedgerOperationAndRetriesDoNotDuplicate()
    {
        FixtureGame? game = null;
        var clock = new GenerationTestClock(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-scheduled", game));
            },
            time: clock);
        var updates = fixture.Current.Services.Require<ContentUpdateWorkflow>();
        await updates.SetPolicyAsync(
            FixtureGame.GameIdValue,
            new ContentUpdatePolicy(ContentUpdateModes.Always));
        var scheduler = new DaemonOperationScheduler(
            fixture.Current, fixture.Launcher.Core, clock);

        (await scheduler.RunDueOnceAsync()).Should().Be(1);
        (await scheduler.RunDueOnceAsync()).Should().Be(0,
            "a live operation for the same game/policy window must not be duplicated");
        var operations = await fixture.Current.Api.QueryOperationsAsync(
            new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
        var summary = operations.Items.Should().ContainSingle().Subject;
        summary.Kind.Should().Be(DaemonOperationScheduler.OperationKind);
        summary.IdempotencyKey.Should().NotBeNullOrWhiteSpace();
        var outcome = await fixture.Current.Api
            .GetOperationOutcomeAsync<ContentUpdateResult>(summary.OperationId)
            .WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Should().NotBeNull();
        outcome!.IsSuccess.Should().BeTrue();
        outcome.Value!.Applied.Should().Be(1);
        game!.ApplyCalls.Should().Be(1);

        (await scheduler.RunDueOnceAsync()).Should().Be(0,
            "retrying the same window after completion still resolves to the one ledger operation");
        var after = await fixture.Current.Api.QueryOperationsAsync(
            new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
        after.Items.Should().ContainSingle();
        game.ApplyCalls.Should().Be(1);
    }

    [Fact]
    public async Task PlacementDispatcherExecutesTrustedAndRefusesSandboxedWithoutFallback()
    {
        var moduleSet = new LauncherModuleSet();
        moduleSet.Modules.Add(new LoadedModule(new PlacementTestModule("trusted.mod"), [])
        {
            Execution = ModuleExecution.InProcess,
        });
        moduleSet.Modules.Add(new LoadedModule(new PlacementTestModule("isolated.mod"), [])
        {
            Execution = ModuleExecution.Isolated,
        });
        var map = ModulePlacementMap.FromModules(moduleSet);
        map.Resolve("trusted.mod").Should().Be(ModuleOperationPlacement.TrustedInProcess);
        map.Resolve("isolated.mod").Should().Be(ModuleOperationPlacement.Sandboxed);
        map.Resolve("missing.mod").Should().Be(ModuleOperationPlacement.Unavailable);
        map.Resolve(null).Should().Be(ModuleOperationPlacement.TrustedInProcess);

        var dispatcher = new ModuleOperationDispatcher(
            map, Re.Platform.Local.Sandbox.FailClosedSandboxModuleDispatcher.Instance);
        var trustedCalls = 0;
        var isolatedCalls = 0;
        var value = await dispatcher.DispatchAsync(
            "trusted.mod",
            "test.op",
            ct =>
            {
                trustedCalls++;
                return Task.FromResult(42);
            });
        value.Should().Be(42);
        trustedCalls.Should().Be(1);

        var sandboxed = () => dispatcher.DispatchAsync(
            "isolated.mod",
            "test.op",
            ct =>
            {
                isolatedCalls++;
                return Task.FromResult(42);
            });
        var refusal = (await sandboxed.Should().ThrowAsync<ApiException>()).Which;
        refusal.Error.Code.Should().Be("sandbox.unavailable");
        refusal.Error.Details!["moduleId"].Should().Be("isolated.mod");
        isolatedCalls.Should().Be(0, "a sandbox refusal must never fall back to in-process work");

        var unknown = () => dispatcher.DispatchAsync(
            "missing.mod",
            "test.op",
            ct =>
            {
                isolatedCalls++;
                return Task.FromResult(42);
            });
        (await unknown.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("module.operation.unavailable");
        isolatedCalls.Should().Be(0);
    }

    [Fact]
    public async Task ReloadPublicationFailureRollsBackCatalogPointerAndKeepsOld()
    {
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-publication-{loads}", new FixtureGame()));
            });
        var oldGeneration = fixture.Current;
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var catalogBefore).Should().BeTrue();
        var inventoryPath = Path.Combine(
            fixture.Runtime.Paths.Data,
            "catalog",
            "v1",
            "read-models",
            "module-inventory.json");
        if (File.Exists(inventoryPath))
            File.Delete(inventoryPath);
        Directory.CreateDirectory(inventoryPath);
        try
        {
            var reload = () => fixture.Launcher.Generations.ReloadAsync();
            await reload.Should().ThrowAsync<Exception>(
                "the inventory publication failure must fail the reload closed");
            fixture.Current.Should().BeSameAs(oldGeneration);
            oldGeneration.IsRetired.Should().BeFalse();
            ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
                .TryReadCurrentGeneration(out var catalogAfter).Should().BeTrue();
            catalogAfter.Should().Be(catalogBefore).And.Be(oldGeneration.CatalogGeneration);
        }
        finally
        {
            if (Directory.Exists(inventoryPath))
                Directory.Delete(inventoryPath, recursive: true);
        }
    }

    [Fact]
    public async Task DrainRefusesNewOperationStartsWithoutStoppingQueries()
    {
        FixtureGame? game = null;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-drain", game));
            });
        game!.SelectEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        game.SelectRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = fixture.Current;
        var plan = await generation.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var handle = await generation.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            idempotencyKey: "drain-1");
        await game.SelectEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        (await fixture.Launcher.Generations.DrainAsync(TimeSpan.Zero)).Should().BeFalse();
        generation.IsDraining.Should().BeTrue();
        (await generation.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: FixtureGame.GameIdValue))).Items.Should().ContainSingle();
        var refused = () => generation.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            idempotencyKey: "drain-2");
        (await refused.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("daemon.busy");

        game.SelectRelease.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        (await fixture.Launcher.Generations.DrainAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        fixture.Launcher.Generations.CancelDrain();
        game.SelectRelease = null;
        var nextPlan = await generation.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var next = await generation.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(nextPlan.PlanId, nextPlan.PlanHash, nextPlan.RequiredGrants)),
            idempotencyKey: "drain-3");
        (await next.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Status
            .Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task TrustReloadSwapsGenerationAndFailureRollsBackSettingAndCatalog()
    {
        FixtureGame? game = null;
        var loads = 0;
        var failPinned = false;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                if (failPinned && trust.Mode == ModuleTrustMode.Pinned)
                    throw new InvalidOperationException("injected pinned reload failure");
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-{loads}", game));
            });
        var initial = fixture.Current;
        initial.TrustMode.Should().Be("permissive");
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var initialCatalog).Should().BeTrue();

        var saved = await fixture.Current.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        saved.Value.Should().Be("pinned");
        var reloaded = fixture.Current;
        reloaded.Should().NotBeSameAs(initial);
        reloaded.TrustMode.Should().Be("pinned");
        fixture.Launcher.CurrentTrust.Mode.Should().Be(ModuleTrustMode.Pinned);
        var snapshot = fixture.Launcher.Core.State.Snapshot();
        snapshot.CatalogGeneration.Should().Be(reloaded.CatalogGeneration);
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var pinnedCatalog).Should().BeTrue();
        pinnedCatalog.Should().Be(reloaded.CatalogGeneration);
        pinnedCatalog.Should().NotBe(initialCatalog);
        await initial.Disposed.WaitAsync(TimeSpan.FromSeconds(5));

        var failing = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                if (trust.Mode == ModuleTrustMode.Pinned)
                    throw new InvalidOperationException("injected pinned reload failure");
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-permissive", new FixtureGame()));
            });
        await using (failing)
        {
            var beforeGeneration = failing.Current;
            var beforeState = failing.Launcher.Core.State.Snapshot();
            ModuleCatalogStore.ForPaths(failing.Runtime.Paths)
                .TryReadCurrentGeneration(out var beforeCatalog).Should().BeTrue();
            var change = () => failing.Current.Api.SetSettingAsync(
                ProductSettingKeys.TrustMode, "pinned", WriteGrant);
            var error = (await change.Should().ThrowAsync<ApiException>()).Which;
            error.Error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
            failing.Current.Should().BeSameAs(beforeGeneration);
            failing.Current.TrustMode.Should().Be("permissive");
            failing.Launcher.CurrentTrust.Mode.Should().Be(ModuleTrustMode.Permissive);
            var afterState = failing.Launcher.Core.State.Snapshot();
            afterState.CatalogGeneration.Should().Be(beforeGeneration.CatalogGeneration);
            afterState.DaemonEpoch.Should().Be(beforeState.DaemonEpoch);
            (await failing.Current.Api.GetSettingAsync(ProductSettingKeys.TrustMode))
                .Value.Should().Be("permissive");
            ModuleCatalogStore.ForPaths(failing.Runtime.Paths)
                .TryReadCurrentGeneration(out var afterCatalog).Should().BeTrue();
            afterCatalog.Should().Be(beforeCatalog);
        }
    }

    [Fact]
    public async Task ProductionGenerationFactoryLoadsRealModuleAndUnloadsOnReload()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "rook-launcher-generation-module",
            Guid.NewGuid().ToString("n"));
        var moduleRoot = Path.Combine(root, "modules");
        try
        {
            var moduleDirectory = Path.Combine(moduleRoot, "external-sample");
            Directory.CreateDirectory(moduleDirectory);
            var source = Path.GetDirectoryName(typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location)!;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(moduleDirectory, Path.GetFileName(file)));
            File.WriteAllText(
                Path.Combine(moduleDirectory, "module.json"),
                """
                {
                  "schemaVersion": 1,
                  "id": "external-sample",
                  "assembly": "Re.Sample.ExternalModule.dll",
                  "entry": "Re.Sample.ExternalModule.ExternalModule"
                }
                """);
            await using var fixture = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) => await LauncherGenerationFactory.PrepareAsync(
                    launcher.Runtime, trust, launcher.Time, ct),
                modulesRoot: moduleRoot);
            var initial = fixture.Current;
            var captured = CaptureGeneration(initial);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var leaseHandle = await initial.StartOperationAsync(
                "module-unload-lease",
                "module-unload-fp",
                "Active lease during module unload",
                "test.module.unload.lease",
                async (context, token) =>
                {
                    await release.Task.ConfigureAwait(false);
                    return HostedOperationOutcome<string>.Success("done");
                });
            initial.ActiveLeases.Should().Be(1);

            var next = await fixture.Launcher.Generations.ReloadAsync();
            next.CatalogGeneration.Should().NotBe(initial.CatalogGeneration);
            initial.Disposed.IsCompleted.Should().BeFalse(
                "the active operation lease retains the retired generation");
            ForceCollection(captured.Assembly);
            captured.Assembly.IsAlive.Should().BeTrue(
                "the active lease keeps the collectible module assembly loaded");
            release.SetResult();
            var leasedOutcome = await leaseHandle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            leasedOutcome.Status.Should().Be(OperationStatus.Succeeded);
            await initial.Disposed.WaitAsync(TimeSpan.FromSeconds(10));
            initial = null!;
            ForceCollection(
                captured.Pending,
                captured.Host,
                captured.Services,
                captured.Set,
                captured.Module,
                captured.Assembly);
            var alive = string.Join(
                ", ",
                new[]
                {
                    (Name: "pending", Ref: captured.Pending),
                    (Name: "host", Ref: captured.Host),
                    (Name: "services", Ref: captured.Services),
                    (Name: "set", Ref: captured.Set),
                    (Name: "module", Ref: captured.Module),
                    (Name: "assembly", Ref: captured.Assembly),
                }.Where(item => item.Ref.IsAlive).Select(item => item.Name));
            alive.Should().BeEmpty(
                "the retired generation's plugin host, module instance, module set and collectible assembly must unload");
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task ExternalStoreWritePublishesStateResyncThroughSharedRevisionProbe()
    {
        FixtureGame? game = null;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-external", game));
            });
        var before = fixture.Launcher.Core.State.Snapshot();
        var cursor = new StateCursor(
            before.Revision, before.CatalogGeneration, before.DaemonEpoch);
        await using var watcher = fixture.Current.Api
            .WatchStateAsync(cursor, null, CancellationToken.None)
            .GetAsyncEnumerator();

        await fixture.Runtime.Store.SetAsync(
            new Re.Abi.EntityRef("test.external-write", "row-1"),
            new ExternalMutationRow { Value = "written by another writer" });

        var snapshot = await fixture.Current.Api.GetSettingsAsync();
        snapshot.StateRevision.Should().BeGreaterThan(before.Revision);
        var resyncSeen = false;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!resyncSeen && DateTimeOffset.UtcNow < deadline)
        {
            if (!await watcher.MoveNextAsync())
                break;
            if (watcher.Current is ResyncRequiredEvent resync
                && resync.Reason == StateResyncReasons.ExternalWrite)
            {
                resyncSeen = true;
            }
        }
        resyncSeen.Should().BeTrue();
    }

    [Fact]
    public void DaemonRuntimePathsHaveNoCliDependencyOrCommandProcessSpawn()
    {
        var repo = FindRepositoryRoot();
        var daemonFiles = new[]
        {
            "src/Re.LauncherHost/DaemonInvocation.cs",
            "src/Re.LauncherHost/HostRuntime.cs",
            "src/Re.LauncherHost/LauncherRuntime.cs",
            "src/Re.LauncherHost/HostGeneration.cs",
            "src/Re.LauncherHost/GenerationManager.cs",
            "src/Re.LauncherHost/LauncherGenerationFactory.cs",
            "src/Re.LauncherHost/OperationPlacement.cs",
            "src/Re.LauncherHost/OperationStoreHostPlugin.cs",
            "src/Re.LauncherHost/DaemonOperationScheduler.cs",
        };
        foreach (var relative in daemonFiles)
        {
            var text = File.ReadAllText(Path.Combine(repo, relative));
            text.Should().NotContain("Process.Start", relative);
            text.Should().NotContain("ProcessStartInfo", relative);
            text.Should().NotContain("Re.Cli", relative);
            text.Should().NotContain("ReCliPlugin", relative);
            text.Should().NotContain("Spectre", relative);
            text.Should().NotContain("DaemonGateway", relative);
            text.Should().NotContain("Re.Daemon", relative);
        }
        foreach (var relative in Directory.EnumerateFiles(
                     Path.Combine(repo, "src/Re.Application/Api"), "*.cs"))
        {
            var text = File.ReadAllText(relative);
            text.Should().NotContain("Process.Start", relative);
            text.Should().NotContain("ProcessStartInfo", relative);
        }

        var assembly = typeof(LauncherRuntime).Assembly;
        var references = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .ToArray();
        references.Should().NotContain("Re.Daemon");
        references.Should().NotContain("Spectre.Console");
    }

    [Fact]
    public async Task InProcessOperationDoesNotSpawnChildAndSettlesQuickly()
    {
        FixtureGame? game = null;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-latency", game));
            });
        var stopwatch = Stopwatch.StartNew();
        var targets = await fixture.Current.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: FixtureGame.GameIdValue));
        targets.Items.Should().ContainSingle();
        var plan = await fixture.Current.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var handle = await fixture.Current.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            idempotencyKey: "latency-1");
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        stopwatch.Stop();
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        Process.GetCurrentProcess().HasExited.Should().BeFalse(
            "the operation ran in-process without replacing or killing the host");
    }

    [Fact]
    public async Task TrustReloadCancellationAfterSwapRestoresExactPreviousIdentityAndDisk()
    {
        FixtureGame? game = null;
        var loads = 0;
        ModuleTrustPolicy? lastTrust = null;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                lastTrust = trust;
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-trust-{loads}", game));
            });
        var initial = fixture.Current;
        var originalSnapshot = initial.CatalogSnapshot;
        var originalTrust = initial.TrustPolicy;
        originalTrust.RequireRevocation.Should().BeFalse();
        using var cts = new CancellationTokenSource();
        var publishes = 0;
        fixture.Launcher.Generations.AfterPublishHook = _ =>
        {
            if (Interlocked.Increment(ref publishes) == 1)
                cts.Cancel();
        };

        var act = () => fixture.Current.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
        fixture.Launcher.Generations.AfterPublishHook = null;

        fixture.Current.CatalogGeneration.Should().Be(originalSnapshot.Generation);
        fixture.Current.CatalogDigest.Should().Be(originalSnapshot.Digest);
        fixture.Current.TrustMode.Should().Be("permissive");
        fixture.Current.TrustPolicy.Should().Be(originalTrust);
        fixture.Current.TrustPolicy.RequireRevocation.Should().BeFalse(
            "rolling back to permissive must not inherit pinned RequireRevocation");
        fixture.Launcher.CurrentTrust.Should().Be(originalTrust);
        var state = fixture.Launcher.Core.State.Snapshot();
        state.CatalogGeneration.Should().Be(originalSnapshot.Generation);
        state.CatalogDigest.Should().Be(originalSnapshot.Digest);
        fixture.Current.TrustMode.Should().Be("permissive");
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths).TryOpen(out var disk, out var diskError)
            .Should().BeTrue(diskError);
        disk!.Generation.Should().Be(originalSnapshot.Generation);
        disk.Digest.Should().Be(originalSnapshot.Digest);
        (await fixture.Current.Api.GetSettingAsync(ProductSettingKeys.TrustMode))
            .Value.Should().Be("permissive");
        loads.Should().BeGreaterThanOrEqualTo(3, "initial, forward and compensating rollback loads");
        lastTrust.Should().Be(originalTrust);
    }

    [Fact]
    public async Task ConcurrentGenerationReloadAndTrustChangeNeverRegressPublishedCatalog()
    {
        var loads = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-concurrent-{loads}", new FixtureGame()));
            });
        var gate = 0;
        fixture.Launcher.Generations.AfterPublishHook = _ =>
        {
            if (Interlocked.CompareExchange(ref gate, 1, 0) == 0)
            {
                entered.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            }
        };

        var trustTask = Task.Run(() => fixture.Current.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reloadTask = Task.Run(() => fixture.Launcher.Generations.ReloadAsync());
        await Task.Delay(50);
        reloadTask.IsCompleted.Should().BeFalse(
            "the concurrent reload waits on the generation switch lock");
        release.SetResult();
        await Task.WhenAll(trustTask, reloadTask).WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Launcher.Generations.AfterPublishHook = null;

        var current = fixture.Current;
        var snapshot = fixture.Launcher.Core.State.Snapshot();
        snapshot.CatalogGeneration.Should().Be(current.CatalogGeneration);
        snapshot.CatalogDigest.Should().Be(current.CatalogDigest);
        current.TrustMode.Should().Be("pinned");
        current.ModuleContractVersion.Should().NotBeNullOrWhiteSpace();
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var diskGeneration).Should().BeTrue();
        diskGeneration.Should().Be(current.CatalogGeneration);
        (await fixture.Current.Api.GetSettingAsync(ProductSettingKeys.TrustMode))
            .Value.Should().Be("pinned");
    }

    [Fact]
    public async Task SettingsReadsAreSerializedWithInFlightTrustChange()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-read-{loads}", new FixtureGame()));
            });
        fixture.Launcher.Generations.AfterPublishHook = _ =>
        {
            entered.TrySetResult();
            release.Task.GetAwaiter().GetResult();
        };
        var api = fixture.Current.Api;
        var setTask = Task.Run(() => api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var readTask = api.GetSettingAsync(ProductSettingKeys.TrustMode);
        var snapshotTask = api.GetSettingsAsync();
        await Task.Delay(50);
        readTask.IsCompleted.Should().BeFalse("trust reads wait for the in-flight trust change");
        snapshotTask.IsCompleted.Should().BeFalse();
        release.SetResult();
        (await setTask.WaitAsync(TimeSpan.FromSeconds(5))).Value.Should().Be("pinned");
        var read = await readTask.WaitAsync(TimeSpan.FromSeconds(5));
        read.Value.Should().Be("pinned");
        var settings = await snapshotTask.WaitAsync(TimeSpan.FromSeconds(5));
        settings.CatalogGeneration.Should().Be(fixture.Current.CatalogGeneration);
        fixture.Launcher.Generations.AfterPublishHook = null;
    }

    [Fact]
    public async Task TypedRecoveryRunsKernelRecoveryOnEmptyLegacyLedgerAndFoldsSummary()
    {
        const string operationId = "op_crash_typed";
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-recovery", game: null)),
            prepareRuntime: async runtime =>
            {
                await runtime.EnsureDaemonHostAsync();
                var store = new StoreOperationStore(runtime.Host.Store);
                await store.StartAsync(new OperationRecord
                {
                    OperationId = operationId,
                    IdempotencyKey = "crash-key",
                    RequestFingerprint = "crash-fingerprint",
                    Kind = "content.update.apply",
                    Title = "Crashed typed operation",
                    ResultContract = OperationResultContracts.For(typeof(ContentUpdateResult)),
                    Status = OperationStatus.Pending,
                    StartedAt = DateTimeOffset.UtcNow,
                    CatalogGeneration = "gen-prev",
                    CatalogDigest = "digest-prev",
                });
                Directory.CreateDirectory(runtime.Workspace.Root);
                await using var journal = new SqliteJournal(runtime.Workspace.Journal);
                await journal.WriteIntentsAsync(
                    new Re.Kernel.Contracts.OperationId("op_journal_crash"),
                    [
                        (
                            new Re.Kernel.Contracts.StepEnvelope(
                                new Re.Kernel.Contracts.StepId("step-1"),
                                Array.Empty<Re.Kernel.Contracts.Effect>(),
                                Re.Kernel.Contracts.Reversibility.Compensable,
                                Interruptible: true,
                                new Re.Kernel.Contracts.Payload("re.test/step@1", default)),
                            new Dictionary<string, string>()),
                    ],
                    CancellationToken.None);
            });

        fixture.Launcher.RecoveryDiagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == "recovery.kernel"
            && diagnostic.Details!["steps"] == "1");
        fixture.Launcher.RecoveryDiagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == "recovery.module");
        var summary = await fixture.Current.Api.GetOperationAsync(operationId);
        summary.Should().NotBeNull();
        summary!.Status.Should().Be(OperationStatus.RecoveryRequired);
        summary.Diagnostics!.Should().Contain(diagnostic =>
            diagnostic.Code == ApiErrorCodes.OperationInterrupted);
        summary.Diagnostics!.Should().Contain(diagnostic =>
            diagnostic.Code == "recovery.kernel" && diagnostic.Details!["steps"] == "1");
        var record = await fixture.Launcher.OperationStore.LoadAsync(operationId);
        record!.Status.Should().Be(OperationStatus.RecoveryRequired);
        var events = await fixture.Launcher.OperationStore.LoadEventsAsync(operationId, 0);
        events.OfType<OperationFinishedEvent>().Should().ContainSingle()
            .Which.Status.Should().Be(OperationStatus.RecoveryRequired);
    }

    [Fact]
    public async Task DaemonModuleRecoveryIsDeferredUntilStartupLeaseHolderCreatesRuntime()
    {
        var root = Directory.CreateTempSubdirectory("rook-module-recovery-lease-").FullName;
        var previousModules = Environment.GetEnvironmentVariable("RL_MODULES");
        try
        {
            Environment.SetEnvironmentVariable("RL_MODULES", null);
            var paths = ProductPaths.FromProfileRoot(root);
            Directory.CreateDirectory(paths.UserModules);
            var target = Path.Combine(paths.UserModules, "sample");
            var backup = Path.Combine(paths.UserModules, ".backups", "sample", "previous");
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(backup);
            var targetFile = Path.Combine(target, "value");
            var backupFile = Path.Combine(backup, "value");
            File.WriteAllText(targetFile, "new");
            File.WriteAllText(backupFile, "old");
            var journal = Re.Modules.ModuleReceiptStore.TransactionDirectoryFor(paths.UserModules);
            Directory.CreateDirectory(journal);
            File.WriteAllText(
                Path.Combine(journal, "crashed.json"),
                JsonSerializer.Serialize(
                    new
                    {
                        schemaVersion = 1,
                        operation = "module-install",
                        state = "prepared",
                        entries = new[]
                        {
                            new
                            {
                                target,
                                staged = Path.Combine(paths.UserModules, "gone"),
                                backup,
                                targetExisted = true,
                            },
                        },
                    },
                    Re.GameKit.AtomicFile.JsonOptions));

            var creation = await HostRuntime.CreateAsync(
                ["--profile", root, "--no-color", "daemon", "run"],
                paths,
                new KernelWorkspace(paths.KernelWorkspace),
                new SqliteAppStore(paths.Store),
                new LauncherHostOptions(),
                configurePlatformPlugins: null);
            creation.RecoveryError.Should().BeNull();
            using var runtime = creation.Runtime!;
            File.ReadAllText(targetFile).Should().Be("new",
                "daemon startup defers module recovery until the startup lease holder builds its runtime");

            await using var launcher = await LauncherRuntime.CreateAsync(runtime);
            File.ReadAllText(targetFile).Should().Be("old");
            launcher.Generations.Current.Should().NotBeNull();
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_MODULES", previousModules);
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task QueryAndPlanLeasesRetainGenerationUntilInFlightWorkCompletes()
    {
        FixtureGame? game = null;
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-query-lease-{loads}", game));
            });
        var generation = fixture.Current;
        game!.InspectEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        game.InspectRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queryTask = generation.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: FixtureGame.GameIdValue));
        var planTask = generation.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        await WaitForAsync(() => generation.ActiveLeases == 2, TimeSpan.FromSeconds(5));
        var next = await fixture.Launcher.Generations.ReloadAsync();
        next.Should().NotBeSameAs(generation);
        generation.IsRetired.Should().BeTrue();
        generation.Disposed.IsCompleted.Should().BeFalse(
            "in-flight query and plan leases keep the retired generation alive");
        game.InspectRelease.SetResult();

        var page = await queryTask.WaitAsync(TimeSpan.FromSeconds(5));
        page.Items.Should().ContainSingle();
        var plan = await planTask.WaitAsync(TimeSpan.FromSeconds(5));
        plan.CanApply.Should().BeTrue();
        generation.ActiveLeases.Should().Be(0);
        await generation.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task DoctorAndContentSearchLeasesRetainGenerationThroughReload()
    {
        BlockingDoctor? doctor = null;
        BlockingContentGame? content = null;
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                doctor ??= new BlockingDoctor();
                content ??= new BlockingContentGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-doctor-lease-{loads}",
                    placement: null,
                    doctor: doctor,
                    extraGame: content));
            });
        var generation = fixture.Current;
        doctor!.Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        doctor.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var doctorTask = generation.Api.GetDoctorReportAsync();
        await doctor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        generation.ActiveLeases.Should().Be(1);
        var next = await fixture.Launcher.Generations.ReloadAsync();
        next.Should().NotBeSameAs(generation);
        generation.Disposed.IsCompleted.Should().BeFalse("doctor lease keeps the old generation live");
        doctor.Release.SetResult();
        var report = await doctorTask.WaitAsync(TimeSpan.FromSeconds(5));
        report.IsHealthy.Should().BeTrue();
        await generation.Disposed.WaitAsync(TimeSpan.FromSeconds(5));

        // The next generation used the same BlockingContentGame instance; hold a content search
        // open across a retirement on the current generation.
        content!.SearchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        content.SearchRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var searchTask = next.Api.SearchContentAsync(
            new ContentSearchQuery("mod", GameId: BlockingContentGame.GameIdValue, InstanceId: "main"));
        await content.SearchEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        next.ActiveLeases.Should().Be(1);
        var third = await fixture.Launcher.Generations.ReloadAsync();
        third.Should().NotBeSameAs(next);
        next.IsRetired.Should().BeTrue();
        next.Disposed.IsCompleted.Should().BeFalse("content-search lease keeps the generation live");
        content.SearchRelease.SetResult();
        var results = await searchTask.WaitAsync(TimeSpan.FromSeconds(5));
        results.Items.Should().BeEmpty();
        await next.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PostPublishFailureRestoresCatalogPointerInventoryAndKeepsOldGeneration()
    {
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-post-publish-{loads}", new FixtureGame()));
            });
        var oldGeneration = fixture.Current;
        var stateBefore = fixture.Launcher.Core.State.Snapshot();
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var catalogBefore).Should().BeTrue();
        var inventoryPath = Path.Combine(
            fixture.Runtime.Paths.Data,
            "catalog",
            "v1",
            "read-models",
            "module-inventory.json");
        var inventoryBefore = File.Exists(inventoryPath) ? File.ReadAllBytes(inventoryPath) : null;
        fixture.Launcher.Generations.AfterPublishHook = _ =>
            throw new InvalidOperationException("injected post-publish failure");
        try
        {
            var reload = () => fixture.Launcher.Generations.ReloadAsync();
            await reload.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*injected post-publish failure*");
        }
        finally
        {
            fixture.Launcher.Generations.AfterPublishHook = null;
        }

        fixture.Current.Should().BeSameAs(oldGeneration);
        oldGeneration.IsRetired.Should().BeFalse();
        oldGeneration.IsDisposed.Should().BeFalse();
        fixture.Launcher.Core.State.Snapshot().Should().Be(stateBefore);
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var catalogAfter).Should().BeTrue();
        catalogAfter.Should().Be(catalogBefore);
        if (inventoryBefore is not null)
            File.ReadAllBytes(inventoryPath).Should().Equal(inventoryBefore);
        var reloaded = await fixture.Launcher.Generations.ReloadAsync();
        reloaded.Should().NotBeSameAs(oldGeneration);
    }

    [Fact]
    public async Task ReloadAndDisposeRaceSerializesOnSwitchGateWithoutDisposedCurrent()
    {
        var loads = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            async (launcher, trust, ct) =>
            {
                var load = Interlocked.Increment(ref loads);
                if (load == 2)
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                return LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-race-{load}", new FixtureGame());
            });
        var oldGeneration = fixture.Current;
        var reloadTask = Task.Run(() => fixture.Launcher.Generations.ReloadAsync());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disposeTask = Task.Run(async () => await fixture.Launcher.DisposeAsync());
        await Task.Delay(50);
        reloadTask.IsCompleted.Should().BeFalse();
        disposeTask.IsCompleted.Should().BeFalse(
            "disposal waits on the switch gate while a reload is in progress");
        release.SetResult();
        var next = await reloadTask.WaitAsync(TimeSpan.FromSeconds(5));
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(5));
        await next.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
        next.IsDisposed.Should().BeTrue();
        await oldGeneration.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
        var current = () => fixture.Launcher.Generations.Current;
        current.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task FailedPreparationAfterActivationDeactivatesPlugins()
    {
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-activation", new FixtureGame())));
        PluginHost? captured = null;
        var act = () => LauncherGenerationFactory.PrepareAsync(
            fixture.Runtime,
            fixture.Current.TrustPolicy,
            fixture.Launcher.Time,
            afterActivation: host =>
            {
                captured = host;
                throw new InvalidOperationException("injected failure after activation");
            },
            CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*injected failure after activation*");
        captured.Should().NotBeNull();
        captured!.State(DaemonGenerationPlatformPlugin.Id).Should().Be(PluginState.Disabled);
        captured.InstalledPlugins.Should().NotContain(plugin => plugin.State == PluginState.Active);
    }

    [Fact]
    public async Task ShutdownCancelsPromptWaitAndCompletesOperationAsCanceled()
    {
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-shutdown-prompt", new FixtureGame())));
        fixture.Launcher.Generations.ShutdownGrace = TimeSpan.FromSeconds(3);
        var generation = fixture.Current;
        var handle = await generation.StartOperationAsync(
            "shutdown-prompt-key",
            "shutdown-prompt-fp",
            "Shutdown prompt wait",
            "test.shutdown.prompt",
            async (context, token) =>
            {
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Text,
                        "Waiting for an answer",
                        RequiresAnswer: true),
                    token).ConfigureAwait(false);
                return HostedOperationOutcome<string>.Success(answer.Text ?? string.Empty);
            });
        var promptSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watchCts = new CancellationTokenSource();
        var watch = Task.Run(async () =>
        {
            await foreach (var item in generation.Api.WatchOperationAsync(
                               handle.OperationId, 0, watchCts.Token))
            {
                if (item is OperationPromptEvent)
                {
                    promptSeen.TrySetResult();
                    break;
                }
            }
        });
        await promptSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopwatch = Stopwatch.StartNew();
        await fixture.Launcher.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        stopwatch.Stop();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Canceled);
        await watchCts.CancelAsync();
        await watch.WaitAsync(TimeSpan.FromSeconds(5));
        await generation.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ShutdownIsBoundedWhenOperationIgnoresCancellation()
    {
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-shutdown-bounded", new FixtureGame())));
        fixture.Launcher.Generations.ShutdownGrace = TimeSpan.FromMilliseconds(200);
        var generation = fixture.Current;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await generation.StartOperationAsync(
            "shutdown-bounded-key",
            "shutdown-bounded-fp",
            "Shutdown bounded work",
            "test.shutdown.bounded",
            async (context, token) =>
            {
                await release.Task.ConfigureAwait(false);
                return HostedOperationOutcome<string>.Success("done");
            });
        var stopwatch = Stopwatch.StartNew();
        await fixture.Launcher.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        stopwatch.Stop();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        var pendingOutcome = handle.WaitAsync();
        pendingOutcome.IsCompleted.Should().BeFalse(
            "the durable operation row is left in flight instead of hanging shutdown");
        release.SetResult();
        var outcome = await pendingOutcome.WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        await generation.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ScheduledUpdateUsesPlannedPolicyMetadataAndRestartDoesNotDuplicate()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "rook-scheduler-restart-" + Guid.NewGuid().ToString("n"));
        var clock = new GenerationTestClock(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        try
        {
            FixtureGame? firstGame = null;
            var policy = new ContentUpdatePolicy(ContentUpdateModes.Always);
            var policyRevision = DaemonOperationScheduler.PolicyRevision(policy);
            var dueWindow = DaemonOperationScheduler.DueWindow(policy, clock.GetLocalNow());
            await using (var first = await LauncherGenerationFixture.CreateAsync(
                (launcher, trust, ct) =>
                {
                    firstGame ??= new FixtureGame();
                    return Task.FromResult(LauncherGenerationTestFactory.Pending(
                        launcher, trust, "gen-scheduled-1", firstGame));
                },
                time: clock,
                profileRoot: root,
                keepProfileOnDispose: true))
            {
                var updates = first.Current.Services.Require<ContentUpdateWorkflow>();
                await updates.SetPolicyAsync(FixtureGame.GameIdValue, policy);
                var scheduler = new DaemonOperationScheduler(
                    first.Current, first.Launcher.Core, clock);
                (await scheduler.RunDueOnceAsync()).Should().Be(1);
                var operations = await first.Current.Api.QueryOperationsAsync(
                    new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
                var scheduled = operations.Items.Should().ContainSingle().Subject;
                scheduled.Kind.Should().Be(DaemonOperationScheduler.OperationKind);
                var outcome = await first.Current.Api
                    .GetOperationOutcomeAsync<ContentUpdateResult>(scheduled.OperationId)
                    .WaitAsync(TimeSpan.FromSeconds(5));
                outcome!.IsSuccess.Should().BeTrue();
                outcome.Value!.Applied.Should().Be(1);
                firstGame!.ApplyCalls.Should().Be(1);
                var summary = await first.Current.Api.GetOperationAsync(scheduled.OperationId);
                var consent = summary!.Diagnostics!.Should()
                    .ContainSingle(diagnostic => diagnostic.Code == "content.update.scheduled-consent")
                    .Subject;
                consent.Details!["policyRevision"].Should().Be(policyRevision);
                consent.Details["dueWindow"].Should().Be(dueWindow);
                consent.Details["consentBasis"].Should().Be("stored-policy");
                consent.Details["planHash"].Should().NotBeNullOrWhiteSpace();
                summary.Diagnostics!.Should().Contain(diagnostic =>
                    diagnostic.Code == "content.update.scheduled-policy"
                    && diagnostic.Details!["policyRevision"] == policyRevision
                    && diagnostic.Details["dueWindow"] == dueWindow);
            }

            FixtureGame? secondGame = null;
            await using (var second = await LauncherGenerationFixture.CreateAsync(
                (launcher, trust, ct) =>
                {
                    secondGame ??= new FixtureGame();
                    return Task.FromResult(LauncherGenerationTestFactory.Pending(
                        launcher, trust, "gen-scheduled-2", secondGame));
                },
                time: clock,
                profileRoot: root))
            {
                var scheduler = new DaemonOperationScheduler(
                    second.Current, second.Launcher.Core, clock);
                (await scheduler.RunDueOnceAsync()).Should().Be(0,
                    "the durable (game, policy revision, due window) key survives runtime restart");
                var operations = await second.Current.Api.QueryOperationsAsync(
                    new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
                operations.Items.Should().ContainSingle();
                secondGame!.ApplyCalls.Should().Be(0);
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task TypedApiAndSchedulerRefuseIsolatedModuleWithoutInProcessFallback()
    {
        FixtureGame? game = null;
        var moduleSet = new LauncherModuleSet();
        moduleSet.Modules.Add(new LoadedModule(new PlacementTestModule("isolated.game"), [])
        {
            Execution = ModuleExecution.Isolated,
        });
        var placement = ModulePlacementMap.FromModules(moduleSet);
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-isolated-api", game, placement));
            });
        game!.InspectEntered = null;
        game.InspectRelease = null;
        var query = () => fixture.Current.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: FixtureGame.GameIdValue));
        (await query.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        var plan = () => fixture.Current.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        (await plan.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        var select = () => fixture.Current.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant("plan", "hash", [EffectKind.Write])),
            idempotencyKey: "isolated-select");
        (await select.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        game.SelectCalls.Should().Be(0);

        var updates = fixture.Current.Services.Require<ContentUpdateWorkflow>();
        await updates.SetPolicyAsync(FixtureGame.GameIdValue, new ContentUpdatePolicy(ContentUpdateModes.Always));
        var scheduler = new DaemonOperationScheduler(
            fixture.Current,
            fixture.Launcher.Core,
            new GenerationTestClock(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero)));
        var due = () => scheduler.RunDueOnceAsync();
        (await due.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        game.InspectCalls.Should().Be(0,
            "the scheduler refuses before inspecting an isolated module game in-process");
        game.ApplyCalls.Should().Be(0);
        var operations = await fixture.Launcher.Core.Operations.QueryOperationsAsync(
            new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
        operations.Items.Should().BeEmpty(
            "placement refusal happens before an in-process operation/effect runs");
    }

    [Fact]
    public async Task PlacementMapResolvesSecondaryAssemblyAndRefusesDynamicOwnership()
    {
        var directory = Directory.CreateTempSubdirectory("rook-placement-secondary-").FullName;
        AssemblyLoadContext? context = null;
        try
        {
            var moduleSource = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
            var secondarySource = typeof(EntityRef).Assembly.Location;
            var modulePath = Path.Combine(directory, Path.GetFileName(moduleSource));
            var secondaryPath = Path.Combine(directory, Path.GetFileName(secondarySource));
            File.Copy(moduleSource, modulePath, overwrite: true);
            File.Copy(secondarySource, secondaryPath, overwrite: true);
            context = new AssemblyLoadContext("placement-module-test", isCollectible: true);
            var moduleAssembly = context.LoadFromAssemblyPath(modulePath);
            var secondaryAssembly = context.LoadFromAssemblyPath(secondaryPath);
            var moduleType = moduleAssembly.GetType("Re.Sample.ExternalModule.ExternalModule")!;
            var module = (ILauncherModule)Activator.CreateInstance(moduleType)!;
            var secondaryType = secondaryAssembly.GetType("Re.Abi.EntityRef")!;

            var modules = new LauncherModuleSet();
            modules.Modules.Add(new LoadedModule(module, [])
            {
                Execution = ModuleExecution.Isolated,
            });
            var map = ModulePlacementMap.FromModules(modules);
            map.ResolveOwner(secondaryType).Should().Be(
                new ModuleOwnership(ModuleOwnershipKind.Module, "external-sample"));
            var dispatcher = new ModuleOperationDispatcher(
                map, Re.Platform.Local.Sandbox.FailClosedSandboxModuleDispatcher.Instance);
            var calls = 0;
            var secondaryDispatch = () => dispatcher.DispatchContributionAsync(
                secondaryType,
                "test.secondary",
                ct =>
                {
                    calls++;
                    return Task.FromResult(1);
                });
            (await secondaryDispatch.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be("sandbox.unavailable");
            calls.Should().Be(0);

            var dynamicAssembly = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("DynamicPlacementTest"), AssemblyBuilderAccess.Run);
            var dynamicType = dynamicAssembly
                .DefineDynamicModule("DynamicPlacementTest.dll")
                .DefineType("DynamicContribution", TypeAttributes.Public)
                .CreateType()!;
            map.ResolveOwner(dynamicType).Kind.Should().Be(ModuleOwnershipKind.Unknown);
            var dynamicDispatch = () => dispatcher.DispatchContributionAsync(
                dynamicType,
                "test.dynamic",
                ct =>
                {
                    calls++;
                    return Task.FromResult(1);
                });
            (await dynamicDispatch.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be("module.operation.unavailable");
            calls.Should().Be(0);
        }
        finally
        {
            context?.Unload();
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task HostedOperationCanceledStatusStaysCanceledInCoordinatorLedger()
    {
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-canceled-status", new FixtureGame())));
        var generation = fixture.Current;
        var handle = await generation.StartOperationAsync(
            "canceled-status-key",
            "canceled-status-fp",
            "Canceled hosted outcome",
            "test.canceled.status",
            (context, token) => Task.FromResult(
                new HostedOperationOutcome<string>(OperationStatus.Canceled, "value", null, [])));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Canceled);
        outcome.Error.Should().BeNull();
        var summary = await generation.Api.GetOperationAsync(handle.OperationId);
        summary!.Status.Should().Be(OperationStatus.Canceled);
        var record = await fixture.Launcher.OperationStore.LoadAsync(handle.OperationId);
        record!.Status.Should().Be(OperationStatus.Canceled);
        record.Error.Should().BeNull();
    }

    [Fact]
    public async Task ExternalStateProbeErrorsAreLoggedAndPollingPublishesResync()
    {
        var throwProbe = true;
        var revision = 1L;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-probe", new FixtureGame())),
            externalRevision: () => throwProbe
                ? throw new InvalidOperationException("probe boom")
                : Volatile.Read(ref revision));
        var previousError = Console.Error;
        var captured = new StringWriter();
        Console.SetError(captured);
        try
        {
            var snapshot = await fixture.Current.Api.GetSettingsAsync();
            snapshot.Should().NotBeNull();
        }
        finally
        {
            Console.SetError(previousError);
        }
        captured.ToString().Should().Contain("external state revision probe failed")
            .And.Contain("probe boom");

        throwProbe = false;
        var before = fixture.Launcher.Core.State.Snapshot();
        await using var watcher = fixture.Current.Api.WatchStateAsync(
                new StateCursor(before.Revision, before.CatalogGeneration, before.DaemonEpoch),
                null,
                CancellationToken.None)
            .GetAsyncEnumerator();
        var next = watcher.MoveNextAsync().AsTask();
        await Task.Delay(100);
        Volatile.Write(ref revision, 2);
        (await next.WaitAsync(TimeSpan.FromSeconds(3))).Should().BeTrue();
        watcher.Current.Should().BeOfType<ResyncRequiredEvent>()
            .Which.Reason.Should().Be(StateResyncReasons.ExternalWrite);
    }

    [Fact]
    public void LegacyDaemonStackFilesAreDeleted()
    {
        var repo = FindRepositoryRoot();
        foreach (var relative in new[]
                 {
                     "src/Re.Application/Operations/DaemonProtocol.cs",
                     "src/Re.Application/Operations/DaemonServer.cs",
                     "src/Re.Application/Operations/DaemonClient.cs",
                     "src/Re.Application/Operations/DaemonGateway.cs",
                     "src/Re.Application/Operations/DaemonEndpoint.cs",
                     "src/Re.Application/Operations/DaemonStartupLock.cs",
                     "src/Re.Application/Operations/DaemonPidFile.cs",
                     "src/Re.Application/Operations/DaemonBackground.cs",
                     "src/Re.Application/Operations/IDaemonLauncher.cs",
                     "src/Re.Application/Operations/CommandSessionHost.cs",
                     "src/Re.Application/Operations/CommandHistory.cs",
                     "src/Re.Application/Operations/CommandEnvelope.cs",
                     "src/Re.Application/Operations/OperationLedger.cs",
                     "src/Re.Application/Operations/OperationSession.cs",
                     "src/Re.Application/Operations/OperationSessionHost.cs",
                     "src/Re.Application/Operations/OperationEventHub.cs",
                     "src/Re.Application/Operations/DaemonRecovery.cs",
                     "src/Re.LauncherHost/LegacyDaemonWireHost.cs",
                     "src/Re.LauncherHost/DaemonComposition.cs",
                     "src/Re.LauncherHost/ProcessDaemonLauncher.cs",
                     "src/Re.LauncherHost/DaemonCommandHistory.cs",
                     "src/Re.Daemon/Legacy/LegacyOperationMigration.cs",
                     "src/Re.Daemon/Legacy/LegacyStoreAccess.cs",
                 })
        {
            File.Exists(Path.Combine(repo, relative)).Should().BeFalse(
                $"{relative} belonged to the removed daemon stack");
        }
        var hostAssembly = typeof(LauncherRuntime).Assembly;
        foreach (var retired in new[]
                 {
                     "Re.LauncherHost.DaemonComposition",
                     "Re.LauncherHost.LegacyDaemonWireHost",
                     "Re.LauncherHost.ProcessDaemonLauncher",
                     "Re.LauncherHost.DaemonCommandHistoryRecord",
                     "Re.LauncherHost.StoreCommandHistory",
                 })
        {
            hostAssembly.GetType(retired).Should().BeNull($"{retired} was removed in Cut 3");
        }
        var applicationAssembly = typeof(Re.Application.OperationStatus).Assembly;
        foreach (var retired in new[]
                 {
                     "Re.Application.Operations.DaemonProtocol",
                     "Re.Application.Operations.DaemonServer",
                     "Re.Application.Operations.DaemonClient",
                     "Re.Application.Operations.DaemonGateway",
                     "Re.Application.Operations.DaemonEndpoint",
                     "Re.Application.Operations.DaemonStartupLock",
                     "Re.Application.Operations.DaemonPidFile",
                     "Re.Application.Operations.DaemonBackground",
                     "Re.Application.Operations.IDaemonLauncher",
                     "Re.Application.Operations.CommandSessionHost",
                     "Re.Application.Operations.CommandHistoryEntry",
                     "Re.Application.Operations.ICommandHistoryStore",
                     "Re.Application.Operations.CommandEnvelope",
                     "Re.Application.Operations.OperationEventHub",
                     "Re.Application.Operations.OperationSessionHost",
                     "Re.Application.Operations.DaemonRecovery",
                     "Re.Application.Operations.DaemonOperationRecord",
                     "Re.Application.Operations.StoreOperationLedger",
                 })
        {
            applicationAssembly.GetType(retired).Should().BeNull($"{retired} was removed in Cut 3");
        }
        var removedTokens = new[]
        {
            "DaemonGateway",
            "DaemonBackground",
            "DaemonComposition",
            "LegacyDaemonWireHost",
            "ProcessDaemonLauncher",
            "CommandSessionHost",
            "OperationSessionHost",
            "OperationEventHub",
            "DaemonStartupLock",
            "IDaemonLauncher",
            "re.daemon/operation",
            "re.daemon/command-history",
        };
        foreach (var directory in new[]
                 {
                     "src/Re.LauncherHost", "src/Re.Cli.App", "src/Re.Daemon", "src/Re.Cli",
                 })
        {
            foreach (var file in Directory.EnumerateFiles(
                         Path.Combine(repo, directory), "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                         && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var relative = Path.GetRelativePath(repo, file);
                var text = File.ReadAllText(file);
                foreach (var token in removedTokens)
                    text.Should().NotContain(token, relative);
            }
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException("condition was not met before the timeout");
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Pending, WeakReference Host, WeakReference Services,
        WeakReference Set, WeakReference Module, WeakReference Assembly) CaptureGeneration(
        HostGeneration generation)
    {
        var pending = generation.Generation;
        pending.Modules.Modules.Should().ContainSingle(module =>
            module.Module.Id == "external-sample");
        pending.Host.InstalledPlugins.Select(plugin => plugin.Id.Value)
            .Should().Contain("re.vocab")
            .And.Contain("re.platform.playstats")
            .And.NotContain("re.cli");
        pending.Host.IsComponentRegistered("play.session").Should().BeTrue();
        pending.Modules.IsLoaded.Should().BeTrue(
            "the real module loader owns a collectible load context for the generation");
        var module = pending.Modules.Modules.Single().Module;
        return (
            new WeakReference(pending),
            new WeakReference(pending.Host),
            new WeakReference(pending.Services),
            new WeakReference(pending.Modules),
            new WeakReference(module),
            new WeakReference(module.GetType().Assembly));
    }

    private static void ForceCollection(params WeakReference[] references)
    {
        for (var attempt = 0; attempt < 30 && references.Any(reference => reference.IsAlive); attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("The Rook repository root was not found.");
    }

    private sealed record ExternalMutationRow
    {
        public string Value { get; init; } = string.Empty;
    }

    private sealed class PlacementTestModule(string id) : ILauncherModule
    {
        public string Id { get; } = id;
        public IReadOnlyList<ModuleCommandGroup> Groups => [];
        public void Register(IModuleBuilder builder) { }
    }
}
