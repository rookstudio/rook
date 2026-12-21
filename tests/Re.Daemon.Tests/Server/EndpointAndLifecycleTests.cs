using System.Globalization;
using System.Net.Sockets;
using FluentAssertions;
using Re.Application;
using Re.Application.Api;
using Re.Application.Operations;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Product.Api;
using ClientLifecycle = Re.Daemon.Client.DaemonLifecycle;

namespace Re.Daemon.Tests.Server;

public sealed class EndpointAndLifecycleTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task Startup_replaces_stale_socket_token_and_pid_files_and_stop_removes_owned_files()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var paths = fixture.EndpointPaths;
        var staleToken = new string('a', 64);
        DaemonEndpointStore.WriteToken(paths.TokenFile!, staleToken);
        DaemonPidFile.Write(paths.PidFile, new DaemonPidRecord(999999, 123, null));
        if (!paths.UsesLoopbackRecord)
        {
            File.WriteAllText(paths.Endpoint, "stale-endpoint");
            File.Exists(paths.Endpoint).Should().BeTrue();
        }

        await fixture.StartServerAsync();
        var token = RawDaemonClient.ReadToken(paths);
        token.Should().NotBe(staleToken);
        token.Should().HaveLength(64);
        var pidRecord = DaemonPidFile.Read(paths.PidFile);
        pidRecord.Should().NotBeNull();
        pidRecord!.Pid.Should().Be(Environment.ProcessId);
        DaemonPidFile.Matches(pidRecord).Should().BeTrue();
        if (!OperatingSystem.IsWindows() && !paths.UsesLoopbackRecord)
        {
            File.GetUnixFileMode(paths.TokenFile!).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.GetUnixFileMode(paths.Endpoint).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.GetUnixFileMode(paths.RuntimeRoot).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await using var client = fixture.CreateClient();
        (await client.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();

        (await client.StopAsync(graceSeconds: 0, cancelActive: false).WaitAsync(Timeout))
            .Should().Be(ClientLifecycle.Stopped);
        (await fixture.ServerTask!.WaitAsync(Timeout)).Should().Be(0);
        File.Exists(paths.Endpoint).Should().BeFalse();
        if (paths.TokenFile is not null)
            File.Exists(paths.TokenFile).Should().BeFalse();
        File.Exists(paths.PidFile).Should().BeFalse();
        File.Exists(paths.LockFile).Should().BeTrue("the lock file identity is never unlinked");

        var stopped = await client.GetStatusAsync().WaitAsync(Timeout);
        stopped.Listening.Should().BeFalse();
        stopped.Snapshot.Should().BeNull();
        stopped.PidAlive.Should().BeFalse();
        (await client.StopAsync(graceSeconds: 0).WaitAsync(Timeout))
            .Should().Be(ClientLifecycle.NotRunning);
    }

    [Fact]
    public async Task Stop_with_cancel_active_cooperatively_cancels_live_operations()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await fixture.Server!.Launcher.Generations.Current.StartOperationAsync<GameTarget>(
            "stop-cancel-op-key",
            "stop-cancel-op-fp",
            "Stop with cancel active",
            "test.stop-cancel",
            async (context, ct) =>
            {
                context.Log("info", "waiting to be cancelled by stop");
                entered.TrySetResult();
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });
        await entered.Task.WaitAsync(Timeout);
        await using var client = fixture.CreateClient();

        (await client.StopAsync(graceSeconds: 5, cancelActive: true).WaitAsync(Timeout))
            .Should().Be(ClientLifecycle.Stopped);
        (await fixture.ServerTask!.WaitAsync(Timeout)).Should().Be(0);
        var store = new StoreOperationStore(await fixture.ComponentStoreAsync());
        var stored = await store.LoadAsync(handle.OperationId);
        stored.Should().NotBeNull();
        stored!.Status.Should().Be(OperationStatus.Canceled);
        File.Exists(fixture.EndpointPaths.Endpoint).Should().BeFalse();
    }

    [Fact]
    public async Task Startup_refuses_a_live_pid_or_endpoint_without_touching_recovery_or_rows()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var paths = fixture.EndpointPaths;
        DaemonPidFile.WriteCurrent(paths.PidFile);

        var componentStore = await fixture.ComponentStoreAsync();
        var typedStore = new StoreOperationStore(componentStore);
        var inFlight = new OperationRecord
        {
            OperationId = "op_inflight_startup_refusal",
            IdempotencyKey = "startup-refusal-key",
            RequestFingerprint = "startup-refusal-fp",
            Kind = "test.inflight",
            Title = "In-flight row that must not be recovered by a losing start",
            ResultContract = OperationResultContracts.For(typeof(GameTarget)),
            Status = OperationStatus.Pending,
            StartedAt = DateTimeOffset.UtcNow,
        };
        await typedStore.StartAsync(inFlight);

        var loaderCalled = 0;
        var server = DaemonProcess.Create(fixture.Runtime, new DaemonProcessOptions
        {
            GenerationLoader = (_, _, _) =>
            {
                Interlocked.Increment(ref loaderCalled);
                throw new InvalidOperationException("The loader must not run on a refused start.");
            },
        });
        var run = server.RunAsync(CancellationToken.None);
        (await server.Ready.WaitAsync(Timeout)).Should().BeFalse();
        (await run.WaitAsync(Timeout)).Should().Be(1);
        loaderCalled.Should().Be(0);
        File.Exists(paths.Endpoint).Should().BeFalse();
        (await typedStore.LoadAsync(inFlight.OperationId))!.Status
            .Should().Be(OperationStatus.Pending);
        DaemonPidFile.Read(paths.PidFile)!.Pid.Should().Be(Environment.ProcessId);
    }

    [Fact]
    public async Task Second_server_against_a_live_daemon_refuses_and_does_not_recover_rows()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var paths = fixture.EndpointPaths;
        var lockProbe = DaemonLockFile.TryAcquire(paths.LockFile, out var lockError);
        lockProbe.Should().BeNull();
        lockError.Should().NotBeNullOrWhiteSpace();

        var componentStore = await fixture.ComponentStoreAsync();
        var typedStore = new StoreOperationStore(componentStore);
        var inFlight = new OperationRecord
        {
            OperationId = "op_inflight_live_second_start",
            IdempotencyKey = "live-second-start-key",
            RequestFingerprint = "live-second-start-fp",
            Kind = "test.inflight",
            Title = "In-flight row with a live daemon",
            ResultContract = OperationResultContracts.For(typeof(GameTarget)),
            Status = OperationStatus.Running,
            StartedAt = DateTimeOffset.UtcNow,
        };
        await typedStore.StartAsync(inFlight);

        var second = DaemonProcess.Create(fixture.Runtime, new DaemonProcessOptions
        {
            ShutdownGrace = TimeSpan.FromSeconds(1),
            SignalGrace = TimeSpan.FromSeconds(1),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        var run = second.RunAsync(CancellationToken.None);
        (await second.Ready.WaitAsync(Timeout)).Should().BeFalse();
        (await run.WaitAsync(Timeout)).Should().Be(1);
        (await typedStore.LoadAsync(inFlight.OperationId))!.Status
            .Should().Be(OperationStatus.Running);

        await using var client = fixture.CreateClient();
        (await client.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Loopback_endpoint_mode_publishes_private_record_and_roundtrips_over_tcp()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var loopbackRoot = Directory.CreateTempSubdirectory("rook-daemon-loopback-").FullName;
        try
        {
            var loopback = new DaemonEndpointPathInfo(
                loopbackRoot,
                Path.Combine(loopbackRoot, "daemon.endpoint"),
                TokenFile: null,
                Path.Combine(loopbackRoot, "daemon.pid"),
                Path.Combine(loopbackRoot, "daemon.endpoint.lock"),
                UsesLoopbackRecord: true);
            await fixture.StartServerAsync(options: new DaemonProcessOptions
            {
                EndpointPathsOverride = loopback,
                ShutdownGrace = TimeSpan.FromSeconds(2),
                SignalGrace = TimeSpan.FromSeconds(2),
                SessionCloseWait = TimeSpan.FromMilliseconds(250),
                ReplyFlushTimeout = TimeSpan.FromSeconds(1),
            });
            fixture.Server!.EndpointPaths.Should().Be(loopback);
            var record = DaemonEndpointStore.ReadEndpoint(loopback.Endpoint);
            record.Should().NotBeNull();
            record!.WireVersion.Should().Be(DaemonWire.WireVersion);
            record.Port.Should().BeGreaterThan(0);
            record.Token.Should().HaveLength(64);
            File.Exists(loopback.PidFile).Should().BeTrue();
            if (!OperatingSystem.IsWindows())
            {
                File.GetUnixFileMode(loopback.Endpoint).Should().Be(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            await using var client = fixture.CreateClient();
            var status = await client.GetStatusAsync().WaitAsync(Timeout);
            status.Running.Should().BeTrue();
            status.Snapshot!.CatalogGeneration.Should().NotBeNullOrWhiteSpace();
            (await client.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();
            await using var raw = await RawDaemonClient.ConnectAsync(loopback).WaitAsync(Timeout);
            raw.Hello.Should().NotBeNull();
            raw.Hello!.DaemonPid.Should().Be(Environment.ProcessId);

            (await client.StopAsync(graceSeconds: 0).WaitAsync(Timeout))
                .Should().Be(ClientLifecycle.Stopped);
            (await fixture.ServerTask!.WaitAsync(Timeout)).Should().Be(0);
            File.Exists(loopback.Endpoint).Should().BeFalse();
            File.Exists(loopback.PidFile).Should().BeFalse();
        }
        finally
        {
            try
            {
                if (Directory.Exists(loopbackRoot))
                    Directory.Delete(loopbackRoot, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task Drain_refuses_new_starts_keeps_queries_alive_and_reload_preserves_drain()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await fixture.Server!.Launcher.Generations.Current.StartOperationAsync<GameTarget>(
            "drain-op-key",
            "drain-op-fp",
            "Drain test operation",
            "test.drain",
            async (context, ct) =>
            {
                context.Log("info", "running during drain");
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });
        await WaitUntilAsync(() =>
            fixture.Server.Launcher.Core.Operations.GetOperationAsync(
                handle.OperationId, CancellationToken.None).GetAwaiter().GetResult() is
            {
                Status: OperationStatus.Pending or OperationStatus.Running,
            }, Timeout);

        var busy = await ClientTestData.CaptureApiExceptionAsync(
            () => client.DrainForUpdateAsync(TimeSpan.Zero).WaitAsync(Timeout));
        busy.Error.Code.Should().Be(ApiErrorCodes.DaemonBusy);
        busy.Error.Details!["activeCount"].Should().Be("1");
        busy.Error.Details!["activeOperationIds"].Should().Contain(handle.OperationId);

        var draining = await client.GetStatusAsync().WaitAsync(Timeout);
        draining.Snapshot!.Draining.Should().BeTrue();
        draining.Snapshot.ActiveOperations.Should().Be(1);
        (await client.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();
        (await client.QueryOperationsAsync(new OperationsQuery()).WaitAsync(Timeout))
            .Items.Should().ContainSingle(item => item.OperationId == handle.OperationId);

        var blocked = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SelectTargetAsync(
                new TargetSelectCommand(
                    ServerFixtureGame.GameIdValue,
                    ServerFixtureGame.TargetIdValue,
                    new ConsentGrant())).WaitAsync(Timeout));
        blocked.Error.Code.Should().Be(ApiErrorCodes.DaemonBusy);

        await client.CancelDrainAsync().WaitAsync(Timeout);
        (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!.Draining.Should().BeFalse();
        release.TrySetResult();
        (await handle.WaitAsync().WaitAsync(Timeout)).Status.Should().Be(OperationStatus.Succeeded);

        (await client.DrainForUpdateAsync(TimeSpan.Zero).WaitAsync(Timeout)).Should().BeTrue();
        var reload = await client.ReloadAsync().WaitAsync(Timeout);
        reload.CatalogGeneration.Should().NotBeNullOrWhiteSpace();
        var afterReload = await client.GetStatusAsync().WaitAsync(Timeout);
        afterReload.Snapshot!.Draining.Should().BeTrue();
        afterReload.Snapshot.CatalogGeneration.Should().Be(reload.CatalogGeneration);
        var stillBlocked = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SelectTargetAsync(
                new TargetSelectCommand(
                    ServerFixtureGame.GameIdValue,
                    ServerFixtureGame.TargetIdValue,
                    new ConsentGrant())).WaitAsync(Timeout));
        stillBlocked.Error.Code.Should().Be(ApiErrorCodes.DaemonBusy);

        await client.CancelDrainAsync().WaitAsync(Timeout);
        var plan = await client.PlanTargetSwitchAsync(
            ServerFixtureGame.GameIdValue, ServerFixtureGame.TargetIdValue).WaitAsync(Timeout);
        var allowed = await client.SelectTargetAsync(
            new TargetSelectCommand(
                ServerFixtureGame.GameIdValue,
                ServerFixtureGame.TargetIdValue,
                new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write])),
            "post-drain-select").WaitAsync(Timeout);
        (await allowed.WaitAsync().WaitAsync(Timeout)).Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Drain_waits_for_operations_owned_by_a_retired_generation_after_reload()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await fixture.Server!.Launcher.Generations.Current.StartOperationAsync<GameTarget>(
            "retired-drain-op-key",
            "retired-drain-op-fp",
            "Retired generation operation",
            "test.drain.retired",
            async (context, ct) =>
            {
                context.Log("info", "running after reload");
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });
        await WaitUntilAsync(
            () => fixture.Server.Launcher.Core.Operations.GetOperationAsync(
                handle.OperationId, CancellationToken.None).GetAwaiter().GetResult() is
            {
                Status: OperationStatus.Pending or OperationStatus.Running,
            },
            Timeout);

        var beforeReload = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        var reload = await client.ReloadAsync().WaitAsync(Timeout);
        reload.CatalogGeneration.Should().NotBe(beforeReload.CatalogGeneration);

        // The operation still belongs to the retired generation, so drain must not report the
        // daemon idle while the process-wide coordinator still has active work.
        var busy = await ClientTestData.CaptureApiExceptionAsync(
            () => client.DrainForUpdateAsync(TimeSpan.Zero).WaitAsync(Timeout));
        busy.Error.Code.Should().Be(ApiErrorCodes.DaemonBusy);
        busy.Error.Details!["activeCount"].Should().Be("1");
        busy.Error.Details!["activeOperationIds"].Should().Contain(handle.OperationId);
        var status = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        status.ActiveOperations.Should().Be(1);

        await client.CancelDrainAsync().WaitAsync(Timeout);
        var drain = client.DrainForUpdateAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(150);
        drain.IsCompleted.Should().BeFalse(
            "the retired-generation operation is still active after reload");
        status = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        status.ActiveOperations.Should().Be(1);

        release.TrySetResult();
        (await handle.WaitAsync().WaitAsync(Timeout)).Status.Should().Be(OperationStatus.Succeeded);
        (await drain.WaitAsync(Timeout)).Should().BeTrue();
        status = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        status.ActiveOperations.Should().Be(0);
    }

    [Fact]
    public async Task Reload_swaps_catalog_publishes_state_event_and_failure_keeps_the_old_generation()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var failNext = 0;
        var loads = 0;
        ModuleTrustPolicy? lastTrust = null;
        async Task<PendingGeneration> Loader(
            LauncherRuntime launcher, ModuleTrustPolicy trust, CancellationToken ct)
        {
            Interlocked.Increment(ref loads);
            lastTrust = trust;
            if (Volatile.Read(ref failNext) != 0)
                throw new InvalidOperationException("simulated reload failure");
            return await ServerFixtureGeneration.CreateAsync(fixture, launcher, trust, ct);
        }
        await fixture.StartServerAsync(loader: Loader);
        await using var client = fixture.CreateClient();
        var before = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;

        Volatile.Write(ref failNext, 1);
        var failed = await ClientTestData.CaptureApiExceptionAsync(
            () => client.ReloadAsync().WaitAsync(Timeout));
        failed.Error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
        var afterFailure = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        afterFailure.CatalogGeneration.Should().Be(before.CatalogGeneration);
        afterFailure.DaemonEpoch.Should().Be(before.DaemonEpoch);
        (await client.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();

        Volatile.Write(ref failNext, 0);
        var cursor = new StateCursor(
            before.StateRevision, before.CatalogGeneration, before.DaemonEpoch);
        using var watchCts = new CancellationTokenSource(Timeout);
        await using var enumerator = client.WatchStateAsync(cursor, ct: watchCts.Token)
            .GetAsyncEnumerator(watchCts.Token);
        var next = enumerator.MoveNextAsync().AsTask();
        await WaitUntilAsync(() => fixture.Server!.ActiveStreams == 1, Timeout);
        var reload = await client.ReloadAsync().WaitAsync(Timeout);
        reload.CatalogGeneration.Should().NotBe(before.CatalogGeneration);
        reload.CatalogDigest.Should().NotBeNullOrWhiteSpace();
        reload.TrustMode.Should().Be(before.TrustMode);
        reload.ModuleContractVersion.Should().Be(
            ModuleContract.Version.ToString(CultureInfo.InvariantCulture));
        reload.ChangedModules.Should().NotBeNull();

        (await next.WaitAsync(Timeout)).Should().BeTrue();
        var catalogEvent = enumerator.Current.Should().BeOfType<CatalogChangedEvent>().Subject;
        catalogEvent.CatalogGeneration.Should().Be(reload.CatalogGeneration);
        catalogEvent.CatalogDigest.Should().Be(reload.CatalogDigest);
        watchCts.Cancel();

        var afterReload = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        afterReload.CatalogGeneration.Should().Be(reload.CatalogGeneration);
        var freshClient = fixture.CreateClient();
        var hello = (await freshClient.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        hello.CatalogGeneration.Should().Be(reload.CatalogGeneration);

        var trustUpdated = await client.SetSettingAsync(
                ProductSettingKeys.TrustMode, "pinned", WriteGrant)
            .WaitAsync(Timeout);
        trustUpdated.Value.Should().Be("pinned");
        lastTrust.Should().NotBeNull();
        lastTrust!.Mode.Should().Be(ModuleTrustMode.Pinned);
        var pinned = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        pinned.TrustMode.Should().Be("pinned");
    }

    [Fact]
    public async Task Scheduler_runs_one_due_scheduled_update_and_does_not_duplicate_across_restart()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var options = new DaemonProcessOptions
        {
            ExternalRevision = static () => 0,
            SchedulerInitialDelay = TimeSpan.FromMilliseconds(50),
            SchedulerPollInterval = TimeSpan.FromMilliseconds(100),
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        };
        await fixture.StartServerAsync(options: options);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applyRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Game.ApplyEntered = entered;
        fixture.Game.ApplyRelease = applyRelease;
        await using var client = fixture.CreateClient();

        var policy = await client.SetContentUpdatePolicyAsync(new ContentUpdatePolicyCommand(
            ServerFixtureGame.GameIdValue,
            new ContentUpdatePolicy(ContentUpdateModes.HighPriority),
            WriteGrant)).WaitAsync(Timeout);
        policy.Mode.Should().Be(ContentUpdateModes.HighPriority);
        await entered.Task.WaitAsync(Timeout);

        OperationSummary? scheduled = null;
        await WaitUntilAsync(
            () =>
            {
                var page = client.QueryOperationsAsync(
                    new OperationsQuery(
                        GameId: ServerFixtureGame.GameIdValue, IncludeFinished: true))
                    .WaitAsync(Timeout).GetAwaiter().GetResult();
                scheduled = page.Items.FirstOrDefault(item =>
                    item.Kind == DaemonOperationScheduler.OperationKind);
                return scheduled is not null;
            },
            Timeout);
        scheduled!.IdempotencyKey.Should().StartWith("scheduled.content-update:");

        using var watchCts = new CancellationTokenSource(Timeout);
        var events = new List<OperationEvent>();
        var watch = Task.Run(async () =>
        {
            await foreach (var evt in client.WatchOperationAsync(
                               scheduled.OperationId, 0, watchCts.Token))
            {
                events.Add(evt);
            }
        });
        await Task.Delay(50);
        var cancel = await client.CancelOperationAsync(scheduled.OperationId).WaitAsync(Timeout);
        cancel.Accepted.Should().BeTrue();
        await watch.WaitAsync(Timeout);
        events.OfType<OperationFinishedEvent>().Should().ContainSingle()
            .Which.Status.Should().Be(OperationStatus.Canceled);

        (await fixture.StopServerAsync(graceSeconds: 0, cancelActive: true)).Should().Be(0);
        await fixture.StartServerAsync(options: options);
        await using var restarted = fixture.CreateClient();
        await Task.Delay(400);
        var after = await restarted.QueryOperationsAsync(
            new OperationsQuery(GameId: ServerFixtureGame.GameIdValue, IncludeFinished: true))
            .WaitAsync(Timeout);
        after.Items.Where(item => item.Kind == DaemonOperationScheduler.OperationKind)
            .Should().ContainSingle()
            .Which.OperationId.Should().Be(scheduled.OperationId);
    }

    [Fact]
    public async Task Stop_stops_scheduler_before_waiting_for_active_operations()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var options = new DaemonProcessOptions
        {
            ExternalRevision = static () => 0,
            SchedulerInitialDelay = TimeSpan.FromMilliseconds(50),
            SchedulerPollInterval = TimeSpan.FromMilliseconds(50),
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        };
        var inspectEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var inspectRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Game.InspectEntered = inspectEntered;
        fixture.Game.InspectRelease = inspectRelease;
        await fixture.StartServerAsync(options: options);
        await inspectEntered.Task.WaitAsync(Timeout);
        await using var client = fixture.CreateClient();

        var manualRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var manual = await fixture.Server!.Launcher.Generations.Current
            .StartOperationAsync<GameTarget>(
                "shutdown-scheduler-op-key",
                "shutdown-scheduler-op-fp",
                "Hold shutdown grace open",
                "test.shutdown.scheduler",
                async (_, ct) =>
                {
                    await manualRelease.Task.WaitAsync(ct).ConfigureAwait(false);
                    return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
                });
        await WaitUntilAsync(
            () => fixture.Server.Launcher.Core.Operations.GetOperationAsync(
                manual.OperationId, CancellationToken.None).GetAwaiter().GetResult() is
            {
                Status: OperationStatus.Pending or OperationStatus.Running,
            },
            Timeout);
        var policy = await client.SetContentUpdatePolicyAsync(new ContentUpdatePolicyCommand(
            ServerFixtureGame.GameIdValue,
            new ContentUpdatePolicy(ContentUpdateModes.HighPriority),
            WriteGrant)).WaitAsync(Timeout);
        policy.Mode.Should().Be(ContentUpdateModes.HighPriority);

        var stop = fixture.StopServerAsync(graceSeconds: 2, cancelActive: false);
        // Let ShutdownAsync enter its accept-stop/scheduling-stop phase while the manual
        // operation keeps the active-operation wait open, then release the scheduler's blocked
        // inspect call. A still-live scheduler would start a due scheduled update during grace.
        await Task.Delay(100);
        inspectRelease.TrySetResult();
        await Task.Delay(300);

        var operations = await fixture.Server.Launcher.Core.Operations.QueryOperationsAsync(
            new OperationsQuery(IncludeFinished: true)).WaitAsync(Timeout);
        operations.Items.Should().NotContain(
            item => item.Kind == DaemonOperationScheduler.OperationKind,
            "the scheduler must be stopped before shutdown waits for active operations");

        manualRelease.TrySetResult();
        (await manual.WaitAsync().WaitAsync(Timeout)).Status.Should().Be(OperationStatus.Succeeded);
        (await stop.WaitAsync(Timeout)).Should().Be(0);
    }

    [Fact]
    public async Task External_cancellation_ends_streams_and_errors_inflight_calls_bounded()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        await fixture.StartServerAsync(
            options: new DaemonProcessOptions
            {
                ShutdownGrace = TimeSpan.FromSeconds(2),
                SignalGrace = TimeSpan.FromSeconds(1),
                SessionCloseWait = TimeSpan.FromMilliseconds(250),
                ReplyFlushTimeout = TimeSpan.FromSeconds(1),
            },
            ct: cancellation.Token);
        var inspectRelease = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var inspectEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Game.InspectRelease = inspectRelease;
        fixture.Game.InspectEntered = inspectEntered;
        await using var rawStream = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        var status = (StatusReply)await rawStream.CallAsync(1000, new StatusCall());
        var snapshot = status.Status;
        var streamOpened = (StreamOpenedReply)await rawStream.CallAsync(
                1,
                new WatchStateCall(
                    new StateCursor(
                        snapshot.StateRevision, snapshot.CatalogGeneration, snapshot.DaemonEpoch),
                    null))
            .WaitAsync(Timeout);

        await using var rawCall = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        await rawCall.WriteFrameAsync(
            DaemonFrameKind.Call, 77, new GetGameCall(ServerFixtureGame.GameIdValue));
        await inspectEntered.Task.WaitAsync(Timeout);

        cancellation.Cancel();
        var streamHeader = await rawStream.ReadHeaderAsync().WaitAsync(Timeout);
        streamHeader.Should().NotBeNull();
        streamHeader!.Value.Kind.Should().Be(DaemonFrameKind.StreamControl);
        streamHeader.Value.CorrelationId.Should().Be(streamOpened.StreamId);
        (await rawStream.ReadStreamControlAsync(streamHeader.Value)).Should()
            .BeOfType<StreamEnd>();

        var callHeader = await rawCall.ReadHeaderAsync().WaitAsync(Timeout);
        callHeader.Should().NotBeNull();
        callHeader!.Value.Kind.Should().Be(DaemonFrameKind.Error);
        callHeader.Value.CorrelationId.Should().Be(77);
        var callError = await rawCall.ReadErrorAsync(callHeader.Value);
        callError.Code.Should().Be(DaemonErrorCodes.ShuttingDown);

        (await fixture.ServerTask!.WaitAsync(Timeout)).Should().Be(0);
        File.Exists(fixture.EndpointPaths.Endpoint).Should().BeFalse();
    }

    [Fact]
    public async Task Live_external_listener_on_the_endpoint_is_probed_and_refused_without_recovery()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var paths = fixture.EndpointPaths;
        var componentStore = await fixture.ComponentStoreAsync();
        var store = new StoreOperationStore(componentStore);
        var record = new OperationRecord
        {
            OperationId = "op_probe_refusal",
            IdempotencyKey = "probe-refusal-key",
            RequestFingerprint = "probe-refusal-fp",
            Kind = "test.inflight",
            Title = "Row left alone by a refused probe start",
            ResultContract = OperationResultContracts.For(typeof(GameTarget)),
            Status = OperationStatus.Pending,
            StartedAt = DateTimeOffset.UtcNow,
        };
        await store.StartAsync(record);

        Socket? listener = null;
        System.Net.Sockets.TcpListener? tcp = null;
        try
        {
            if (paths.UsesLoopbackRecord)
            {
                tcp = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                tcp.Start();
                var port = ((System.Net.IPEndPoint)tcp.LocalEndpoint).Port;
                DaemonEndpointStore.WriteEndpoint(
                    paths.Endpoint,
                    new DaemonEndpointRecord(port, new string('e', 64), DaemonWire.WireVersion));
            }
            else
            {
                if (File.Exists(paths.Endpoint))
                    File.Delete(paths.Endpoint);
                if (!OperatingSystem.IsWindows())
                    Directory.CreateDirectory(
                        paths.RuntimeRoot,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                listener = new Socket(
                    AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                listener.Bind(new UnixDomainSocketEndPoint(paths.Endpoint));
                listener.Listen(4);
            }

            var loaderCalled = 0;
            var server = DaemonProcess.Create(fixture.Runtime, new DaemonProcessOptions
            {
                GenerationLoader = (_, _, _) =>
                {
                    Interlocked.Increment(ref loaderCalled);
                    throw new InvalidOperationException("The loader must not run after probe refusal.");
                },
            });
            var run = server.RunAsync(CancellationToken.None);
            (await server.Ready.WaitAsync(Timeout)).Should().BeFalse();
            (await run.WaitAsync(Timeout)).Should().Be(1);
            if (paths.UsesLoopbackRecord)
            {
                loaderCalled.Should().BeGreaterThan(0,
                    "an unauthenticated loopback listener must not be mistaken for the real daemon");
            }
            else
            {
                loaderCalled.Should().Be(0,
                    "a tokenless legacy Unix socket keeps the conservative probe refusal");
            }
            (await store.LoadAsync(record.OperationId))!.Status
                .Should().Be(OperationStatus.Pending);
        }
        finally
        {
            listener?.Dispose();
            tcp?.Stop();
            if (!paths.UsesLoopbackRecord)
            {
                try
                {
                    if (File.Exists(paths.Endpoint))
                        File.Delete(paths.Endpoint);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    [Fact]
    public async Task Trust_reload_failure_rolls_back_the_setting_and_keeps_the_old_trust_mode()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var failNext = 0;
        ModuleTrustPolicy? lastTrust = null;
        async Task<PendingGeneration> Loader(
            LauncherRuntime launcher, ModuleTrustPolicy trust, CancellationToken ct)
        {
            lastTrust = trust;
            if (Volatile.Read(ref failNext) != 0)
                throw new InvalidOperationException("simulated trust reload failure");
            return await ServerFixtureGeneration.CreateAsync(fixture, launcher, trust, ct);
        }
        await fixture.StartServerAsync(loader: Loader);
        await using var client = fixture.CreateClient();
        var before = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        before.TrustMode.Should().Be("permissive");

        Volatile.Write(ref failNext, 1);
        var failure = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SetSettingAsync(ProductSettingKeys.TrustMode, "pinned", WriteGrant)
                .WaitAsync(Timeout));
        failure.Error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
        var afterFailure = (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!;
        afterFailure.TrustMode.Should().Be("permissive");
        afterFailure.CatalogGeneration.Should().Be(before.CatalogGeneration);
        (await client.GetSettingAsync(ProductSettingKeys.TrustMode).WaitAsync(Timeout))
            .Value.Should().Be("permissive");

        Volatile.Write(ref failNext, 0);
        var updated = await client.SetSettingAsync(
                ProductSettingKeys.TrustMode, "pinned", WriteGrant)
            .WaitAsync(Timeout);
        updated.Value.Should().Be("pinned");
        lastTrust.Should().NotBeNull();
        lastTrust!.Mode.Should().Be(ModuleTrustMode.Pinned);
        (await client.GetStatusAsync().WaitAsync(Timeout)).Snapshot!.TrustMode.Should()
            .Be("pinned");
    }

    [Fact]
    public async Task Listener_retries_transient_accept_failures_until_cancelled_or_disposed()
    {
        var root = Directory.CreateTempSubdirectory("rook-daemon-listener-fault-").FullName;
        var paths = new DaemonEndpointPathInfo(
            root,
            Path.Combine(root, "daemon.endpoint"),
            null,
            Path.Combine(root, "daemon.pid"),
            Path.Combine(root, "daemon.lock"),
            UsesLoopbackRecord: true);
        var (listener, error) = DaemonEndpointListener.Bind(paths);
        error.Should().BeNull();
        listener.Should().NotBeNull();
        try
        {
            var attempts = 0;
            listener!.AcceptFault = _ =>
            {
                if (Interlocked.Increment(ref attempts) <= 2)
                    throw new SocketException((int)SocketError.Interrupted);
                return Task.CompletedTask;
            };
            using var cts = new CancellationTokenSource(Timeout);
            var accept = listener.AcceptAsync(cts.Token);
            await WaitUntilAsync(() => Volatile.Read(ref attempts) >= 1, TimeSpan.FromSeconds(5));
            using var socket = new Socket(
                AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(
                new System.Net.IPEndPoint(
                    System.Net.IPAddress.Loopback, listener.Port!.Value),
                cts.Token);
            var accepted = await accept.WaitAsync(Timeout);
            accepted.Should().NotBeNull(
                "a transient SocketException must not permanently kill the accept loop");
            attempts.Should().BeGreaterThanOrEqualTo(3);
            accepted!.Dispose();

            using var cancelCts = new CancellationTokenSource();
            var cancelled = listener.AcceptAsync(cancelCts.Token);
            cancelCts.Cancel();
            (await cancelled.WaitAsync(Timeout)).Should().BeNull(
                "cancellation is a terminal stop condition");

            var disposed = listener.AcceptAsync(CancellationToken.None);
            await Task.Delay(50);
            listener.Dispose();
            (await disposed.WaitAsync(Timeout)).Should().BeNull(
                "disposal is a terminal stop condition");
        }
        finally
        {
            listener?.Dispose();
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The condition was not reached in time.");
            await Task.Delay(10);
        }
    }
}
