using FluentAssertions;
using Re.Abi;
using Re.Application.Play;
using Re.Cli.Commands;
using Re.Platform;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>The session surface reports durable process state and its stop closes the matching
/// running play session, not just the process.</summary>
public sealed class SessionCommandsTests
{
    [Fact]
    public async Task ListShowsRunningAndFinishedSessionsWithTheirStates()
    {
        var sessions = new FakeSessions(
            new FakeSession("proc-running") { ProcessId = 11, HasExited = false },
            new FakeSession("proc-finished") { ProcessId = 12, HasExited = true, ExitCode = 0 });

        var output = await new SessionListCommand(sessions).HandleAsync(
            new SessionListInput(), new NoContext(), CancellationToken.None);

        output.Sessions.Should().HaveCount(2);
        output.Sessions.Should().ContainSingle(session =>
            session.SessionId == "proc-running" && session.State == "running"
            && session.ProcessId == 11);
        output.Sessions.Should().ContainSingle(session =>
            session.SessionId == "proc-finished" && session.State == "exited"
            && session.ProcessId == 12 && session.ExitCode == 0);
        output.Describe().Should().Contain(field => field.Label == "proc-running");
    }

    [Fact]
    public async Task StopStopsTheProcessAndFinishesTheMatchingPlaySession()
    {
        var store = new InMemoryStore();
        var stats = new PlayStatsService(store);
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        await stats.BeginAsync(new PlaySessionStart(
            "eco:test", "Test game", SessionId: "play-4242", StartedAt: startedAt));
        await stats.AttachProcessAsync("play-4242", 4242, null);
        var session = new FakeSession("proc-4242") { ProcessId = 4242, HasExited = false };
        var sessions = new FakeSessions(session);

        var output = await new SessionStopCommand(sessions, stats, stats).HandleAsync(
            new SessionStopInput("proc-4242"), new NoContext(), CancellationToken.None);

        session.StopCalls.Should().Be(1);
        output.Stopped.Should().BeTrue();
        output.PlaySessionFinished.Should().BeTrue();
        output.Session!.State.Should().Be("stopped");

        var play = await stats.GetSessionAsync("play-4242");
        play.Should().NotBeNull();
        play!.State.Should().Be(PlaySessionStates.Stopped);
        play.DurationSeconds.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task StopFallsBackToExternalPlaySessionsWhenNoManagedProcessSessionExists()
    {
        var stats = new PlayStatsService(new InMemoryStore());
        var external = new FakeExternalPlaySessions();

        var output = await new SessionStopCommand(
                new FakeSessions(), stats, stats, external)
            .HandleAsync(
                new SessionStopInput("ext-session"),
                new NoContext(),
                CancellationToken.None);

        output.Stopped.Should().BeTrue();
        output.PlaySessionFinished.Should().BeTrue();
        output.Error.Should().BeNull();
        output.Session.Should().NotBeNull();
        output.Session!.SessionId.Should().Be("ext-session");
        output.Session.State.Should().Be("stopped");
        external.Stopped.Should().Equal("ext-session");

        var refused = await new SessionStopCommand(
                new FakeSessions(), stats, stats, new FakeExternalPlaySessions { Result = false })
            .HandleAsync(
                new SessionStopInput("missing"),
                new NoContext(),
                CancellationToken.None);
        refused.Stopped.Should().BeFalse();
        refused.Session.Should().BeNull();
        refused.Error.Should().Be("No process session 'missing'.");
    }

    [Fact]
    public async Task ShowAndLogsReportAnUnknownSessionInsteadOfThrowing()
    {
        var sessions = new FakeSessions();

        var show = await new SessionShowCommand(sessions).HandleAsync(
            new SessionShowInput("proc-missing"), new NoContext(), CancellationToken.None);

        show.Session.Should().BeNull();
        show.Error.Should().Be("No process session 'proc-missing'.");
        show.Describe().Should().ContainSingle()
            .Which.Value.Should().Be("No process session 'proc-missing'.");

        var logs = await new SessionLogsCommand(sessions).HandleAsync(
            new SessionLogsInput("proc-missing"), new NoContext(), CancellationToken.None);

        logs.Session.Should().BeNull();
        logs.Error.Should().Be("No process session 'proc-missing'.");
        logs.Log.Should().BeEmpty();
        logs.Describe().Should().ContainSingle()
            .Which.Value.Should().Be("No process session 'proc-missing'.");
    }

    private sealed class FakeSessions(params IProcessSession[] sessions) : IProcessSessions
    {
        private readonly IReadOnlyList<IProcessSession> _sessions = sessions;

        public Task<IProcessSession> StartAsync(
            ProcessSessionSpec spec, CancellationToken ct = default) =>
            throw new NotSupportedException("this test never starts a process");

        public IReadOnlyList<IProcessSession> List() => _sessions;

        public IProcessSession? Find(string id) =>
            _sessions.FirstOrDefault(session =>
                string.Equals(session.Id, id, StringComparison.Ordinal));
    }

    private sealed class FakeExternalPlaySessions : IExternalPlaySessions
    {
        public bool Result { get; init; } = true;
        public List<string> Stopped { get; } = [];

        public Task<PlaySession> BeginAsync(
            ExternalPlayWatch watch, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> StopAsync(string sessionId, CancellationToken ct = default)
        {
            Stopped.Add(sessionId);
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeSession(string id) : IProcessSession
    {
        public string Id { get; } = id;
        public int? ProcessId { get; set; }
        public bool HasExited { get; set; }
        public int? ExitCode { get; set; }
        public string? OutputPath { get; set; }
        public int StopCalls { get; private set; }

        public Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProcessSessionResult(
                Started: ProcessId is not null,
                Successful: ExitCode == 0,
                ExitCode,
                Error: null,
                Duration: TimeSpan.Zero));

        public Task StopAsync(CancellationToken ct = default)
        {
            StopCalls++;
            HasExited = true;
            return Task.CompletedTask;
        }

        public Task<string> ReadOutputAsync(
            int maxChars = 64 * 1024, CancellationToken ct = default) =>
            Task.FromResult(string.Empty);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
