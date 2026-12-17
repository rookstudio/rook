using System.Diagnostics;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Api;
using Re.Application.ContentUpdates;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.LauncherHost;
using Re.Modules;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;
using Re.Testing;
using Re.Vocab.Core;
using Launcher = Re.LauncherHost.LauncherHost;

namespace Re.Cli.Tests;

public sealed class LauncherGenerationHardeningTests
{
    private const string LaunchKind = "eco:test/launch";

    [Fact]
    public async Task ProductionSchedulerStartsThroughLauncherRuntimeAndRollsOverOnReload()
    {
        var games = new List<FixtureGame>();
        var clock = new GenerationTestClock(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                var game = new FixtureGame();
                lock (games)
                    games.Add(game);
                var index = games.Count;
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-prod-scheduler-{index}", game));
            },
            time: clock);
        fixture.Launcher.Generations.SchedulerInitialDelay = TimeSpan.FromMilliseconds(10);
        fixture.Launcher.Generations.SchedulerPollInterval = TimeSpan.FromMilliseconds(25);
        var updates = fixture.Current.Services.Require<ContentUpdateWorkflow>();
        await updates.SetPolicyAsync(
            FixtureGame.GameIdValue,
            new ContentUpdatePolicy(ContentUpdateModes.Always));
        await Task.Delay(80);
        games[0].ApplyCalls.Should().Be(0,
            "the production scheduler is attached but does not run before StartScheduling");

