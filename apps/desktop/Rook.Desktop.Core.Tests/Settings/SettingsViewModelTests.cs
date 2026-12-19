using FluentAssertions;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Settings;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Settings;

public sealed class SettingsViewModelTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private static SettingView Setting(string key, string value, string source = "default") =>
        new(key, value, source, "default", "description for " + key, [], "string");

    private static SettingsSnapshot Snapshot(StateStamp stamp, params SettingView[] settings) =>
        new(settings, stamp.CatalogGeneration, stamp.Revision)
        {
            DaemonEpoch = stamp.DaemonEpoch,
        };

    private static LocalIdentity Identity(string name) =>
        new("local-1", name, At, At.AddMinutes(1));

    [Fact]
    public async Task Ensure_loads_snapshot_and_identity_and_refresh_updates_values_and_metadata()
    {
        var stamp = new StateStamp("gen-1", 3, "epoch-1");
        var settingsCalls = 0;
        var identityCalls = 0;
        var singleSettingCalls = new List<string>();
        var version = 1;
        var api = new ScriptedApplicationApi
        {
            GetSettings = _ =>
            {
                Interlocked.Increment(ref settingsCalls);
                return Task.FromResult(version == 1
                    ? Snapshot(
                        stamp,
                        Setting("theme", "dark"),
                        Setting("locale", "en"))
                    : Snapshot(
                        stamp with { Revision = 4 },
                        Setting("theme", "light"),
                        Setting("locale", "de")));
            },
            GetLocalIdentity = _ =>
            {
                Interlocked.Increment(ref identityCalls);
                return Task.FromResult<LocalIdentity?>(Identity(version == 1 ? "Player One" : "Player Two"));
            },
            GetSetting = (key, _) =>
            {
                singleSettingCalls.Add(key);
                return Task.FromResult(Setting(key, "contrast", "user"));
            },
        };
        using var vm = new SettingsViewModel(api);
        var changes = 0;
        vm.Changed += () => changes++;

        vm.HasLoaded.Should().BeFalse();
        vm.Snapshot.Should().BeNull();
        vm.Identity.Should().BeNull();
        vm.Settings.Should().BeEmpty();
        vm.IsEmpty.Should().BeFalse();

        await vm.EnsureLoadedAsync();

        vm.HasLoaded.Should().BeTrue();
        vm.IsLoading.Should().BeFalse();
        vm.IsRefreshing.Should().BeFalse();
        vm.Error.Should().BeNull();
        vm.Snapshot!.CatalogGeneration.Should().Be("gen-1");
        vm.CatalogGeneration.Should().Be("gen-1");
        vm.StateRevision.Should().Be(3);
        vm.DaemonEpoch.Should().Be("epoch-1");
        vm.Identity.Should().Be(Identity("Player One"));
        vm.Settings.Select(setting => setting.Key).Should().Equal("theme", "locale");
        vm.FindSetting("theme")!.Value.Should().Be("dark");
        vm.FindSetting("missing").Should().BeNull();
        vm.IsEmpty.Should().BeFalse();
        changes.Should().BeGreaterThan(0);
        settingsCalls.Should().Be(1);
        identityCalls.Should().Be(1);

        await vm.EnsureLoadedAsync();
        settingsCalls.Should().Be(1, "an already loaded pair must not be re-read by Ensure");

        version = 2;
        await vm.RefreshAsync();

        vm.StateRevision.Should().Be(4);
        vm.Identity!.DisplayName.Should().Be("Player Two");
        vm.FindSetting("theme")!.Value.Should().Be("light");
        vm.FindSetting("locale")!.Value.Should().Be("de");
        settingsCalls.Should().Be(2);
        identityCalls.Should().Be(2);

        var single = await vm.RefreshSettingAsync("theme");

        single.Should().BeSameAs(vm.FindSetting("theme"));
        single!.Value.Should().Be("contrast");
        single.Source.Should().Be("user");
        vm.Settings.Select(setting => setting.Key).Should().Equal("theme", "locale");
        vm.Settings.Single(setting => setting.Key == "theme").Value.Should().Be("contrast");
        vm.Identity!.DisplayName.Should().Be("Player Two");
        singleSettingCalls.Should().Equal("theme");
        vm.Error.Should().BeNull();
    }

    [Fact]
    public async Task Failures_present_error_preserve_last_committed_pair_and_retry_on_ensure()
    {
        var stamp = new StateStamp("gen-1", 1, "epoch-1");
        var fail = true;
        var calls = 0;
        var api = new ScriptedApplicationApi
        {
            GetSettings = _ =>
            {
                var call = Interlocked.Increment(ref calls);
                if (fail)
                {
                    throw new ApiException(new ApiError(
                        "settings.unavailable",
                        "settings refused password=hunter2"));
                }
                return Task.FromResult(Snapshot(stamp with { Revision = call }, Setting("theme", "dark")));
            },
            GetLocalIdentity = _ => Task.FromResult<LocalIdentity?>(Identity("Player")),
        };
        using var vm = new SettingsViewModel(api);

        await vm.EnsureLoadedAsync();
        vm.Error.Should().NotBeNull();
        vm.Error!.Code.Should().Be("settings.unavailable");
        vm.Error.Message.Should().NotContain("hunter2");
        vm.HasLoaded.Should().BeFalse();
        vm.IsLoading.Should().BeFalse();
        vm.Snapshot.Should().BeNull();
        vm.Identity.Should().BeNull();
        calls.Should().Be(1);

        fail = false;
        await vm.EnsureLoadedAsync();
        vm.Error.Should().BeNull();
        vm.HasLoaded.Should().BeTrue();
        vm.Snapshot!.StateRevision.Should().Be(2);
        vm.Identity.Should().Be(Identity("Player"));
        calls.Should().Be(2);

        var committedSnapshot = vm.Snapshot;
        var committedIdentity = vm.Identity;
        fail = true;
        await vm.RefreshAsync();
        vm.Error.Should().NotBeNull();
        vm.HasLoaded.Should().BeTrue();
        vm.IsLoading.Should().BeFalse();
        vm.Snapshot.Should().BeSameAs(committedSnapshot);
        vm.Identity.Should().BeSameAs(committedIdentity);
        calls.Should().Be(3);

        fail = false;
        await vm.RefreshAsync();
        vm.Error.Should().BeNull();
        vm.Snapshot!.StateRevision.Should().Be(4);
        vm.FindSetting("theme")!.Value.Should().Be("dark");
        calls.Should().Be(4);
    }

    [Fact]
    public async Task Settings_identity_catalog_and_epoch_resets_invalidate_and_reload_but_unrelated_domains_do_not()
    {
        var currentStamp = new StateStamp("gen-1", 0, "epoch-1");
        var currentIdentity = Identity("Player 0");
        var settingsCalls = 0;
        TaskCompletionSource? gate = null;
        TaskCompletionSource? gateStarted = null;
        var api = new ScriptedApplicationApi
        {
            GetSettings = async ct =>
            {
                Interlocked.Increment(ref settingsCalls);
                if (gate is not null)
                {
                    gateStarted!.TrySetResult();
                    await gate.Task.WaitAsync(ct);
                }
                return Snapshot(currentStamp, Setting("theme", "v" + currentStamp.Revision));
            },
            GetLocalIdentity = _ => Task.FromResult<LocalIdentity?>(currentIdentity),
        };
        await using var rig = await StateRig.CreateAsync(api);
        using var vm = new SettingsViewModel(api, rig.State);

        await vm.EnsureLoadedAsync();
        vm.HasLoaded.Should().BeTrue();
        vm.StateRevision.Should().Be(0);
        vm.Identity!.DisplayName.Should().Be("Player 0");
        settingsCalls.Should().Be(1);

        currentStamp = new StateStamp("gen-1", 1, "epoch-1");
        currentIdentity = Identity("Player 1");
        gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Feed.Emit(Stamps.Domain(1, "settings", "epoch-1"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await gateStarted.Task.TimeoutAsync();

        vm.Snapshot.Should().BeNull("state invalidation clears the committed settings snapshot");
        vm.Identity.Should().BeNull("state invalidation clears the committed identity");
        vm.HasLoaded.Should().BeFalse();
        vm.IsLoading.Should().BeTrue();
        settingsCalls.Should().Be(2);

        gate.TrySetResult();
        gate = null;
        gateStarted = null;
        await AsyncWait.UntilAsync(() =>
            vm.HasLoaded
            && vm.StateRevision == 1
            && vm.Identity is { DisplayName: "Player 1" });
        vm.FindSetting("theme")!.Value.Should().Be("v1");
        vm.Error.Should().BeNull();

        currentStamp = new StateStamp("gen-1", 2, "epoch-1");
        currentIdentity = Identity("Player 2");
        rig.Feed.Emit(Stamps.Domain(2, "identity", "epoch-1"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            vm.HasLoaded
            && vm.StateRevision == 2
            && vm.Identity is { DisplayName: "Player 2" });
        settingsCalls.Should().Be(3);

        currentStamp = new StateStamp("gen-2", 3, "epoch-1");
        currentIdentity = Identity("Player 3");
        rig.Feed.Emit(Stamps.Catalog(3, "gen-2", "epoch-1"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            vm.HasLoaded
            && vm.CatalogGeneration == "gen-2"
            && vm.StateRevision == 3);
        settingsCalls.Should().Be(4);

        currentStamp = new StateStamp("gen-2", 4, "epoch-2");
        currentIdentity = Identity("Player 4");
        rig.Feed.Emit(Stamps.Resync(
            4,
            StateResyncReasons.EpochChanged,
            generation: "gen-2",
            epoch: "epoch-2"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            vm.HasLoaded
            && vm.DaemonEpoch == "epoch-2"
            && vm.StateRevision == 4);
        settingsCalls.Should().Be(5);

        rig.Feed.Emit(Stamps.Domain(5, "games", "epoch-2"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        settingsCalls.Should().Be(5, "unrelated domain events do not reload settings");
        vm.StateRevision.Should().Be(4);
    }
    [Fact]
    public async Task Domain_invalidation_during_in_flight_settings_and_identity_loads_restarts_without_stale_commit()
    {
        var currentStamp = new StateStamp("gen-1", 0, "epoch-1");
        var currentIdentity = Identity("Player 0");
        var settingsCalls = 0;
        TaskCompletionSource? settingsGate = null;
        TaskCompletionSource? settingsStarted = null;
        TaskCompletionSource? identityGate = null;
        TaskCompletionSource? identityStarted = null;
        var api = new ScriptedApplicationApi
        {
            GetSettings = async _ =>
            {
                Interlocked.Increment(ref settingsCalls);
                var stamp = currentStamp;
                var gate = settingsGate;
                if (gate is not null)
                {
                    settingsStarted!.TrySetResult();
                    await gate.Task.ConfigureAwait(false);
                }
                return Snapshot(stamp, Setting("theme", "v" + stamp.Revision));
            },
            GetLocalIdentity = async _ =>
            {
                var identity = currentIdentity;
                var gate = identityGate;
                if (gate is not null)
                {
                    identityStarted!.TrySetResult();
                    await gate.Task.ConfigureAwait(false);
                }
                return identity;
            },
        };
        await using var rig = await StateRig.CreateAsync(api);
        using var vm = new SettingsViewModel(api, rig.State);
        var revisions = new List<long>();
        vm.Changed += () =>
        {
            var snapshot = vm.Snapshot;
            if (snapshot is null)
                return;
            lock (revisions)
            {
                if (revisions.Count == 0 || revisions[^1] != snapshot.StateRevision)
                    revisions.Add(snapshot.StateRevision);
            }
        };

        var firstSettingsGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settingsGate = firstSettingsGate;
        settingsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ensure = vm.EnsureLoadedAsync();
        await settingsStarted.Task.TimeoutAsync();

        currentStamp = new StateStamp("gen-1", 1, "epoch-1");
        currentIdentity = Identity("Player 1");
        settingsGate = null;
        settingsStarted = null;
        rig.Feed.Emit(Stamps.Domain(1, "settings", "epoch-1"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            settingsCalls >= 2
            && vm.HasLoaded
            && vm.StateRevision == 1
            && vm.Identity is { DisplayName: "Player 1" });

        firstSettingsGate.TrySetResult();
        await ensure.TimeoutAsync();
        vm.Error.Should().BeNull();
        vm.StateRevision.Should().Be(1);
        lock (revisions) revisions.Should().Equal(1);

        var secondIdentityGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        identityGate = secondIdentityGate;
        identityStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = vm.RefreshAsync();
        await identityStarted.Task.TimeoutAsync();

        currentStamp = new StateStamp("gen-1", 2, "epoch-1");
        currentIdentity = Identity("Player 2");
        identityGate = null;
        identityStarted = null;
        rig.Feed.Emit(Stamps.Domain(2, "identity", "epoch-1"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            vm.HasLoaded
            && vm.StateRevision == 2
            && vm.Identity is { DisplayName: "Player 2" });

        secondIdentityGate.TrySetResult();
        await refresh.TimeoutAsync();
        vm.Error.Should().BeNull();
        vm.Identity!.DisplayName.Should().Be("Player 2");
        lock (revisions) revisions.Should().Equal(1, 2);
    }

    [Fact]
    public async Task Resync_invalidation_during_initial_load_restarts_without_stale_commit()
    {
        var currentStamp = new StateStamp("gen-1", 0, "epoch-1");
        var currentIdentity = Identity("Player 0");
        var settingsCalls = 0;
        TaskCompletionSource? settingsGate = null;
        TaskCompletionSource? settingsStarted = null;
        var api = new ScriptedApplicationApi
        {
            GetSettings = async _ =>
            {
                Interlocked.Increment(ref settingsCalls);
                var stamp = currentStamp;
                var gate = settingsGate;
                if (gate is not null)
                {
                    settingsStarted!.TrySetResult();
                    await gate.Task.ConfigureAwait(false);
                }
                return Snapshot(stamp, Setting("theme", "v" + stamp.Revision));
            },
            GetLocalIdentity = _ => Task.FromResult<LocalIdentity?>(currentIdentity),
        };
        await using var rig = await StateRig.CreateAsync(api);
        using var vm = new SettingsViewModel(api, rig.State);
        var revisions = new List<long>();
        vm.Changed += () =>
        {
            var snapshot = vm.Snapshot;
            if (snapshot is null)
                return;
            lock (revisions)
            {
                if (revisions.Count == 0 || revisions[^1] != snapshot.StateRevision)
                    revisions.Add(snapshot.StateRevision);
            }
        };
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settingsGate = firstGate;
        settingsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ensure = vm.EnsureLoadedAsync();
        await settingsStarted.Task.TimeoutAsync();

        currentStamp = new StateStamp("gen-2", 5, "epoch-2");
        currentIdentity = Identity("Player Resynced");
        settingsGate = null;
        settingsStarted = null;
        rig.Feed.Emit(Stamps.Resync(
            5,
            StateResyncReasons.EpochChanged,
            generation: "gen-2",
            epoch: "epoch-2"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            settingsCalls >= 2
            && vm.HasLoaded
            && vm.CatalogGeneration == "gen-2"
            && vm.StateRevision == 5
            && vm.DaemonEpoch == "epoch-2"
            && vm.Identity is { DisplayName: "Player Resynced" });

        firstGate.TrySetResult();
        await ensure.TimeoutAsync();
        vm.Error.Should().BeNull();
        lock (revisions) revisions.Should().Equal(5);
    }

    [Fact]
    public async Task Late_single_setting_response_is_discarded_after_full_refresh()
    {
        var version = 1;
        SettingsSnapshot CurrentSnapshot() => version == 1
            ? Snapshot(new StateStamp("gen-1", 1, "epoch-1"), Setting("theme", "old"))
            : Snapshot(new StateStamp("gen-1", 2, "epoch-1"), Setting("theme", "fresh"));
        var getSettingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var getSettingGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            GetSettings = _ => Task.FromResult(CurrentSnapshot()),
            GetLocalIdentity = _ => Task.FromResult<LocalIdentity?>(Identity("Player")),
            GetSetting = async (key, _) =>
            {
                getSettingStarted.TrySetResult();
                await getSettingGate.Task.ConfigureAwait(false);
                return Setting(key, "stale-override", "user");
            },
        };
        using var vm = new SettingsViewModel(api);
        await vm.EnsureLoadedAsync();
        vm.FindSetting("theme")!.Value.Should().Be("old");

        var settingTask = vm.RefreshSettingAsync("theme");
        await getSettingStarted.Task.TimeoutAsync();
        version = 2;
        await vm.RefreshAsync();

        getSettingGate.TrySetResult();
        var result = await settingTask.TimeoutAsync();

        result.Should().BeNull("a late single-setting response is stale after a full refresh");
        vm.Snapshot!.StateRevision.Should().Be(2);
        vm.FindSetting("theme")!.Value.Should().Be("fresh");
        vm.Settings.Should().ContainSingle().Which.Value.Should().Be("fresh");
        vm.Error.Should().BeNull();
    }

    [Fact]
    public async Task Late_single_setting_response_is_discarded_after_invalidation_and_orphan_overrides_are_not_exposed()
    {
        var currentStamp = new StateStamp("gen-1", 0, "epoch-1");
        var getSettingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var getSettingGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            GetSettings = _ => Task.FromResult(
                Snapshot(currentStamp, Setting("theme", "v" + currentStamp.Revision))),
            GetLocalIdentity = _ => Task.FromResult<LocalIdentity?>(Identity("Player")),
            GetSetting = async (key, _) =>
            {
                var gate = getSettingGate;
                if (gate is not null)
                {
                    getSettingStarted.TrySetResult();
                    await gate.Task.ConfigureAwait(false);
                    return Setting(key, "stale-override", "user");
                }
                return Setting(key, "orphan", "user");
            },
        };
        await using var rig = await StateRig.CreateAsync(api);
        using var vm = new SettingsViewModel(api, rig.State);
        await vm.EnsureLoadedAsync();
        vm.FindSetting("theme")!.Value.Should().Be("v0");

        var settingTask = vm.RefreshSettingAsync("theme");
        await getSettingStarted.Task.TimeoutAsync();
        currentStamp = new StateStamp("gen-1", 1, "epoch-1");
        rig.Feed.Emit(Stamps.Domain(1, "settings", "epoch-1"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() => vm.HasLoaded && vm.StateRevision == 1);

        getSettingGate.TrySetResult();
        var staleResult = await settingTask.TimeoutAsync();

        staleResult.Should().BeNull("a late single-setting response is stale after invalidation");
        vm.FindSetting("theme")!.Value.Should().Be("v1");
        vm.Settings.Should().ContainSingle().Which.Value.Should().Be("v1");
        vm.Error.Should().BeNull();

        getSettingGate = null;
        using var orphan = new SettingsViewModel(api);
        var orphanResult = await orphan.RefreshSettingAsync("theme").TimeoutAsync();

        orphanResult.Should().NotBeNull();
        orphan.Snapshot.Should().BeNull();
        orphan.Settings.Should().BeEmpty();
        orphan.FindSetting("theme").Should().BeNull(
            "single-setting overrides must not be exposed without a committed snapshot");
        orphan.Error.Should().BeNull();
    }

    [Fact]
    public async Task Reset_published_while_load_is_in_flight_with_delayed_invalidation_is_retried_not_completed_empty()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var settingsCalls = 0;
        var settingsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settingsGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            GetSettings = async _ =>
            {
                var call = Interlocked.Increment(ref settingsCalls);
                if (call == 1)
                {
                    settingsStarted.TrySetResult();
                    await settingsGate.Task.ConfigureAwait(false);
                }
                return Snapshot(stamp, Setting("theme", "v0"));
            },
            GetLocalIdentity = _ => Task.FromResult<LocalIdentity?>(Identity("Player")),
        };
        await using var rig = await StateRig.CreateAsync(api);
        var invalidationBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInvalidation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void BlockInvalidation(ResyncRequiredEvent _)
        {
            invalidationBlocked.TrySetResult();
            releaseInvalidation.Task.GetAwaiter().GetResult();
        }
        using var vm = new SettingsViewModel(api, rig.State);
        rig.State.ResyncRequired += BlockInvalidation;
        try
        {
            var ensure = vm.EnsureLoadedAsync();
            await settingsStarted.Task.TimeoutAsync();

            rig.Feed.Emit(Stamps.Resync(
                0,
                StateResyncReasons.HistoryTrimmed,
                generation: "gen-1",
                epoch: "epoch-1"));
            await invalidationBlocked.Task.TimeoutAsync();
            rig.State.ResetVersion.Should().Be(1);

            settingsGate.TrySetResult();
            await ensure.TimeoutAsync();

            vm.HasLoaded.Should().BeTrue();
            vm.Snapshot.Should().NotBeNull();
            vm.Error.Should().BeNull();
            vm.FindSetting("theme")!.Value.Should().Be("v0");
            settingsCalls.Should().Be(
                2,
                "the stale reset-version commit must be retried rather than completing empty");
        }
        finally
        {
            releaseInvalidation.TrySetResult();
            rig.State.ResyncRequired -= BlockInvalidation;
        }

        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        vm.HasLoaded.Should().BeTrue();
        vm.Snapshot.Should().NotBeNull();
        vm.Error.Should().BeNull();
        vm.FindSetting("theme")!.Value.Should().Be("v0");
        settingsCalls.Should().Be(2, "the delayed invalidation dedupes against the retried commit");
    }

    [Fact]
    public async Task Refresh_setting_success_clears_error_and_non_caller_cancellation_is_presented()
    {
        var mode = "fail";
        var api = new ScriptedApplicationApi
        {
            GetSettings = _ => Task.FromResult(
                Snapshot(new StateStamp("gen-1", 1, "epoch-1"), Setting("theme", "old"))),
            GetLocalIdentity = _ => Task.FromResult<LocalIdentity?>(Identity("Player")),
            GetSetting = (key, _) =>
            {
                if (mode == "fail")
                {
                    throw new ApiException(new ApiError("setting.read-failed", "read refused"));
                }
                if (mode == "cancel")
                    throw new OperationCanceledException("internal read cancellation");
                return Task.FromResult(Setting(key, "updated", "user"));
            },
        };
        using var vm = new SettingsViewModel(api);
        await vm.EnsureLoadedAsync();

        var failed = await vm.RefreshSettingAsync("theme");
        failed.Should().BeNull();
        vm.Error!.Code.Should().Be("setting.read-failed");
        vm.FindSetting("theme")!.Value.Should().Be("old");

        mode = "success";
        var succeeded = await vm.RefreshSettingAsync("theme");
        succeeded.Should().NotBeNull();
        vm.Error.Should().BeNull();
        vm.FindSetting("theme")!.Value.Should().Be("updated");

        mode = "cancel";
        var canceled = await vm.RefreshSettingAsync("theme");
        canceled.Should().BeNull();
        vm.Error.Should().NotBeNull();
        vm.Error!.Code.Should().Be(DaemonErrorCodes.Cancelled);

        mode = "success";
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task<SettingView?>> callerCanceled = () => vm.RefreshSettingAsync("theme", cts.Token);
        await callerCanceled.Should().ThrowAsync<OperationCanceledException>();
    }

}
