using FluentAssertions;
using Re.Application.Product;
using Re.Product;

namespace Re.Application.Tests.Product;

public sealed class GameStatusPlayProjectionTests
{
    [Fact]
    public async Task ReadAllUsesOneListCallAndReturnsEmptyOnBrokenLedger()
    {
        var stats = new FakeStats
        {
            Games = [Stats("eco:test", [], null)],
        };

        var all = await GameStatusPlayProjection.ReadAllAsync(stats);

        all.Should().ContainKey("eco:test");
        stats.ListCalls.Should().Be(1);
        stats.GetCalls.Should().Be(0);

        var broken = new FakeStats { ListFailure = new InvalidOperationException("ledger down") };
        (await GameStatusPlayProjection.ReadAllAsync(broken)).Should().BeEmpty();

        (await GameStatusPlayProjection.ReadAllAsync(null)).Should().BeEmpty();
    }

    [Fact]
    public async Task ReadGameUsesOneGetCallAndReturnsNullOnFailure()
    {
        var stats = new FakeStats { Game = Stats("eco:test", [], null) };

        var game = await GameStatusPlayProjection.ReadGameAsync(stats, "eco:test");

        game.Should().NotBeNull();
        stats.GetCalls.Should().Be(1);
        stats.ListCalls.Should().Be(0);

        var broken = new FakeStats { GetFailure = new IOException("store missing") };
        (await GameStatusPlayProjection.ReadGameAsync(broken, "eco:test")).Should().BeNull();
        (await GameStatusPlayProjection.ReadGameAsync(null, "eco:test")).Should().BeNull();
    }

    [Fact]
    public void ApplyOverlaysInstanceAndTargetActivity()
    {
        var old = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var lastMain = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var lastAlt = new DateTimeOffset(2026, 2, 2, 0, 0, 0, TimeSpan.Zero);
        var sessionStarted = new DateTimeOffset(2026, 2, 3, 0, 0, 0, TimeSpan.Zero);
        var status = new GameStatus("eco:test", "Test", true, "ready", [])
        {
            Facts = new Dictionary<string, string> { ["branch"] = "main" },
            Instances =
            [
                new LauncherInstanceView(
                    "main", "Main", "eco:test", "1.0",
                    Selected: true, Installed: true, PendingInstall: false, AccountId: null)
                {
                    Activity = new LauncherInstanceActivity(
                        Running: false, SessionId: "old-session", StartedAt: old,
                        PlayedSeconds: 5, LastPlayedAt: old),
                },
                new LauncherInstanceView(
                    "alt", "Alt", "eco:test", "1.0",
                    Selected: false, Installed: true, PendingInstall: false, AccountId: null),
                new LauncherInstanceView(
                    "solo", "Solo", "eco:test", "1.0",
                    Selected: false, Installed: true, PendingInstall: false, AccountId: null)
                {
                    Activity = new LauncherInstanceActivity(
                        Running: true, SessionId: "solo-live", StartedAt: old,
                        PlayedSeconds: 11, LastPlayedAt: old),
                },
            ],
            Targets =
            [
                Target("main", Activity: new LauncherInstanceActivity(
                    Running: false, SessionId: "target-old", StartedAt: old,
                    PlayedSeconds: 1, LastPlayedAt: old)),
                Target("alt"),
                Target("solo"),
                Target("misc", Activity: new LauncherInstanceActivity(
                    Running: true, SessionId: "misc-live", StartedAt: old,
                    PlayedSeconds: 77, LastPlayedAt: old)),
            ],
        };
        var session = new PlaySession(
            "session-alt", "eco:test", "Test", "alt", "Alt", null, "1.0", null,
            PlaySessionSources.External, PlayTrackingModes.External,
            PlaySessionStates.Running, sessionStarted, null, 0, null, null, sessionStarted,
            null, null);
        var stats = Stats(
            "eco:test",
            [
                new PlayInstanceStats("main", "Main", 120, 2, lastMain),
                new PlayInstanceStats("alt", "Alt", 60, 1, lastAlt),
            ],
            session);

        var projected = GameStatusPlayProjection.Apply(status, stats);

        projected.Id.Should().Be(status.Id);
        projected.Summary.Should().Be(status.Summary);
        projected.Facts.Should().BeSameAs(status.Facts);

        var main = projected.Instances.Single(instance => instance.Id == "main");
        main.Activity!.PlayedSeconds.Should().Be(120);
        main.Activity.LastPlayedAt.Should().Be(lastMain);
        main.Activity.Running.Should().BeFalse();
        main.Activity.SessionId.Should().Be("old-session");
        main.Activity.StartedAt.Should().Be(old);

        var alt = projected.Instances.Single(instance => instance.Id == "alt");
        alt.Activity.Should().NotBeNull();
        alt.Activity!.PlayedSeconds.Should().Be(60);
        alt.Activity.LastPlayedAt.Should().Be(lastAlt);
        alt.Activity.Running.Should().BeTrue();
        alt.Activity.SessionId.Should().Be("session-alt");
        alt.Activity.StartedAt.Should().Be(sessionStarted);

        var solo = projected.Instances.Single(instance => instance.Id == "solo");
        solo.Activity!.PlayedSeconds.Should().Be(11);
        solo.Activity.Running.Should().BeTrue();

        var mainTarget = projected.Targets.Single(target => target.Id == "main");
        mainTarget.Activity!.PlayedSeconds.Should().Be(120);
        mainTarget.Activity.LastPlayedAt.Should().Be(lastMain);
        mainTarget.Activity.SessionId.Should().Be("target-old");

        var altTarget = projected.Targets.Single(target => target.Id == "alt");
        altTarget.Activity!.PlayedSeconds.Should().Be(60);
        altTarget.Activity.Running.Should().BeTrue();
        altTarget.Activity.SessionId.Should().Be("session-alt");

        var soloTarget = projected.Targets.Single(target => target.Id == "solo");
        soloTarget.Activity.Should().Be(solo.Activity);

        var miscTarget = projected.Targets.Single(target => target.Id == "misc");
        miscTarget.Activity!.PlayedSeconds.Should().Be(77);
        miscTarget.Activity.Running.Should().BeTrue();
    }

