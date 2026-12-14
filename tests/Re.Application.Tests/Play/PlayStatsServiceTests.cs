using FluentAssertions;
using Re.Application.Play;
using Re.Product;
using Re.Testing;

namespace Re.Application.Tests.Play;

public sealed class PlayStatsServiceTests
{
    // Above Linux pid_max and outside any realistic Windows PID, so a host process cannot
    // collide with the test's "gone" process and keep the session running.
    private const int DeadProcessId = int.MaxValue;

    [Fact]
    public async Task FinishAddsDurationAndInstanceOnce()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var started = DateTimeOffset.UtcNow.AddMinutes(-5);
        await stats.BeginAsync(new PlaySessionStart(
            "eco:example",
            "Example",
            SessionId: "session-1",
            InstanceId: "main",
            InstanceName: "Main",
            StartedAt: started));

        await stats.FinishAsync("session-1", new PlaySessionFinish(
            PlaySessionStates.Exited,
            EndedAt: started.AddSeconds(90),
            Duration: TimeSpan.FromSeconds(90),
            ExitCode: 0,
            Started: true,
            Successful: true));

        var game = await stats.GetGameAsync("eco:example");
        game.Should().NotBeNull();
        game!.TotalSeconds.Should().Be(90);
        game.SessionCount.Should().Be(1);
        game.LastSessionSeconds.Should().Be(90);
        game.Instances.Should().ContainSingle();
        game.Instances[0].TotalSeconds.Should().Be(90);
        game.Instances[0].SessionCount.Should().Be(1);

        // A second terminal write is a retry, not another 90 seconds.
        await stats.FinishAsync("session-1", new PlaySessionFinish(
            PlaySessionStates.Exited,
            EndedAt: started.AddSeconds(500),
            Duration: TimeSpan.FromSeconds(500),
            Started: true,
            Successful: true));
        (await stats.GetGameAsync("eco:example"))!.TotalSeconds.Should().Be(90);
    }


    [Fact]
    public async Task ExternalTrackingStartsRunningImmediately()
    {
        var stats = new PlayStatsService(new InMemoryStore());

        var session = await stats.BeginAsync(new PlaySessionStart(
            "eco:example",
            "Example",
            SessionId: "external",
            Tracking: PlayTrackingModes.External,
            Source: PlaySessionSources.External));

        session.State.Should().Be(PlaySessionStates.Running);
        session.Running.Should().BeTrue();
        (await stats.RunningForAsync("eco:example"))!.SessionId.Should().Be("external");
    }

    [Fact]
    public async Task BeginPreservesTheNativeRichPresenceFlag()
    {
        var stats = new PlayStatsService(new InMemoryStore());

        var session = await stats.BeginAsync(new PlaySessionStart(
            "eco:example",
            "Example",
            SessionId: "native",
            NativeRichPresence: true));

        session.NativeRichPresence.Should().BeTrue();
        (await stats.GetSessionAsync("native"))!.NativeRichPresence.Should().BeTrue();
    }

    [Fact]
    public async Task BeginIsIdempotentForOneOperationId()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var first = await stats.BeginAsync(new PlaySessionStart(
            "eco:example", "Example", SessionId: "same"));
        var second = await stats.BeginAsync(new PlaySessionStart(
            "eco:example", "Example", SessionId: "same"));
        second.SessionId.Should().Be(first.SessionId);
        (await stats.RunningAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task RunningForIgnoresStartingAndMatchesGameAndInstance()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var started = DateTimeOffset.UtcNow.AddMinutes(-2);
        await stats.BeginAsync(new PlaySessionStart(
            "eco:example", "Example", SessionId: "first", InstanceId: "one",
            StartedAt: started));
        await stats.BeginAsync(new PlaySessionStart(
            "eco:example", "Example", SessionId: "second", InstanceId: "two",
            StartedAt: started.AddSeconds(1)));
        await stats.BeginAsync(new PlaySessionStart(
            "eco:other", "Other", SessionId: "other", InstanceId: "one",
            StartedAt: started.AddSeconds(2)));

        (await stats.RunningForAsync("eco:example", "one")).Should().BeNull();
        await stats.AttachProcessAsync("first", 1234, null);
        await stats.AttachProcessAsync("second", 1235, null);
        await stats.AttachProcessAsync("other", 1236, null);

        (await stats.RunningForAsync("eco:example", "one"))!.SessionId.Should().Be("first");
        (await stats.RunningForAsync("eco:example", "two"))!.SessionId.Should().Be("second");
        (await stats.RunningForAsync("eco:other"))!.SessionId.Should().Be("other");
        (await stats.RunningForAsync("eco:example"))!.SessionId.Should().Be("second");
        (await stats.RunningForAsync("eco:missing")).Should().BeNull();
    }

    [Fact]
    public async Task ReconcileClosesASessionWhoseProcessIsGone()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        await stats.BeginAsync(new PlaySessionStart(
            "eco:example",
            "Example",
            SessionId: "dead",
            StartedAt: DateTimeOffset.UtcNow.AddMinutes(-1)));
        await stats.AttachProcessAsync("dead", DeadProcessId, null);

        var changed = await stats.ReconcileAsync();

        changed.Should().Be(1);
        var session = await stats.GetSessionAsync("dead");
        session!.State.Should().Be(PlaySessionStates.Exited);
        session.Error.Should().Contain("not observing it");
    }

    [Fact]
    public async Task ReconcileKeepsElapsedTimeForADeadDetachedProcess()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var started = DateTimeOffset.UtcNow.AddMinutes(-2);
        await stats.BeginAsync(new PlaySessionStart(
            "eco:example", "Example", SessionId: "detached", StartedAt: started));
        await stats.AttachProcessAsync("detached", DeadProcessId, null);

        await stats.ReconcileAsync();

        var session = await stats.GetSessionAsync("detached");
        session!.DurationSeconds.Should().BeGreaterThanOrEqualTo(110);
        var game = await stats.GetGameAsync("eco:example");
        game!.TotalSeconds.Should().Be(session.DurationSeconds);
    }

    [Fact]
    public async Task ClearRemovesSessionsAndAggregates()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        await stats.BeginAsync(new PlaySessionStart(
            "eco:example", "Example", SessionId: "one"));
        await stats.FinishAsync("one", new PlaySessionFinish(
            PlaySessionStates.Exited,
            Duration: TimeSpan.FromSeconds(10),
            Started: true,
            Successful: true));

        await stats.ClearAsync();

        (await stats.ListGamesAsync()).Should().BeEmpty();
        (await stats.SessionsAsync(new PlaySessionQuery())).Sessions.Should().BeEmpty();
    }

    [Fact]
    public async Task SummaryCountsTodayAndRunningSessions()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var started = DateTimeOffset.UtcNow.AddMinutes(-2);
        await stats.BeginAsync(new PlaySessionStart(
            "eco:first", "First", SessionId: "first", StartedAt: started));
        await stats.FinishAsync("first", new PlaySessionFinish(
            PlaySessionStates.Exited,
            Duration: TimeSpan.FromSeconds(60),
            Started: true,
            Successful: true));
        await stats.BeginAsync(new PlaySessionStart(
            "eco:second", "Second", SessionId: "second", StartedAt: started));

        var summary = await stats.SummaryAsync();

        summary.GameCount.Should().Be(2);
        summary.SessionCount.Should().Be(1);
        summary.TotalSeconds.Should().Be(60);
        summary.TodaySeconds.Should().Be(60);
        summary.Running.Should().ContainSingle()
            .Which.GameId.Should().Be("eco:second");
    }
}
