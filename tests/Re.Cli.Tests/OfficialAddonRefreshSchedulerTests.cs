using System.Diagnostics;
using FluentAssertions;
using Re.Application.ContentUpdates;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Cli.Tests;

public sealed class OfficialAddonRefreshSchedulerTests
{
    [Fact]
    public async Task RefreshOnceSkipsWhenServiceAbsent()
    {
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(
                LauncherGenerationTestFactory.Pending(launcher, trust, "gen-refresh-absent")));
        var scheduler = new DaemonOperationScheduler(fixture.Current, fixture.Launcher.Core);

        (await scheduler.RefreshOfficialAddonsOnceAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task RefreshOnceCatchesNonCancellationFailureAndPropagatesCancellation()
    {
        var refresh = new ScriptedOfficialAddonRefresh(
            () => throw new TaskCanceledException("internal timeout"));
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(
                LauncherGenerationTestFactory.Pending(
                    launcher,
                    trust,
                    "gen-refresh-failure",
                    configureServices: services =>
                        services.Provide<IOfficialAddonRefresh>(refresh))));
        var scheduler = new DaemonOperationScheduler(fixture.Current, fixture.Launcher.Core);

        (await scheduler.RefreshOfficialAddonsOnceAsync()).Should().BeTrue();
        refresh.Calls.Should().Be(1);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = () => scheduler.RefreshOfficialAddonsOnceAsync(cts.Token);
        await canceled.Should().ThrowAsync<OperationCanceledException>();
        refresh.Calls.Should().Be(1);
    }