    [Fact]
    public void ApplyWithoutMatchingStatsPreservesTheStatus()
    {
        var old = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var status = new GameStatus("eco:test", "Test", true, "ready", [])
        {
            Instances =
            [
                new LauncherInstanceView(
                    "main", "Main", "eco:test", "1.0",
                    Selected: true, Installed: true, PendingInstall: false, AccountId: null)
                {
                    Activity = new LauncherInstanceActivity(
                        Running: true, SessionId: "live", StartedAt: old,
                        PlayedSeconds: 9, LastPlayedAt: old),
                },
            ],
            Targets = [Target("main", Activity: new LauncherInstanceActivity(
                Running: true, SessionId: "target", StartedAt: old,
                PlayedSeconds: 3, LastPlayedAt: old))],
        };

        var noMatch = GameStatusPlayProjection.Apply(
            status, Stats("eco:test", [], CurrentSession: null));
        noMatch.Instances[0].Activity!.PlayedSeconds.Should().Be(9);
        noMatch.Instances[0].Activity!.Running.Should().BeTrue();
        noMatch.Targets[0].Activity!.PlayedSeconds.Should().Be(3);

        GameStatusPlayProjection.Apply(status, (GameStats?)null).Should().BeSameAs(status);
        GameStatusPlayProjection.Apply(
            status, Stats("eco:other", [], CurrentSession: null)).Should().BeSameAs(status);
        GameStatusPlayProjection.Apply(
            status,
            new Dictionary<string, GameStats>(StringComparer.Ordinal)
            {
                ["missing"] = Stats("missing", [], null),
            }).Should().BeSameAs(status);
        GameStatusPlayProjection.Apply(
            status,
            new Dictionary<string, GameStats>(StringComparer.Ordinal)
            {
                ["eco:test"] = Stats("eco:test", [], CurrentSession: null),
            }).Instances[0].Activity!.PlayedSeconds.Should().Be(9);
    }

    private static GameStatus Status(string? selected, params LauncherInstanceView[] instances) =>
        new("eco:test", "Test", true, "ready", []) { SelectedInstanceId = selected, Instances = instances };

    private static LauncherInstanceView Instance(string id) => new(
        id, id, "eco:test", null,
        Selected: false, Installed: true, PendingInstall: false, AccountId: null);

    private static GameTarget Target(
        string id, LauncherInstanceActivity? Activity = null) =>
        new(
            "eco:test", "Test", id, id,
            GameTargetKind.Profile, GameTargetIsolation.Switched,
            null, 0, Active: true)
        {
            Activity = Activity,
        };

    private static GameStats Stats(
        string gameId,
        IReadOnlyList<PlayInstanceStats> instances,
        PlaySession? CurrentSession) =>
        new(
            gameId, "Test", 0, 0, null, null, 0, 0, instances)
        {
            CurrentSession = CurrentSession,
        };

    private sealed class FakeStats : IPlayStats
    {
        public int ListCalls { get; private set; }
        public int GetCalls { get; private set; }
        public IReadOnlyList<GameStats> Games { get; init; } = [];
        public GameStats? Game { get; init; }
        public Exception? ListFailure { get; init; }
        public Exception? GetFailure { get; init; }

        public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default)
        {
            ListCalls++;
            return ListFailure is null
                ? Task.FromResult(Games)
                : Task.FromException<IReadOnlyList<GameStats>>(ListFailure);
        }

        public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default)
        {
            GetCalls++;
            return GetFailure is null
                ? Task.FromResult(Game)
                : Task.FromException<GameStats?>(GetFailure);
        }

        public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PlaySession?> RunningForAsync(
            string gameId, string? instanceId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PlaySession?> GetSessionAsync(
            string sessionId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PlaySessionList> SessionsAsync(
            PlaySessionQuery query, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ReconcileAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ClearAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