        using var cts = new CancellationTokenSource();
        fixture.Launcher.StartScheduling(cts.Token);
        await WaitForAsync(
            () => games.Count == 1 && games[0].ApplyCalls == 1,
            TimeSpan.FromSeconds(5));
        var initialOperations = await fixture.Current.Api.QueryOperationsAsync(
            new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
        initialOperations.Items.Should().ContainSingle()
            .Which.Kind.Should().Be(DaemonOperationScheduler.OperationKind);

        var firstGeneration = fixture.Current;
        var next = await fixture.Launcher.Generations.ReloadAsync();
        next.Should().NotBeSameAs(firstGeneration);
        clock.Advance(TimeSpan.FromDays(1));
        await WaitForAsync(
            () => games.Count == 2 && games[1].ApplyCalls >= 1,
            TimeSpan.FromSeconds(5));
        games[1].ApplyCalls.Should().Be(1);
        games[0].ApplyCalls.Should().Be(1, "the retired generation's scheduler stops on reload");
        var all = await next.Api.QueryOperationsAsync(
            new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
        all.Items.Should().HaveCount(2);
    }

    [Fact]
    public async Task DrainWaitsOnlyForActiveOperationsAndDoesNotBlockReload()
    {
        FixtureGame? game = null;
        var content = new BlockingContentGame();
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher,
                    trust,
                    $"gen-drain-leases-{loads}",
                    game,
                    extraGame: content));
            });
        var generation = fixture.Current;
        content.SearchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        content.SearchRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = generation.Api.SearchContentAsync(
            new ContentSearchQuery("mod", GameId: BlockingContentGame.GameIdValue, InstanceId: "main"));
        await content.SearchEntered!.Task.WaitAsync(TimeSpan.FromSeconds(5));
        generation.ActiveLeases.Should().Be(1);
        generation.ActiveOperations.Should().Be(0);

        var watch = Stopwatch.StartNew();
        (await fixture.Launcher.Generations.DrainAsync(TimeSpan.FromSeconds(2))).Should().BeTrue(
            "a query call lease is not an active operation");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
        content.SearchRelease!.SetResult();
        await search.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Launcher.Generations.CancelDrain();

        game!.SelectEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        game.SelectRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = await generation.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var handle = await generation.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            idempotencyKey: "drain-test-op");
        await game.SelectEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        generation.ActiveOperations.Should().Be(1);
        var drainTask = Task.Run(() =>
            fixture.Launcher.Generations.DrainAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(50);
        drainTask.IsCompleted.Should().BeFalse();
        var next = await fixture.Launcher.Generations.ReloadAsync()
            .WaitAsync(TimeSpan.FromSeconds(5));
        next.Should().NotBeSameAs(generation);
        drainTask.IsCompleted.Should().BeFalse(
            "reload did not wait for the drain because drain does not hold the switch gate");
        game.SelectRelease.SetResult();
        (await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Status
            .Should().Be(OperationStatus.Succeeded);
        (await drainTask.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        await generation.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task DrainWaitsForOperationLeaseTakenBeforeCoordinatorRegistrationAfterReload()
    {
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher,
                trust,
                $"gen-drain-pre-registration-lease-{Interlocked.Increment(ref loads)}",
                new FixtureGame())));
        var generation = fixture.Current;
        var lease = generation.AcquireOperationLease();
        try
        {
            generation.ActiveOperations.Should().Be(1);
            var next = await fixture.Launcher.Generations.ReloadAsync()
                .WaitAsync(TimeSpan.FromSeconds(5));
            next.Should().NotBeSameAs(generation);
            generation.IsRetired.Should().BeTrue();
            generation.ActiveOperations.Should().Be(1,
                "the pre-registration operation lease stays on the retired generation");

            (await fixture.Launcher.Generations.DrainAsync(TimeSpan.Zero)).Should().BeFalse(
                "a lease acquired before the coordinator registration inserts an entry is active work");
            var drain = Task.Run(() =>
                fixture.Launcher.Generations.DrainAsync(TimeSpan.FromSeconds(5)));
            await Task.Delay(50);
            drain.IsCompleted.Should().BeFalse();
            lease.Dispose();
            (await drain.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        }
        finally
        {
            lease.Dispose();
            fixture.Launcher.Generations.CancelDrain();
        }
        await generation.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task DisposeIsBoundedWhileReloadHoldsTheSwitchGate()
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
                    await release.Task.ConfigureAwait(false);
                }
                return LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-dispose-reload-{load}", new FixtureGame());
            });
        fixture.Launcher.Generations.ShutdownGrace = TimeSpan.FromMilliseconds(150);
        var reload = Task.Run(() => fixture.Launcher.Generations.ReloadAsync());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var watch = Stopwatch.StartNew();
        await fixture.Launcher.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        watch.Stop();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        var current = () => fixture.Launcher.Generations.Current;
        current.Should().Throw<ObjectDisposedException>(
            "a timed-out dispose must never expose the retired generation as current");
        release.SetResult();
        var act = () => reload.WaitAsync(TimeSpan.FromSeconds(5));
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task DisposeIsBoundedByBlockingCancellationCallbacks()
    {
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-dispose-callback", new FixtureGame())));
        fixture.Launcher.Generations.ShutdownGrace = TimeSpan.FromMilliseconds(150);
        var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unblock = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await fixture.Current.StartOperationAsync(
            "blocking-cancel-key",
            "blocking-cancel-fp",
            "Blocking cancellation callback",
            "test.blocking-cancel",
            async (context, token) =>
            {
                using var registration = context.CancellationToken.Register(() =>
                {
                    callbackEntered.TrySetResult();
                    unblock.Wait();
                });
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                return HostedOperationOutcome<string>.Success("unreachable");
            });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var watch = Stopwatch.StartNew();
        await fixture.Launcher.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        watch.Stop();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        unblock.Set();
        await callbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Canceled);
    }

    [Fact]
    public async Task DisposeIsBoundedWhileDrainWaitsForActiveOperation()
    {
        FixtureGame? game = null;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, "gen-dispose-drain", game));
            });
        fixture.Launcher.Generations.ShutdownGrace = TimeSpan.FromMilliseconds(150);
        var generation = fixture.Current;
        game!.SelectEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        game.SelectRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = await generation.Api.PlanTargetSwitchAsync(FixtureGame.GameIdValue, "alt");
        var handle = await generation.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            idempotencyKey: "dispose-drain-op");
        await game.SelectEntered!.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var drain = Task.Run(() => fixture.Launcher.Generations.DrainAsync(TimeSpan.FromSeconds(3)));
        await Task.Delay(50);
        var watch = Stopwatch.StartNew();
        await fixture.Launcher.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        watch.Stop();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        game.SelectRelease!.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().BeOneOf(OperationStatus.Succeeded, OperationStatus.Canceled);
        await drain.WaitAsync(TimeSpan.FromSeconds(5));
        await generation.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ProductionProbeCorruptStoreLogsAndEmitsFailClosedExternalWriteResync()
    {
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-probe-corrupt", new FixtureGame())));
        var storePath = fixture.Runtime.Paths.Store;
        var originalBytes = File.ReadAllBytes(storePath);
        var before = fixture.Launcher.Core.State.Snapshot();
        var previousError = Console.Error;
        var captured = new StringWriter();
        try
        {
            File.WriteAllBytes(storePath, Encoding.UTF8.GetBytes("not a sqlite database"));
            Console.SetError(captured);
            await using var watcher = fixture.Current.Api.WatchStateAsync(
                    new StateCursor(before.Revision, before.CatalogGeneration, before.DaemonEpoch),
                    null,
                    CancellationToken.None)
                .GetAsyncEnumerator();
            (await watcher.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
                .Should().BeTrue();
            watcher.Current.Should().BeOfType<ResyncRequiredEvent>()
                .Which.Reason.Should().Be(StateResyncReasons.ExternalWrite);
        }
        finally
        {
            Console.SetError(previousError);
            File.WriteAllBytes(storePath, originalBytes);
        }
        captured.ToString().Should().Contain("external state revision probe failed");
    }

    [Fact]
    public async Task RevisionProbeExcludesLedgerRowsAndSurfacesStoreFailures()
    {
        var directory = Directory.CreateTempSubdirectory("rook-revision-probe-").FullName;
        try
        {
            var storePath = Path.Combine(directory, "product.db");
            {
                var store = new SqliteAppStore(storePath);
                await store.SetAsync(new EntityRef("account", "a1"), new ProbeRow { Value = "one" });
                var probe = new SqliteStoreRevisionProbe(storePath);
                var baseline = probe.Read();
                foreach (var kind in new[]
                         {
                             "re.application/operation",
                             "re.application/operation-idempotency",
                             "re.launcher/scheduled-operation-dedup",
                             "re.daemon/operation",
                             "re.daemon/command-history",
                         })
                {
                    await store.SetAsync(new EntityRef(kind, "row-1"), new ProbeRow { Value = "ledger" });
                }
                probe.Read().Should().Be(baseline,
                    "operation/legacy ledger rows are excluded from the external mutation revision");
                await store.SetAsync(new EntityRef("account", "a2"), new ProbeRow { Value = "two" });
                probe.Read().Should().NotBe(baseline);
            }
            new SqliteStoreRevisionProbe(Path.Combine(directory, "absent.db"))
                .Read().Should().Be(0);
            var corruptPath = Path.Combine(directory, "corrupt.db");
            File.WriteAllText(corruptPath, "not a sqlite database");
            var read = () => new SqliteStoreRevisionProbe(corruptPath).Read();
            read.Should().Throw<Exception>("a corrupt store must not be reported as revision zero");
        }
        finally
        {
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
    public async Task IsolatedModuleServicesRefuseOverviewAccountsDoctorProbesLocalIdentityAndTypedServices()
    {
        var accounts = new IsolatedAccountDirectory();
        var settings = new IsolatedSettingsService();
        var targets = new IsolatedTargetRegistry();
        var identities = new IsolatedLocalIdentities();
        var probe = new IsolatedDoctorProbe();
        var moduleSet = new LauncherModuleSet();
        moduleSet.Modules.Add(new LoadedModule(new IsolatedModuleMarker(), [])
        {
            Execution = ModuleExecution.Isolated,
        });
        var placement = ModulePlacementMap.FromModules(moduleSet);
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher,
                trust,
                "gen-isolated-services",
                game: null,
                placement: placement,
                doctor: new ProductDoctor([probe]),
                configureServices: services =>
                {
                    services.Provide<IAccountDirectory>(accounts);
                    services.Provide<ISettingsService>(settings);
                    services.Provide<IGameTargetRegistry>(targets);
                    services.Provide<ILocalIdentities>(identities);
                })));

        var overview = () => fixture.Current.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: false));
        (await overview.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        accounts.Calls.Should().Be(0, "the isolated account service never runs in-process");

        var doctor = () => fixture.Current.Api.GetDoctorReportAsync();
        (await doctor.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        probe.Calls.Should().Be(0, "the isolated doctor probe never runs in-process");

        var identity = () => fixture.Current.Api.GetLocalIdentityAsync();
        (await identity.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        identities.Calls.Should().Be(0);

        var settingsCall = () => fixture.Current.Api.GetSettingsAsync();
        (await settingsCall.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        settings.Calls.Should().Be(0);

        var targetCall = () => fixture.Current.Api.QueryTargetsAsync(
            new TargetsQuery());
        (await targetCall.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        targets.Calls.Should().Be(0);
    }

    [Fact]
    public async Task IsolatedGameStatusProviderIsRefusedAcrossSurfacesWithoutInvocation()
    {
        var provider = new IsolatedGameStatusProvider();
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher,
                trust,
                "gen-isolated-provider",
                game: null,
                configureServices: services =>
                {
                    var registry = (GameStatusRegistry)services.Require<IGameStatusRegistry>();
                    registry.AddProviderWithOwner(provider, "isolated.provider", isolated: true);
                })));
        var api = fixture.Current.Api;

        async Task AssertSandboxAsync(Func<Task> action)
        {
            var refusal = (await action.Should().ThrowAsync<ApiException>()).Which;
            refusal.Error.Code.Should().Be("sandbox.unavailable");
            refusal.Error.Details!["moduleId"].Should().Be("isolated.provider");
        }

        await AssertSandboxAsync(() => api.GetOverviewAsync());
        await AssertSandboxAsync(() => api.QueryTargetsAsync(new TargetsQuery()));
        await AssertSandboxAsync(() => api.GetDoctorReportAsync());
        await AssertSandboxAsync(() => api.QueryContentProfilesAsync(new ContentProfilesQuery()));
        await AssertSandboxAsync(() => api.GetContentProfileAsync("eco:isolated", "main"));
        await AssertSandboxAsync(() => api.PreviewLaunchAsync(
            new LaunchCommand("eco:isolated", "main")));
        var updates = fixture.Current.Services.Require<ContentUpdateWorkflow>();
        await updates.SetPolicyAsync(
            "eco:isolated", new ContentUpdatePolicy(ContentUpdateModes.Always));
        var scheduler = new DaemonOperationScheduler(
            fixture.Current,
            fixture.Launcher.Core,
            new GenerationTestClock(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero)));
        await AssertSandboxAsync(() => scheduler.RunDueOnceAsync());
        provider.Calls.Should().Be(0, "isolated provider code never runs in-process");
    }

    [Fact]
    public async Task TrustedGameStatusProviderStillListsAndInspectsGames()
    {
        var provider = new TrustedGameStatusProvider(new FixtureGame());
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher,
                trust,
                "gen-trusted-provider",
                game: null,
                configureServices: services =>
                {
                    var registry = (GameStatusRegistry)services.Require<IGameStatusRegistry>();
                    registry.AddProvider(provider);
                })));
        var overview = await fixture.Current.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false));
        overview.Games.Should().ContainSingle()
            .Which.GameId.Should().Be(FixtureGame.GameIdValue);
        provider.Calls.Should().Be(1,
            "the placement gate and the overview read share one game snapshot");
    }

    [Fact]
    public async Task DynamicProviderReturningIsolatedGameAfterGateIsRefused()
    {
        var moduleSet = new LauncherModuleSet();
        moduleSet.Modules.Add(new LoadedModule(new Re.Sample.Game.GameModule(), [])
        {
            Execution = ModuleExecution.Isolated,
        });
        var placement = ModulePlacementMap.FromModules(moduleSet);
        var isolatedType = typeof(Re.Sample.Game.GameModule).Assembly.GetType(
            "Re.Sample.Game.SampleGameStatus", throwOnError: true)!;
        var isolatedGame = (IGameStatus)Activator.CreateInstance(isolatedType)!;
        var provider = new SwitchingGameStatusProvider(new FixtureGame(), isolatedGame);
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher,
                trust,
                "gen-switching-provider",
                game: null,
                placement: placement,
                configureServices: services =>
                {
                    var registry = (GameStatusRegistry)services.Require<IGameStatusRegistry>();
                    registry.AddProvider(provider);
                })));
        var api = fixture.Current.Api;

        var first = await api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false));
        first.Games.Should().ContainSingle()
            .Which.GameId.Should().Be(FixtureGame.GameIdValue);
        provider.Calls.Should().Be(1,
            "the API must use the snapshot it gated instead of re-listing games");

        var second = () => api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false));
        (await second.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        provider.Calls.Should().Be(2);
    }

    [Fact]
    public async Task IsolatedLaunchExtensionIsRefusedForPreviewAndLaunchWithoutInvocation()
    {
        var launch = await CreateLaunchWorkflowAsync("ext.isolated");
        try
        {
            var moduleSet = new LauncherModuleSet();
            moduleSet.Modules.Add(new LoadedModule(new Re.Sample.Game.GameModule(), [])
            {
                Execution = ModuleExecution.Isolated,
            });
            moduleSet.LaunchExtensionContributions.Add(new LaunchExtensionContribution(
                launch.Extension, "sample-game", ModuleExecution.Isolated));
            var placement = ModulePlacementMap.FromModules(moduleSet);
            await using var fixture = await LauncherGenerationFixture.CreateAsync(
                (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher,
                    trust,
                    "gen-isolated-extension",
                    new FixtureGame(),
                    placement: placement,
                    configureServices: services => services.Provide(launch.Workflow),
                    modules: moduleSet)));
            var api = fixture.Current.Api;
            var command = new LaunchCommand(
                FixtureGame.GameIdValue, "alt", SubjectKind: LaunchKind);

            var preview = () => api.PreviewLaunchAsync(command);
            (await preview.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be("sandbox.unavailable");
            launch.Extension.ExtendCalls.Should().Be(0);

            var started = () => api.LaunchAsync(
                command,
                new ConsentGrant("plan", "hash", [EffectKind.Write]),
                "isolated-extension-launch");
            (await started.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be("sandbox.unavailable");
            launch.Extension.ExtendCalls.Should().Be(0);
            launch.Extension.PrepareCalls.Should().Be(0);
            var operations = await api.QueryOperationsAsync(
                new OperationsQuery(IncludeFinished: true));
            operations.Items.Should().BeEmpty();
        }
        finally
        {
            TryDeleteDirectory(launch.Root);
        }
    }

    [Fact]
    public async Task TrustedLaunchExtensionStillPreviewsAndPrepares()
    {
        var launch = await CreateLaunchWorkflowAsync("ext.trusted");
        try
        {
            var moduleSet = new LauncherModuleSet();
            moduleSet.Modules.Add(new LoadedModule(new Re.Sample.Game.GameModule(), [])
            {
                Execution = ModuleExecution.InProcess,
            });
            moduleSet.LaunchExtensionContributions.Add(new LaunchExtensionContribution(
                launch.Extension, "sample-game", ModuleExecution.InProcess));
            var placement = ModulePlacementMap.FromModules(moduleSet);
            await using var fixture = await LauncherGenerationFixture.CreateAsync(
                (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher,
                    trust,
                    "gen-trusted-extension",
                    new FixtureGame(),
                    placement: placement,
                    configureServices: services => services.Provide(launch.Workflow),
                    modules: moduleSet)));
            var api = fixture.Current.Api;
            var command = new LaunchCommand(
                FixtureGame.GameIdValue, "alt", SubjectKind: LaunchKind);

            var plan = await api.PreviewLaunchAsync(command);
            plan.CanApply.Should().BeTrue();
            launch.Extension.ExtendCalls.Should().Be(1);
            launch.Extension.PrepareCalls.Should().Be(0);

            var handle = await api.LaunchAsync(
                command,
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
                "trusted-extension-launch");
            var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            outcome.Status.Should().Be(
                OperationStatus.Succeeded,
                outcome.Error?.Message ?? outcome.Diagnostics.FirstOrDefault()?.Message);
            launch.Extension.PrepareCalls.Should().Be(1);
            launch.Runner.Starts.Should().Be(1);
        }
        finally
        {
            TryDeleteDirectory(launch.Root);
        }
    }

    [Fact]
    public async Task DrainRemainsEnforcedOnGenerationCreatedDuringReload()
    {
        FixtureGame? game = null;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-drain-reload-{game.SelectCalls}", game));
            });
        var generation = fixture.Current;
        game!.SelectEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        game.SelectRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = await generation.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var handle = await generation.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            idempotencyKey: "drain-reload-old");
        await game.SelectEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var drainTask = Task.Run(() =>
            fixture.Launcher.Generations.DrainAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(50);

        var next = await fixture.Launcher.Generations.ReloadAsync()
            .WaitAsync(TimeSpan.FromSeconds(5));
        next.Should().NotBeSameAs(generation);
        next.IsDraining.Should().BeTrue();
        fixture.Launcher.Generations.IsDraining.Should().BeTrue();

        var nextPlan = await next.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var refused = () => next.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(nextPlan.PlanId, nextPlan.PlanHash, nextPlan.RequiredGrants)),
            idempotencyKey: "drain-reload-new");
        (await refused.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("daemon.busy");

        game.SelectRelease.SetResult();
        game.SelectRelease = null;
        game.SelectEntered = null;
        (await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Status
            .Should().Be(OperationStatus.Succeeded);
        (await drainTask.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        fixture.Launcher.Generations.CancelDrain();
        next.IsDraining.Should().BeFalse();
        fixture.Launcher.Generations.IsDraining.Should().BeFalse();

        var finalPlan = await next.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var allowed = await next.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(finalPlan.PlanId, finalPlan.PlanHash, finalPlan.RequiredGrants)),
            idempotencyKey: "drain-reload-allowed");
        (await allowed.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Status
            .Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task ReloadPublishesDrainingGenerationBeforeCurrentBecomesVisible()
    {
        FixtureGame? game = null;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-drain-publish-{game.SelectCalls}", game));
            });
        var oldGeneration = fixture.Current;
        game!.SelectEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        game.SelectRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = await oldGeneration.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var handle = await oldGeneration.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants)),
            idempotencyKey: "drain-publish-old");
        await game.SelectEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var drainTask = Task.Run(() =>
            fixture.Launcher.Generations.DrainAsync(TimeSpan.FromSeconds(5)));
        await WaitForAsync(() => oldGeneration.IsDraining, TimeSpan.FromSeconds(5));

        var hookEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHook = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Launcher.Generations.AfterCurrentPublishedHook = _ =>
        {
            hookEntered.TrySetResult();
            releaseHook.Task.GetAwaiter().GetResult();
        };
        var reloadTask = Task.Run(() => fixture.Launcher.Generations.ReloadAsync());
        HostGeneration? nextGeneration = null;
        try
        {
            await hookEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // The reload thread is paused inside the publication critical section with the new
            // generation already published as Current.
            var published = fixture.Launcher.Generations.Current;
            published.Should().NotBeSameAs(oldGeneration);
            nextGeneration = published;
            published.IsDraining.Should().BeTrue(
                "the generation is marked draining before it can be observed as current");
            var refused = () => published.Api.SelectTargetAsync(
                new TargetSelectCommand(
                    FixtureGame.GameIdValue,
                    "alt",
                    new ConsentGrant("plan", "hash", [EffectKind.Write])),
                idempotencyKey: "drain-publish-new");
            var refusal = (await refused.Should().ThrowAsync<ApiException>()).Which;
            refusal.Error.Code.Should().Be("daemon.busy");
            game.SelectCalls.Should().Be(1,
                "the refused start never reached the game's module code");
            (await published.Api.QueryTargetsAsync(
                new TargetsQuery(GameId: FixtureGame.GameIdValue)))
                .Items.Should().ContainSingle();
        }
        finally
        {
            fixture.Launcher.Generations.AfterCurrentPublishedHook = null;
            releaseHook.TrySetResult();
        }
        var next = await reloadTask.WaitAsync(TimeSpan.FromSeconds(5));
        next.Should().BeSameAs(nextGeneration);
        next.IsDraining.Should().BeTrue();
        game.SelectRelease.SetResult();
        game.SelectRelease = null;
        game.SelectEntered = null;
        (await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Status
            .Should().Be(OperationStatus.Succeeded);
        (await drainTask.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        fixture.Launcher.Generations.CancelDrain();
        next.IsDraining.Should().BeFalse();

        var nextPlan = await next.Api.PlanTargetSwitchAsync(
            FixtureGame.GameIdValue, "alt");
        var allowed = await next.Api.SelectTargetAsync(
            new TargetSelectCommand(
                FixtureGame.GameIdValue,
                "alt",
                new ConsentGrant(nextPlan.PlanId, nextPlan.PlanHash, nextPlan.RequiredGrants)),
            idempotencyKey: "drain-publish-allowed");
        (await allowed.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Status
            .Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task ShutdownCancelsEveryActiveOperationBeyondOneQueryPage()
    {
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-shutdown-many", new FixtureGame())),
            externalRevision: () => 1);
        fixture.Launcher.Generations.ShutdownGrace = TimeSpan.FromSeconds(5);
        var generation = fixture.Current;
        var handles = new List<OperationHandle<string>>();
        for (var index = 0; index < 205; index++)
        {
            handles.Add(await generation.StartOperationAsync(
                $"shutdown-many-key-{index}",
                $"shutdown-many-fp-{index}",
                $"Shutdown many {index}",
                "test.shutdown.many",
                async (context, token) =>
                {
                    await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                    return HostedOperationOutcome<string>.Success("unreachable");
                }));
        }
        generation.ActiveOperations.Should().Be(205);
        var watch = Stopwatch.StartNew();
        await fixture.Launcher.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(9));
        foreach (var handle in handles)
        {
            var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            outcome.Status.Should().Be(OperationStatus.Canceled);
        }
    }

    [Fact]
    public async Task ShutdownDoesNotBlockOnSlowRevisionProbeBeforeCancelingOperations()
    {
        using var unblock = new ManualResetEventSlim(false);
        var blockProbe = 0;
        var probeCalls = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(LauncherGenerationTestFactory.Pending(
                launcher, trust, "gen-shutdown-slow-probe", new FixtureGame())),
            externalRevision: () =>
            {
                Interlocked.Increment(ref probeCalls);
                if (Volatile.Read(ref blockProbe) != 0)
                    unblock.Wait(TimeSpan.FromSeconds(10));
                return 7L;
            });
        fixture.Launcher.Generations.ShutdownGrace = TimeSpan.FromMilliseconds(250);
        var generation = fixture.Current;
        var handle = await generation.StartOperationAsync(
            "shutdown-slow-probe-key",
            "shutdown-slow-probe-fp",
            "Shutdown slow probe",
            "test.shutdown.probe",
            async (context, token) =>
            {
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                return HostedOperationOutcome<string>.Success("unreachable");
            });
        Volatile.Write(ref blockProbe, 1);
        var watch = Stopwatch.StartNew();
        try
        {
            await fixture.Launcher.DisposeAsync().AsTask()
                .WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            unblock.Set();
        }
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1.5));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Canceled);
        Volatile.Read(ref probeCalls).Should().Be(1,
            "shutdown cancels from the in-memory ledger instead of probing the store");
    }

    [Fact]
    public async Task ScheduledUpdateDedupSurvivesRetentionPruneAndRuntimeRestart()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "rook-scheduler-retention-" + Guid.NewGuid().ToString("n"));
        var clock = new GenerationTestClock(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        try
        {
            FixtureGame? firstGame = null;
            string scheduledOperationId;
            await using (var first = await LauncherGenerationFixture.CreateAsync(
                (launcher, trust, ct) =>
                {
                    firstGame ??= new FixtureGame();
                    return Task.FromResult(LauncherGenerationTestFactory.Pending(
                        launcher, trust, "gen-retention-1", firstGame));
                },
                time: clock,
                profileRoot: root,
                keepProfileOnDispose: true,
                retention: 1))
            {
                var updates = first.Current.Services.Require<ContentUpdateWorkflow>();
                await updates.SetPolicyAsync(
                    FixtureGame.GameIdValue,
                    new ContentUpdatePolicy(ContentUpdateModes.Always));
                var scheduler = new DaemonOperationScheduler(first.Current, first.Launcher.Core, clock);
                (await scheduler.RunDueOnceAsync()).Should().Be(1);
                var operations = await first.Current.Api.QueryOperationsAsync(
                    new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
                scheduledOperationId = operations.Items.Should().ContainSingle().Subject.OperationId;
                await WaitForAsync(
                    () => first.Current.Api.GetOperationAsync(scheduledOperationId)
                        .GetAwaiter().GetResult()?.Status == OperationStatus.Succeeded,
                    TimeSpan.FromSeconds(5));
                var evicting = await first.Current.StartOperationAsync(
                    "evict-scheduled",
                    "evict-scheduled-fp",
                    "Evict scheduled row",
                    "test.evict",
                    (context, token) => Task.FromResult(
                        HostedOperationOutcome<string>.Success("evicted")));
                await evicting.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                (await first.Launcher.OperationStore.LoadAsync(scheduledOperationId)).Should().BeNull(
                    "retention pruning evicted the scheduled operation row");
            }

            FixtureGame? secondGame = null;
            await using (var second = await LauncherGenerationFixture.CreateAsync(
                (launcher, trust, ct) =>
                {
                    secondGame ??= new FixtureGame();
                    return Task.FromResult(LauncherGenerationTestFactory.Pending(
                        launcher, trust, "gen-retention-2", secondGame));
                },
                time: clock,
                profileRoot: root,
                retention: 1))
            {
                var scheduler = new DaemonOperationScheduler(second.Current, second.Launcher.Core, clock);
                (await scheduler.RunDueOnceAsync()).Should().Be(0,
                    "the durable scheduled-window dedup key survives operation retention eviction");
                secondGame!.ApplyCalls.Should().Be(0);
                var operations = await second.Current.Api.QueryOperationsAsync(
                    new OperationsQuery(GameId: FixtureGame.GameIdValue, IncludeFinished: true));
                operations.Items.Should().BeEmpty();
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
    public async Task TrustRollbackAfterConcurrentManualReloadRestoresExactOriginalIdentity()
    {
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-trust-interleave-{loads}", new FixtureGame()));
            });
        var original = fixture.Current;
        var originalSnapshot = original.CatalogSnapshot;
        var originalContract = original.ModuleContractVersion;
        var manual = await fixture.Launcher.Generations.ReloadAsync();
        manual.CatalogGeneration.Should().NotBe(originalSnapshot.Generation);
        var forward = await fixture.Launcher.Generations.ReloadForTrustAsync(
            new CatalogReloadRequest("pinned", "permissive"),
            CancellationToken.None);
        forward.TrustMode.Should().Be("pinned");
        fixture.Current.CatalogGeneration.Should().Be(forward.CatalogGeneration);

        using (CatalogReloadScope.Enter(new CatalogReloadRollbackContext(
                   "permissive",
                   "pinned",
                   originalSnapshot.Generation,
                   originalSnapshot.Digest,
                   "permissive",
                   originalContract)))
        {
            var rollback = await fixture.Launcher.Generations.ReloadForTrustAsync(
                new CatalogReloadRequest("permissive", "pinned"),
                CancellationToken.None);
            rollback.CatalogGeneration.Should().Be(originalSnapshot.Generation);
            rollback.CatalogDigest.Should().Be(originalSnapshot.Digest);
            rollback.TrustMode.Should().Be("permissive");
        }

        fixture.Current.CatalogGeneration.Should().Be(originalSnapshot.Generation);
        fixture.Current.CatalogDigest.Should().Be(originalSnapshot.Digest);
        fixture.Current.TrustMode.Should().Be("permissive");
        fixture.Launcher.CurrentTrust.Mode.Should().Be(ModuleTrustMode.Permissive);
        var state = fixture.Launcher.Core.State.Snapshot();
        state.CatalogGeneration.Should().Be(originalSnapshot.Generation);
        state.CatalogDigest.Should().Be(originalSnapshot.Digest);
        ModuleCatalogStore.ForPaths(fixture.Runtime.Paths)
            .TryReadCurrentGeneration(out var diskGeneration).Should().BeTrue();
        diskGeneration.Should().Be(originalSnapshot.Generation);
    }

    [Fact]
    public async Task PostSwapStatePublicationFailureRestoresPointerDiskAndState()
    {
        var loads = 0;
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                loads++;
                return Task.FromResult(LauncherGenerationTestFactory.Pending(
                    launcher, trust, $"gen-post-swap-{loads}", new FixtureGame()));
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
        var inventoryBefore = File.Exists(inventoryPath) ? File.ReadAllBytes(inventoryPath) : null;
        HostGeneration? next = null;
        var statePublishedNext = false;
        fixture.Launcher.Generations.AfterSwapHook = generation =>
        {
            next = generation;
            var state = fixture.Launcher.Core.State.Catalog();
            statePublishedNext = string.Equals(
                    state.Generation,
                    generation.CatalogGeneration,
                    StringComparison.Ordinal)
                && string.Equals(state.Digest, generation.CatalogDigest, StringComparison.Ordinal)
                && string.Equals(state.TrustMode, generation.TrustMode, StringComparison.Ordinal);
            throw new InvalidOperationException("injected post-swap failure");
        };
        try
        {
            var reload = () => fixture.Launcher.Generations.ReloadAsync();
            await reload.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*injected post-swap failure*");
        }
        finally
        {
            fixture.Launcher.Generations.AfterSwapHook = null;
        }

        statePublishedNext.Should().BeTrue(
            "the failure is injected after pointer swap and StateHub catalog publication");
        next.Should().NotBeNull();
        next!.IsDisposed.Should().BeTrue();
        fixture.Current.Should().BeSameAs(oldGeneration);
        oldGeneration.IsRetired.Should().BeFalse();
        oldGeneration.IsDisposed.Should().BeFalse();
        var stateAfter = fixture.Launcher.Core.State.Snapshot();
        stateAfter.CatalogGeneration.Should().Be(oldGeneration.CatalogGeneration);
        stateAfter.CatalogDigest.Should().Be(oldGeneration.CatalogDigest);
        var catalogAfter = ModuleCatalogStore.ForPaths(fixture.Runtime.Paths);
        catalogAfter.TryReadCurrentGeneration(out var diskAfter).Should().BeTrue();
        diskAfter.Should().Be(catalogBefore);
        if (inventoryBefore is not null)
            File.ReadAllBytes(inventoryPath).Should().Equal(inventoryBefore);
        var reloaded = await fixture.Launcher.Generations.ReloadAsync();
        reloaded.Should().NotBeSameAs(oldGeneration);
    }

    [Fact]
    public async Task LauncherHostDaemonBranchUsesRunDaemonCallback()
    {
        var root = Directory.CreateTempSubdirectory("rook-run-daemon-callback-").FullName;
        try
        {
            var invoked = false;
            var options = new LauncherHostOptions
            {
                RunDaemon = (runtime, ct) =>
                {
                    runtime.Paths.ProfileRoot.Should().Be(Path.GetFullPath(root));
                    invoked = true;
                    return Task.FromResult(7);
                },
            };
            var exit = await Launcher.RunAsync(
                ["--profile", root, "--no-color", "daemon", "run"],
                options);
            exit.Should().Be(7);
            invoked.Should().BeTrue();

            var missing = () => Launcher.RunAsync(
                ["--profile", root, "--no-color", "daemon", "run"],
                new LauncherHostOptions());
            await missing.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*RunDaemon*");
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

    private static async Task<LaunchFixture> CreateLaunchWorkflowAsync(string extensionId)
    {
        var root = Path.Combine(Path.GetTempPath(), $"rook-launch-extension-{Guid.NewGuid():N}");
        var executable = TestProcess.Executable(Path.Combine(root, "fixture"), "exit 0");
        var runner = new RecordingLaunch(executable);
        var host = SurfaceFixture.NewHost(
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
            (new PluginId("test.launch"), new HardeningLaunchPlugin(LaunchKind, runner), TrustLevel.Signed));
        await host.BuildAsync();
        var workspace = new KernelWorkspace(Path.Combine(root, "workspace"));
        Directory.CreateDirectory(Path.Combine(workspace.World, "alt"));
        var extensions = new LaunchExtensionRegistry();
        var extension = new TrackingLaunchExtension(extensionId);
        extensions.Add(extension);
        var workflow = new LaunchWorkflow(host, workspace, extensions: extensions);
        return new LaunchFixture(workflow, extension, runner, root);
    }

    private static void TryDeleteDirectory(string path)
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

    private sealed record LaunchFixture(
        LaunchWorkflow Workflow,
        TrackingLaunchExtension Extension,
        RecordingLaunch Runner,
        string Root);

    private sealed class TrackingLaunchExtension(string id) : ILaunchExtension
    {
        public string Id => id;

        public int ExtendCalls { get; private set; }

        public int PrepareCalls { get; private set; }

        public Task<LaunchDescription> ExtendAsync(
            LaunchExtensionContext context,
            LaunchDescription description,
            CancellationToken ct = default)
        {
            ExtendCalls++;
            return Task.FromResult(description with
            {
                Arguments = [.. description.Arguments, "extended"],
            });
        }

        public Task PrepareAsync(
            LaunchExtensionContext context,
            LaunchDescription approved,
            CancellationToken ct = default)
        {
            PrepareCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class HardeningLaunchPlugin(string kind, RecordingLaunch runner) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(kind, [Aspects.Launchable], "Launch hardening test"));
            builder.Export<ILaunchable>(_ => runner);
            builder.Export<IStorageBoundaryProvider>(_ => new HardeningBoundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class HardeningBoundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject,
            CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)],
                []));
    }

    private sealed class RecordingLaunch(string executable) : ILaunchable
    {
        public int Starts { get; private set; }

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) =>
            Task.FromResult(new LaunchDescription(
                executable,
                ["base"],
                subject.Id,
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, SecretRef>(StringComparer.Ordinal),
                ProcessOwnership.Platform,
                null));

        public async Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct)
        {
            Starts++;
            return await starter.StartAsync(
                new ProcessSpec(
                    approved.Executable,
                    approved.Arguments,
                    approved.WorkingArea,
                    approved.Areas,
                    approved.Environment,
                    new Dictionary<string, SecretRef>(approved.Secrets, StringComparer.Ordinal),
                    WaitForExit: true,
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    approved.Ownership),
                ct);
        }
    }

    private sealed class IsolatedGameStatusProvider : IGameStatusProvider
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated game provider ran in-process");
        }
    }

    private sealed class TrustedGameStatusProvider(IGameStatus game) : IGameStatusProvider
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<IGameStatus>>([game]);
        }
    }

    private sealed class SwitchingGameStatusProvider(IGameStatus first, IGameStatus second)
        : IGameStatusProvider
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<IGameStatus>>(
                [Calls == 1 ? first : second]);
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

    private sealed class ProbeRow
    {
        public string Value { get; init; } = string.Empty;
    }

    private sealed class IsolatedModuleMarker : ILauncherModule
    {
        public string Id => "isolated.hardening";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Register(IModuleBuilder builder)
        {
        }
    }

    private sealed class IsolatedAccountDirectory : IAccountDirectory
    {
        public int Calls { get; private set; }

        public Task<Account?> GetAsync(string accountId, CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated account directory ran in-process");
        }

        public Task<Account?> ResolveAsync(string reference, CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated account directory ran in-process");
        }

        public Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated account directory ran in-process");
        }

        public Task<Account?> GetSelectedAsync(
            string consumerId = "default",
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated account directory ran in-process");
        }

        public Task SelectAsync(
            string accountId,
            string consumerId = "default",
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated account directory ran in-process");
        }

        public Task<AccountBinding?> GetBindingAsync(
            string consumerId,
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated account directory ran in-process");
        }

        public Task<IReadOnlyList<AccountBinding>> ListBindingsAsync(
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated account directory ran in-process");
        }
    }

    private sealed class IsolatedSettingsService : ISettingsService
    {
        public int Calls { get; private set; }

        public Task<LauncherSettingsList> ListAsync(CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException("isolated settings service ran in-process");
        }

        public Task<LauncherSettingView> GetAsync(string key, CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException("isolated settings service ran in-process");
        }

        public Task<LauncherSettingView> SetAsync(string key, string value, CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException("isolated settings service ran in-process");
        }
    }

    private sealed class IsolatedTargetRegistry : IGameTargetRegistry
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<GameTarget>> ListAsync(
            string? gameId = null,
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated target registry ran in-process");
        }

        public Task<GameTarget?> FindAsync(
            string gameId,
            string targetId,
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated target registry ran in-process");
        }

        public Task<GameTarget> SelectAsync(
            string gameId,
            string targetId,
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated target registry ran in-process");
        }

        public Task<GameTarget> CreateAsync(
            string gameId,
            GameTargetCreateRequest request,
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated target registry ran in-process");
        }

        public Task DeleteAsync(
            string gameId,
            string targetId,
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated target registry ran in-process");
        }
    }

    private sealed class IsolatedLocalIdentities : ILocalIdentities
    {
        public int Calls { get; private set; }

        public Task<LocalIdentity?> CurrentAsync(CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated local identities ran in-process");
        }

        public Task<LocalIdentity> EnsureAsync(
            string? displayName = null,
            CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated local identities ran in-process");
        }

        public Task<LocalIdentity> RenameAsync(string displayName, CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated local identities ran in-process");
        }
    }

    private sealed class IsolatedDoctorProbe : IDoctorProbe
    {
        public int Calls { get; private set; }

        public string Id => "isolated-probe";

        public DoctorArea Area => DoctorArea.Ecosystem;

        public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("isolated doctor probe ran in-process");
        }
    }
}