    [Fact]
    public async Task SchedulerWaitsForInitialDelayBeforePeriodicRefresh()
    {
        var refresh = new ScriptedOfficialAddonRefresh(
            () => new OfficialAddonRefreshResult(true, null, false, null));
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(
                LauncherGenerationTestFactory.Pending(
                    launcher,
                    trust,
                    "gen-refresh-delay",
                    configureServices: services =>
                        services.Provide<IOfficialAddonRefresh>(refresh))));
        var stopwatch = Stopwatch.StartNew();
        var firstCall = new TaskCompletionSource<TimeSpan>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        refresh.OnCall = call =>
        {
            if (call == 1)
                firstCall.TrySetResult(stopwatch.Elapsed);
        };
        var initialDelay = TimeSpan.FromMilliseconds(250);
        var refreshInterval = TimeSpan.FromMilliseconds(50);
        var scheduler = new DaemonOperationScheduler(
            fixture.Current,
            fixture.Launcher.Core,
            TimeProvider.System,
            () => (initialDelay, TimeSpan.FromMilliseconds(20)),
            refreshInterval);
        using var cts = new CancellationTokenSource();
        scheduler.Start(cts.Token);
        try
        {
            var elapsed = await firstCall.Task.WaitAsync(TimeSpan.FromSeconds(5));
            elapsed.Should().BeGreaterThanOrEqualTo(initialDelay - TimeSpan.FromMilliseconds(50));
            await WaitForAsync(() => refresh.Calls >= 2, TimeSpan.FromSeconds(5));
        }
        finally
        {
            cts.Cancel();
            await scheduler.StopAsync();
        }
    }

    [Fact]
    public async Task ExpiredRefreshResultIsRetriedAndDoesNotBlockContentUpdates()
    {
        FixtureGame? game = null;
        var refresh = new ScriptedOfficialAddonRefresh(
            () => new OfficialAddonRefreshResult(
                false,
                null,
                false,
                "Official add-on inventory expired at 2026-12-17T00:00:00Z."));
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(
                    LauncherGenerationTestFactory.Pending(
                        launcher,
                        trust,
                        "gen-refresh-expired",
                        game,
                        configureServices: services =>
                            services.Provide<IOfficialAddonRefresh>(refresh)));
            });
        game!.ApplyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = fixture.Current.Services.Require<ContentUpdateWorkflow>();
        var scheduler = new DaemonOperationScheduler(
            fixture.Current,
            fixture.Launcher.Core,
            TimeProvider.System,
            static () => (TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10)),
            TimeSpan.FromMilliseconds(25));
        using var cts = new CancellationTokenSource();
        scheduler.Start(cts.Token);
        try
        {
            await WaitForAsync(() => refresh.Calls >= 2, TimeSpan.FromSeconds(5));
            await updates.SetPolicyAsync(
                FixtureGame.GameIdValue,
                new ContentUpdatePolicy(ContentUpdateModes.Always));
            await game.ApplyEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            game.ApplyCalls.Should().BeGreaterThanOrEqualTo(1);
        }
        finally
        {
            cts.Cancel();
            await scheduler.StopAsync();
        }
    }

    [Fact]
    public async Task ThrowingRefreshDoesNotDisruptContentUpdateScheduling()
    {
        FixtureGame? game = null;
        var refresh = new ScriptedOfficialAddonRefresh(
            () => throw new IOException("official add-on feed offline"));
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) =>
            {
                game ??= new FixtureGame();
                return Task.FromResult(
                    LauncherGenerationTestFactory.Pending(
                        launcher,
                        trust,
                        "gen-refresh-throw",
                        game,
                        configureServices: services =>
                            services.Provide<IOfficialAddonRefresh>(refresh)));
            });
        game!.ApplyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = fixture.Current.Services.Require<ContentUpdateWorkflow>();
        await updates.SetPolicyAsync(
            FixtureGame.GameIdValue,
            new ContentUpdatePolicy(ContentUpdateModes.Always));
        var scheduler = new DaemonOperationScheduler(
            fixture.Current,
            fixture.Launcher.Core,
            TimeProvider.System,
            static () => (TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10)),
            TimeSpan.FromMilliseconds(25));
        using var cts = new CancellationTokenSource();
        scheduler.Start(cts.Token);
        try
        {
            await WaitForAsync(() => refresh.Calls >= 2, TimeSpan.FromSeconds(5));
            await game.ApplyEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            game.ApplyCalls.Should().BeGreaterThanOrEqualTo(1);
        }
        finally
        {
            cts.Cancel();
            await scheduler.StopAsync();
        }
    }

    [Fact]
    public async Task GenerationManagerWiresConfiguredRefreshInterval()
    {
        var refresh = new ScriptedOfficialAddonRefresh(
            () => new OfficialAddonRefreshResult(true, null, false, null));
        await using var fixture = await LauncherGenerationFixture.CreateAsync(
            (launcher, trust, ct) => Task.FromResult(
                LauncherGenerationTestFactory.Pending(
                    launcher,
                    trust,
                    "gen-refresh-manager",
                    configureServices: services =>
                        services.Provide<IOfficialAddonRefresh>(refresh))));
        fixture.Launcher.Generations.SchedulerInitialDelay = TimeSpan.FromMilliseconds(10);
        fixture.Launcher.Generations.SchedulerPollInterval = TimeSpan.FromMilliseconds(10);
        fixture.Launcher.Generations.OfficialAddonRefreshInterval = TimeSpan.FromMilliseconds(25);
        using var cts = new CancellationTokenSource();
        fixture.Launcher.StartScheduling(cts.Token);
        try
        {
            await WaitForAsync(() => refresh.Calls >= 2, TimeSpan.FromSeconds(5));
        }
        finally
        {
            cts.Cancel();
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

    private sealed class ScriptedOfficialAddonRefresh(
        Func<OfficialAddonRefreshResult> behavior) : IOfficialAddonRefresh
    {
        private int _calls;

        internal int Calls => Volatile.Read(ref _calls);

        internal Action<int>? OnCall { get; set; }

        public Task<OfficialAddonRefreshResult> RefreshAsync(CancellationToken ct = default)
        {
            var call = Interlocked.Increment(ref _calls);
            OnCall?.Invoke(call);
            return Task.FromResult(behavior());
        }
    }
}
