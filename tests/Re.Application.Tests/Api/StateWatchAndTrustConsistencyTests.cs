using FluentAssertions;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class StateWatchAndTrustConsistencyTests
{
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    private static ApplicationApiDependencies Deps(Action<ApplicationApiDependencies>? configure = null)
    {
        var registry = new GameStatusRegistry();
        registry.Add(new ApiFakeGame(ApiFixtures.Status()));
        var deps = new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Settings = new ApiFakeSettings(),
            LocalIdentities = new ApiFakeLocalIdentities(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        };
        configure?.Invoke(deps);
        return deps;
    }

    private static ApplicationRuntime Runtime(Action<ApplicationApiDependencies>? configure = null) =>
        ApplicationRuntime.Create(Deps(configure));

    [Fact]
    public async Task Idle_state_watcher_observes_external_revision_change_and_cancels_cleanly()
    {
        long durableRevision = 1;
        var hub = new StateHub(
            "gen-1",
            "digest-1",
            "permissive",
            "4",
            new FixedTimeProvider(ApiFixtures.Start),
            daemonEpoch: "epoch-idle",
            externalRevision: () => Volatile.Read(ref durableRevision),
            externalProbeInterval: TimeSpan.FromMilliseconds(20));
        var initial = hub.Snapshot();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var watcher = hub
            .WatchAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);

        var warmup = hub.PublishDomain("warmup");
        (await watcher.MoveNextAsync()).Should().BeTrue();
        watcher.Current.Should().BeOfType<DomainChangedEvent>()
            .Which.Revision.Should().Be(warmup.Revision);

        var pending = watcher.MoveNextAsync().AsTask();
        await Task.Delay(60);
        pending.IsCompleted.Should().BeFalse(
            "no event or external revision change happened while the watcher is idle");

        Volatile.Write(ref durableRevision, 2);
        (await pending.WaitAsync(TimeSpan.FromSeconds(3))).Should().BeTrue();
        var resync = watcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        resync.Reason.Should().Be(StateResyncReasons.ExternalWrite);
        resync.Revision.Should().Be(warmup.Revision + 1);
        resync.CatalogGeneration.Should().Be("gen-1");
        resync.DaemonEpoch.Should().Be("epoch-idle");

        var idleAgain = watcher.MoveNextAsync().AsTask();
        await Task.Delay(30);
        idleAgain.IsCompleted.Should().BeFalse();
        cts.Cancel();
        var cancel = async () => await idleAgain;
        await cancel.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Runtime_state_watcher_observes_idle_external_write_without_snapshot()
    {
        long durableRevision = 1;
        var runtime = Runtime(deps =>
        {
            deps.ExternalStateRevision = () => Volatile.Read(ref durableRevision);
            deps.ExternalStatePollInterval = TimeSpan.FromMilliseconds(20);
        });
        var initial = runtime.State.Snapshot();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var watcher = runtime.Api
            .WatchStateAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);

        var pending = watcher.MoveNextAsync().AsTask();
        await Task.Delay(40);
        pending.IsCompleted.Should().BeFalse();
        Volatile.Write(ref durableRevision, 2);
        (await pending.WaitAsync(TimeSpan.FromSeconds(3))).Should().BeTrue();
        var resync = watcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        resync.Reason.Should().Be(StateResyncReasons.ExternalWrite);
        resync.Revision.Should().Be(1);
    }

    [Fact]
    public async Task Probe_exception_fails_closed_reports_error_and_watcher_keeps_tailing()
    {
        long durableRevision = 1;
        var failProbe = 0;
        var errors = new List<Exception>();
        var hub = new StateHub(
            "gen-1",
            "digest-1",
            "permissive",
            "4",
            new FixedTimeProvider(ApiFixtures.Start),
            daemonEpoch: "epoch-probe",
            externalRevision: () =>
            {
                if (Volatile.Read(ref failProbe) == 1)
                    throw new InvalidOperationException("probe failed password=probe-secret");
                return Volatile.Read(ref durableRevision);
            },
            externalProbeInterval: TimeSpan.FromMilliseconds(20),
            externalProbeError: exception =>
            {
                lock (errors)
                    errors.Add(exception);
            });
        var initial = hub.Snapshot();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var watcher = hub
            .WatchAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator(cts.Token);

        var warmup = hub.PublishDomain("warmup");
        (await watcher.MoveNextAsync()).Should().BeTrue();
        watcher.Current.Should().BeOfType<DomainChangedEvent>();

        var pending = watcher.MoveNextAsync().AsTask();
        await Task.Delay(30);
        Volatile.Write(ref failProbe, 1);
        (await pending.WaitAsync(TimeSpan.FromSeconds(3))).Should().BeTrue();
        var faultResync = watcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        faultResync.Reason.Should().Be(StateResyncReasons.ExternalWrite);
        faultResync.Revision.Should().Be(warmup.Revision + 1);
        Exception[] observedErrors;
        lock (errors)
            observedErrors = errors.ToArray();
        observedErrors.Should().ContainSingle()
            .Which.Message.Should().Contain("probe failed");

        var stillIdle = watcher.MoveNextAsync().AsTask();
        await Task.Delay(60);
        stillIdle.IsCompleted.Should().BeFalse(
            "a continuing probe fault does not spam resyncs or kill the watcher");

        Volatile.Write(ref failProbe, 0);
        Volatile.Write(ref durableRevision, 2);
        (await stillIdle.WaitAsync(TimeSpan.FromSeconds(3))).Should().BeTrue();
        var recovered = watcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        recovered.Reason.Should().Be(StateResyncReasons.ExternalWrite);
        recovered.Revision.Should().Be(faultResync.Revision + 1);

        var live = hub.PublishDomain("live");
        (await watcher.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3))).Should().BeTrue();
        var domain = watcher.Current.Should().BeOfType<DomainChangedEvent>().Subject;
        domain.Domain.Should().Be("live");
        domain.Revision.Should().Be(live.Revision);
    }

    [Fact]
    public async Task Concurrent_trust_changes_serialize_stored_value_reloads_and_publication()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<CatalogReloadRequest>();
        var settings = new ApiFakeSettings();
        var runtime = Runtime(deps =>
        {
            deps.Settings = settings;
            deps.ReloadCatalog = async (request, ct) =>
            {
                lock (requests)
                    requests.Add(request);
                if (request.TrustMode == "pinned" && request.PreviousTrustMode == "permissive")
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                return request.TrustMode == "pinned"
                    ? new CatalogReloadResult("gen-pinned", "digest-pinned", "pinned", "4")
                    : new CatalogReloadResult("gen-permissive", "digest-permissive", "permissive", "4");
            };
        });

        var first = runtime.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = runtime.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "permissive", WriteGrant);
        await Task.Delay(50);
        second.IsCompleted.Should().BeFalse("trust mutations share one serialization gate");
        releaseFirst.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        CatalogReloadRequest[] observed;
        lock (requests)
            observed = requests.ToArray();
        observed.Should().Equal(
            new CatalogReloadRequest("pinned", "permissive"),
            new CatalogReloadRequest("permissive", "pinned"));
        (await runtime.Api.GetSettingAsync(ProductSettingKeys.TrustMode)).Value
            .Should().Be("permissive");
        var snapshot = runtime.State.Snapshot();
        snapshot.CatalogGeneration.Should().Be("gen-permissive");
        snapshot.CatalogDigest.Should().Be("digest-permissive");
        runtime.State.Catalog().TrustMode.Should().Be("permissive");
    }

    [Fact]
    public async Task Cancellation_after_host_generation_swap_rolls_back_setting_and_identity()
    {
        var hostGeneration = "gen-1";
        var hostTrust = "permissive";
        var requests = new List<(CatalogReloadRequest Request, bool Cancelled)>();
        using var cts = new CancellationTokenSource();
        var settings = new ApiFakeSettings();
        var runtime = Runtime(deps =>
        {
            deps.Settings = settings;
            deps.ReloadCatalog = async (request, ct) =>
            {
                lock (requests)
                    requests.Add((request, ct.IsCancellationRequested));
                if (request.TrustMode == "pinned")
                {
                    hostGeneration = "gen-pinned";
                    hostTrust = "pinned";
                    cts.Cancel();
                    ct.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("unreachable");
                }
                hostGeneration = "gen-1";
                hostTrust = "permissive";
                await Task.CompletedTask.ConfigureAwait(false);
                return new CatalogReloadResult("gen-1", "digest-1", "permissive", "4");
            };
        });
        var initial = runtime.State.Snapshot();

        var action = () => runtime.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant, cts.Token);
        await action.Should().ThrowAsync<OperationCanceledException>();

        hostGeneration.Should().Be("gen-1");
        hostTrust.Should().Be("permissive");
        (await runtime.Api.GetSettingAsync(ProductSettingKeys.TrustMode)).Value
            .Should().Be("permissive");
        var after = runtime.State.Snapshot();
        after.CatalogGeneration.Should().Be("gen-1");
        after.CatalogDigest.Should().Be("digest-1");
        runtime.State.Catalog().TrustMode.Should().Be("permissive");
        after.Revision.Should().Be(initial.Revision);
        (await runtime.Api.GetSettingsAsync()).CatalogGeneration.Should().Be("gen-1");
        lock (requests)
        {
            requests.Should().HaveCount(2);
            requests[0].Request.Should().Be(new CatalogReloadRequest("pinned", "permissive"));
            requests[1].Request.Should().Be(new CatalogReloadRequest("permissive", "pinned"));
            requests[1].Cancelled.Should().BeFalse("rollback reload must not inherit cancellation");
        }
    }

    [Fact]
    public async Task Cancellation_observed_after_successful_reload_rolls_back_before_publication()
    {
        var hostGeneration = "gen-1";
        var hostTrust = "permissive";
        using var cts = new CancellationTokenSource();
        var requests = new List<CatalogReloadRequest>();
        var settings = new ApiFakeSettings();
        var runtime = Runtime(deps =>
        {
            deps.Settings = settings;
            deps.ReloadCatalog = async (request, ct) =>
            {
                lock (requests)
                    requests.Add(request);
                if (request.TrustMode == "pinned")
                {
                    hostGeneration = "gen-pinned";
                    hostTrust = "pinned";
                    cts.Cancel();
                    await Task.CompletedTask.ConfigureAwait(false);
                    return new CatalogReloadResult("gen-pinned", "digest-pinned", "pinned", "4");
                }
                hostGeneration = "gen-1";
                hostTrust = "permissive";
                await Task.CompletedTask.ConfigureAwait(false);
                return new CatalogReloadResult("gen-1", "digest-1", "permissive", "4");
            };
        });
        var initial = runtime.State.Snapshot();

        var action = () => runtime.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant, cts.Token);
        await action.Should().ThrowAsync<OperationCanceledException>();

        hostGeneration.Should().Be("gen-1");
        hostTrust.Should().Be("permissive");
        (await runtime.Api.GetSettingAsync(ProductSettingKeys.TrustMode)).Value
            .Should().Be("permissive");
        runtime.State.Snapshot().CatalogGeneration.Should().Be("gen-1");
        runtime.State.Snapshot().Revision.Should().Be(initial.Revision);
        CatalogReloadRequest[] observed;
        lock (requests)
            observed = requests.ToArray();
        observed.Should().Equal(
            new CatalogReloadRequest("pinned", "permissive"),
            new CatalogReloadRequest("permissive", "pinned"));
    }

    [Fact]
    public async Task Rollback_reload_failure_is_reported_and_does_not_advertise_new_catalog()
    {
        var settings = new ApiFakeSettings();
        var runtime = Runtime(deps =>
        {
            deps.Settings = settings;
            deps.ReloadCatalog = (request, ct) => throw new InvalidOperationException(
                request.TrustMode == "pinned"
                    ? "reload failed password=reload-secret"
                    : "rollback failed password=rollback-secret");
        });
        var initial = runtime.State.Snapshot();

        var action = () => runtime.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        var error = (await action.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
        error.Details!["rollbackFailed"].Should().Be("true");
        error.Details["reason"].Should().NotContain("reload-secret");
        error.Details["rollbackReason"].Should().NotContain("rollback-secret");
        (await runtime.Api.GetSettingAsync(ProductSettingKeys.TrustMode)).Value
            .Should().Be("permissive");
        runtime.State.Snapshot().Should().Be(initial,
            "a failed reload/rollback must not publish an unloaded catalog identity");
    }

    [Fact]
    public async Task Setting_restore_failure_is_reported_as_a_rollback_failure()
    {
        var settings = new RestoreFailingSettings();
        var runtime = Runtime(deps =>
        {
            deps.Settings = settings;
            deps.ReloadCatalog = (_, _) =>
                throw new InvalidOperationException("reload failed password=reload-secret");
        });
        var initial = runtime.State.Snapshot();

        var action = () => runtime.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        var error = (await action.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
        error.Details!["rollbackFailed"].Should().Be("true");
        error.Details["rollbackReason"].Should().NotContain("restore-secret");
        error.Details["reason"].Should().NotContain("reload-secret");
        runtime.State.Snapshot().Should().Be(initial);
        settings.Values[ProductSettingKeys.TrustMode].Should().Be("pinned",
            "the restore failure is reported rather than hidden");
    }

    [Fact]
    public async Task Host_runtime_without_reload_handler_refuses_synthetic_catalog()
    {
        var settings = new ApiFakeSettings();
        var runtime = Runtime(deps =>
        {
            deps.Settings = settings;
            deps.RequireCatalogReload = true;
        });
        var initial = runtime.State.Snapshot();
        var action = () => runtime.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        var error = (await action.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
        error.Message.Should().Contain("rolled back");
        (await runtime.Api.GetSettingAsync(ProductSettingKeys.TrustMode)).Value
            .Should().Be("permissive");
        runtime.State.Snapshot().Should().Be(initial);
    }

    private sealed class RestoreFailingSettings : ISettingsService
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Task<LauncherSettingsList> ListAsync(CancellationToken ct) =>
            Task.FromResult(new LauncherSettingsList([]));

        public Task<LauncherSettingView> GetAsync(string key, CancellationToken ct) =>
            Task.FromResult(new LauncherSettingView(
                key,
                Values.GetValueOrDefault(key) ?? "permissive",
                Values.ContainsKey(key) ? "store" : "default",
                "permissive",
                "desc",
                ["permissive", "pinned"]));

        public Task<LauncherSettingView> SetAsync(string key, string value, CancellationToken ct)
        {
            if (value == "permissive" && Values.TryGetValue(key, out var existing) && existing == "pinned")
                throw new InvalidOperationException("restore failed password=restore-secret");
            Values[key] = value;
            return GetAsync(key, ct);
        }
    }
}
