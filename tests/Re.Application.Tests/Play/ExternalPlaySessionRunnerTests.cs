using FluentAssertions;
using Re.Application.Play;
using Re.Platform;
using Re.Product;
using Re.Testing;

namespace Re.Application.Tests.Play;

public sealed class ExternalPlaySessionRunnerTests
{
    [Fact]
    public async Task BeginStartsARunningExternalSessionAndPersistsTheWatch()
    {
        var root = NewRoot();
        try
        {
            var stats = new PlayStatsService(new InMemoryStore());
            var processes = new FakeProcessQuery { Running = true };
            var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var runner = new ExternalPlaySessionRunner(
                stats, stats, processes, Path.Combine(root, "watches"), clock);

            var session = await runner.BeginAsync(new ExternalPlayWatch(
                new PlaySessionStart(
                    "eco:test", "Test", SessionId: "ext-1",
                    Source: PlaySessionSources.Kernel,
                    Tracking: PlayTrackingModes.Supervised),
                new ProcessQuerySpec(["game"])));

            session.State.Should().Be(PlaySessionStates.Running);
            session.Source.Should().Be(PlaySessionSources.External);
            session.Tracking.Should().Be(PlayTrackingModes.External);
            var stored = await stats.GetSessionAsync("ext-1");
            stored!.State.Should().Be(PlaySessionStates.Running);
            stored.Source.Should().Be(PlaySessionSources.External);
            stored.Tracking.Should().Be(PlayTrackingModes.External);
            (await stats.RunningForAsync("eco:test")).Should().NotBeNull();
            Directory.EnumerateFiles(Path.Combine(root, "watches"), "*.json")
                .Should().ContainSingle();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task ReconcileHeartbeatsThenFinishesExitedAfterGraceAndIsIdempotent()
    {
        var root = NewRoot();
        try
        {
            var store = new InMemoryStore();
            var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var clock = new ManualTimeProvider(now);
            var stats = new PlayStatsService(store, clock);
            var processes = new FakeProcessQuery { Running = true };
            var runner = new ExternalPlaySessionRunner(
                stats, stats, processes, Path.Combine(root, "watches"), clock);
            await runner.BeginAsync(new ExternalPlayWatch(
                new PlaySessionStart("eco:test", "Test", SessionId: "ext-1"),
                new ProcessQuerySpec(["game"]),
                GracePeriod: TimeSpan.FromSeconds(30)));

            clock.Now = now.AddSeconds(10);
            (await runner.ReconcileAsync()).Should().Be(0);
            var heartbeat = await stats.GetSessionAsync("ext-1");
            heartbeat!.State.Should().Be(PlaySessionStates.Running);
            heartbeat.LastHeartbeatAt.Should().Be(now.AddSeconds(10));

            processes.Running = false;
            (await runner.ReconcileAsync()).Should().Be(0);
            clock.Now = now.AddSeconds(35);
            (await runner.ReconcileAsync()).Should().Be(0);
            clock.Now = now.AddSeconds(45);
            (await runner.ReconcileAsync()).Should().Be(1);

            var finished = await stats.GetSessionAsync("ext-1");
            finished!.State.Should().Be(PlaySessionStates.Exited);
            finished.EndedAt.Should().Be(now.AddSeconds(45));
            finished.DurationSeconds.Should().Be(45);
            (await stats.GetGameAsync("eco:test"))!.TotalSeconds.Should().Be(45);
            Directory.EnumerateFiles(Path.Combine(root, "watches"), "*.json").Should().BeEmpty();

            (await runner.ReconcileAsync()).Should().Be(0);
            (await stats.GetGameAsync("eco:test"))!.TotalSeconds.Should().Be(45);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task NeverObservedProcessFinishesAbandonedWithoutAggregate()
    {
        var root = NewRoot();
        try
        {
            var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var stats = new PlayStatsService(new InMemoryStore(), clock);
            var processes = new FakeProcessQuery { Running = false };
            var runner = new ExternalPlaySessionRunner(
                stats, stats, processes, Path.Combine(root, "watches"), clock);
            await runner.BeginAsync(new ExternalPlayWatch(
                new PlaySessionStart("eco:test", "Test", SessionId: "ext-1"),
                new ProcessQuerySpec(["game"])));

            (await runner.ReconcileAsync()).Should().Be(1);

            var finished = await stats.GetSessionAsync("ext-1");
            finished!.State.Should().Be(PlaySessionStates.Abandoned);
            finished.Error.Should().Contain("never observed");
            (await stats.GetGameAsync("eco:test")).Should().BeNull();
            (await runner.ReconcileAsync()).Should().Be(0);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task ExplicitStopFinishesStoppedRemovesTheWatchAndRejectsRetries()
    {
        var root = NewRoot();
        try
        {
            var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var clock = new ManualTimeProvider(now);
            var stats = new PlayStatsService(new InMemoryStore(), clock);
            var processes = new FakeProcessQuery { Running = true };
            var runner = new ExternalPlaySessionRunner(
                stats, stats, processes, Path.Combine(root, "watches"), clock);
            await runner.BeginAsync(new ExternalPlayWatch(
                new PlaySessionStart("eco:test", "Test", SessionId: "ext-1"),
                new ProcessQuerySpec(["game"])));

            clock.Now = now.AddSeconds(15);
            (await runner.StopAsync("ext-1")).Should().BeTrue();
            (await runner.StopAsync("ext-1")).Should().BeFalse();
            (await runner.StopAsync("unknown")).Should().BeFalse();

            var finished = await stats.GetSessionAsync("ext-1");
            finished!.State.Should().Be(PlaySessionStates.Stopped);
            finished.DurationSeconds.Should().Be(15);
            (await stats.GetGameAsync("eco:test"))!.TotalSeconds.Should().Be(15);
            Directory.EnumerateFiles(Path.Combine(root, "watches"), "*.json").Should().BeEmpty();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task RestartedRunnerReadsDurableWatchIncludingCommandLineEvidence()
    {
        var root = NewRoot();
        try
        {
            var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var clock = new ManualTimeProvider(now);
            var stats = new PlayStatsService(new InMemoryStore(), clock);
            var processes = new FakeProcessQuery { Running = true };
            var first = new ExternalPlaySessionRunner(
                stats, stats, processes, Path.Combine(root, "watches"), clock);
            await first.BeginAsync(new ExternalPlayWatch(
                new PlaySessionStart("eco:test", "Test", SessionId: "ext-1"),
                new ProcessQuerySpec(
                    [],
                    [new ProcessCommandLineMatch(["java"], ["-jar", "game.jar"])])));
            (await first.ReconcileAsync()).Should().Be(0);
            processes.Queries.Clear();
            processes.Running = false;
            clock.Now = now.AddMinutes(2);

            var restarted = new ExternalPlaySessionRunner(
                stats, stats, processes, Path.Combine(root, "watches"), clock);
            (await restarted.ReconcileAsync()).Should().Be(1);

            var query = processes.Queries.Should().ContainSingle().Which;
            query.CommandLines.Should().ContainSingle();
            query.CommandLines![0].ProcessNames.Should().Contain("java");
            query.CommandLines[0].Arguments.Should().Contain("-jar").And.Contain("game.jar");
            var finished = await stats.GetSessionAsync("ext-1");
            finished!.State.Should().Be(PlaySessionStates.Exited);
            Directory.EnumerateFiles(Path.Combine(root, "watches"), "*.json").Should().BeEmpty();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task BeginRejectsAWatchWithoutProcessEvidence()
    {
        var root = NewRoot();
        try
        {
            var stats = new PlayStatsService(new InMemoryStore());
            var runner = new ExternalPlaySessionRunner(
                stats,
                stats,
                new FakeProcessQuery(),
                Path.Combine(root, "watches"));

            var action = () => runner.BeginAsync(new ExternalPlayWatch(
                new PlaySessionStart("eco:test", "Test", SessionId: "ext-1"),
                new ProcessQuerySpec([])));

            await action.Should().ThrowAsync<ArgumentException>();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"re-external-play-{Guid.NewGuid():N}");

    private sealed class FakeProcessQuery : IProcessQuery
    {
        public bool Running { get; set; }
        public List<ProcessQuerySpec> Queries { get; } = [];

        public ProcessQueryResult Find(string processName) =>
            new(Running, Running ? [4242] : []);

        public ProcessQueryResult Find(ProcessQuerySpec query)
        {
            Queries.Add(query);
            return new ProcessQueryResult(Running, Running ? [4242] : []);
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
