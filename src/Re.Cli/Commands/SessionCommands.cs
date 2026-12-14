using Re.Abi;
using Re.Contracts.Commands;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>One managed process session as a surface shows it.</summary>
/// <param name="SessionId">Stable session id used by the other session commands.</param>
/// <param name="ProcessId">The OS process id, or null when the process never started.</param>
/// <param name="State">Running, exited, failed or stopped.</param>
/// <param name="ExitCode">Exit code after exit, or null while running or when unknown.</param>
/// <param name="OutputPath">The captured combined stdout/stderr log.</param>
public sealed record SessionRow(
    string SessionId,
    int? ProcessId,
    string State,
    int? ExitCode,
    string? OutputPath)
{
    internal static SessionRow From(IProcessSession session)
    {
        var state = !session.HasExited
            ? "running"
            : session.ExitCode == 0
                ? "exited"
                : session.ExitCode is null
                    ? "stopped"
                    : "failed";
        return new SessionRow(
            session.Id,
            session.ProcessId,
            state,
            session.ExitCode,
            session.OutputPath);
    }
}

/// <summary>Lists every managed process session, including adopted ones.</summary>
[Command("re.cli/session.list", Summary = "List managed process sessions")]
public sealed class SessionListCommand : ICommand<SessionListInput, SessionListOutput>
{
    private readonly IProcessSessions _sessions;

    /// <summary>Creates the command over the durable session ledger.</summary>
    public SessionListCommand(IProcessSessions sessions) =>
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));

    /// <inheritdoc />
    public Task<SessionListOutput> HandleAsync(
        SessionListInput input, IExecutionContext context, CancellationToken ct) =>
        Task.FromResult(new SessionListOutput(
            _sessions.List().Select(SessionRow.From).ToArray()));
}

/// <summary>Input for <see cref="SessionListCommand"/> — deliberately empty.</summary>
public sealed record SessionListInput();

/// <summary>Output of <see cref="SessionListCommand"/>.</summary>
/// <param name="Sessions">Every live and retained session.</param>
public sealed record SessionListOutput(IReadOnlyList<SessionRow> Sessions) : IPresentableResult, IRichlyPresentable
{
    /// <inheritdoc />
    public PresentationView Present() => Sessions.Count == 0
        ? PresentationView.Detail("Process sessions", [
            PresentedField.Of("", "No running or retained process sessions."),
        ])
        : ProductPresentation.Table($"Process sessions ({Sessions.Count})", ["Session", "State", "PID", "Exit code"],
            Sessions.OrderByDescending(row => row.State == "running").Select(row => new PresentedValue[]
            {
                new(row.SessionId, Emphasis.Accent),
                new(row.State, row.State switch
                {
                    "running" => Emphasis.Positive,
                    "failed" => Emphasis.Negative,
                    _ => Emphasis.Muted,
                }),
                new(row.ProcessId?.ToString()), new(row.ExitCode?.ToString()),
            }));


    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        if (Sessions.Count == 0)
            return [new("Sessions", "none")];
        var fields = new List<ResultField> { new("Sessions", Sessions.Count.ToString()) };
        foreach (var session in Sessions)
            fields.Add(new ResultField(
                session.SessionId,
                $"{session.State}, pid {session.ProcessId?.ToString() ?? "-"}"));
        return fields;
    }
}

/// <summary>Shows one session's state and a bounded tail of its captured log.</summary>
[Command("re.cli/session.show", Summary = "Show one managed process session and its log tail")]
public sealed class SessionShowCommand : ICommand<SessionShowInput, SessionShowOutput>
{
    private readonly IProcessSessions _sessions;

    /// <summary>Creates the command over the durable session ledger.</summary>
    public SessionShowCommand(IProcessSessions sessions) =>
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));

    /// <inheritdoc />
    public async Task<SessionShowOutput> HandleAsync(
        SessionShowInput input, IExecutionContext context, CancellationToken ct)
    {
        var session = _sessions.Find(input.Session);
        if (session is null)
            return new SessionShowOutput(null, null, $"No process session '{input.Session}'.");
        return new SessionShowOutput(
            SessionRow.From(session),
            await session.ReadOutputAsync(input.Tail, ct),
            null);
    }
}

/// <summary>Input for <see cref="SessionShowCommand"/>.</summary>
/// <param name="Session">The session id shown by <c>rl session list</c>.</param>
/// <param name="Tail">Characters of captured output to show from the end.</param>
public sealed record SessionShowInput(
    [property: Argument("session", help: "The session id shown by 'rl session list'.")]
    string Session,
    [property: Option("--tail", help: "Characters of captured output to show from the end.")]
    int Tail = 4000);

/// <summary>Output of <see cref="SessionShowCommand"/>.</summary>
/// <param name="Session">The session, or null when the id is unknown.</param>
/// <param name="Log">Bounded tail of the captured output.</param>
/// <param name="Error">Why the session could not be read.</param>
public sealed record SessionShowOutput(SessionRow? Session, string? Log, string? Error)
    : IPresentableResult, IRichlyPresentable
{
    /// <inheritdoc />
    public PresentationView Present()
    {
        if (Session is null)
            return SessionDisplay.Missing(Error);
        var details = new FieldsSection(Describe().Where(field => field.Label != "Tail")
            .Select(field => PresentedField.Of(field.Label, field.Value)).ToArray()) { Title = "Process session" };
        return new PresentationView([details, SessionDisplay.Tail(Log)]);
    }

    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        if (Session is null)
            return [new("Session", Error ?? "not found")];
        var fields = new List<ResultField>
        {
            new("Session", Session.SessionId),
            new("State", Session.State),
            new("Pid", Session.ProcessId?.ToString() ?? "-"),
            new("Exit code", Session.ExitCode?.ToString() ?? "-"),
            new("Log", Session.OutputPath ?? "-"),
        };
        if (Log is { Length: > 0 })
            fields.Add(new ResultField("Tail", Log));
        return fields;
    }
}

/// <summary>Reads a bounded tail of one session's captured log.</summary>
[Command("re.cli/session.logs", Summary = "Read a managed process session's captured output")]
public sealed class SessionLogsCommand : ICommand<SessionLogsInput, SessionLogsOutput>
{
    private readonly IProcessSessions _sessions;

    /// <summary>Creates the command over the durable session ledger.</summary>
    public SessionLogsCommand(IProcessSessions sessions) =>
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));

    /// <inheritdoc />
    public async Task<SessionLogsOutput> HandleAsync(
        SessionLogsInput input, IExecutionContext context, CancellationToken ct)
    {
        var session = _sessions.Find(input.Session);
        if (session is null)
            return new SessionLogsOutput(null, string.Empty, $"No process session '{input.Session}'.");
        return new SessionLogsOutput(
            SessionRow.From(session),
            await session.ReadOutputAsync(input.Tail, ct),
            null);
    }
}

/// <summary>Input for <see cref="SessionLogsCommand"/>.</summary>
/// <param name="Session">The session id shown by <c>rl session list</c>.</param>
/// <param name="Tail">Characters of captured output to show from the end.</param>
public sealed record SessionLogsInput(
    [property: Argument("session", help: "The session id shown by 'rl session list'.")]
    string Session,
    [property: Option("--tail", help: "Characters of captured output to show from the end.")]
    int Tail = 64 * 1024);

/// <summary>Output of <see cref="SessionLogsCommand"/>.</summary>
/// <param name="Session">The session, or null when the id is unknown.</param>
/// <param name="Log">Bounded captured output.</param>
/// <param name="Error">Why the log could not be read.</param>
public sealed record SessionLogsOutput(SessionRow? Session, string Log, string? Error)
    : IPresentableResult, IRichlyPresentable
{
    /// <inheritdoc />
    public PresentationView Present() => Session is null ? SessionDisplay.Missing(Error)
        : new PresentationView([new FieldsSection([PresentedField.Of("Session", Session.SessionId)]), SessionDisplay.Tail(Log)]);

    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe() => Error is not null
        ? [new("Session", Error)]
        : [new("Session", Session?.SessionId ?? "-"), new("Log", Log.Length == 0 ? "(empty)" : Log)];
}

/// <summary>Stops one managed process session and finishes the play session it was tracking.</summary>
[Command("re.cli/session.stop", Summary = "Stop a managed process session")]
public sealed class SessionStopCommand : ICommand<SessionStopInput, SessionStopOutput>
{
    private readonly IProcessSessions _sessions;
    private readonly IPlayStats _playStats;
    private readonly IPlayTracker _playTracker;
    private readonly IExternalPlaySessions? _externalSessions;

    /// <summary>Creates the command over the durable ledger and play-time tracker.</summary>
    public SessionStopCommand(
        IProcessSessions sessions,
        IPlayStats playStats,
        IPlayTracker playTracker,
        IExternalPlaySessions? externalSessions = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _playStats = playStats ?? throw new ArgumentNullException(nameof(playStats));
        _playTracker = playTracker ?? throw new ArgumentNullException(nameof(playTracker));
        _externalSessions = externalSessions;
    }

    /// <inheritdoc />
    public async Task<SessionStopOutput> HandleAsync(
        SessionStopInput input, IExecutionContext context, CancellationToken ct)
    {
        var session = _sessions.Find(input.Session);
        if (session is null)
        {
            if (_externalSessions is not null
                && await _externalSessions.StopAsync(input.Session, ct).ConfigureAwait(false))
            {
                return new SessionStopOutput(
                    new SessionRow(input.Session, null, "stopped", null, null),
                    true,
                    true,
                    null);
            }
            return new SessionStopOutput(null, false, false, $"No process session '{input.Session}'.");
        }

        var processId = session.ProcessId;
        await session.StopAsync(ct);
        var playFinished = false;
        if (processId is { } pid)
        {
            var running = await _playStats.RunningAsync(ct);
            var match = running.FirstOrDefault(item => item.ProcessId == pid);
            if (match is not null)
            {
                var endedAt = DateTimeOffset.UtcNow;
                var duration = endedAt - match.StartedAt;
                await _playTracker.FinishAsync(
                    match.SessionId,
                    new PlaySessionFinish(
                        PlaySessionStates.Stopped,
                        EndedAt: endedAt,
                        Duration: duration < TimeSpan.Zero ? TimeSpan.Zero : duration,
                        Error: null,
                        Started: true,
                        Successful: false),
                    CancellationToken.None);
                playFinished = true;
            }
        }

        return new SessionStopOutput(SessionRow.From(session), true, playFinished, null);
    }
}

/// <summary>Input for <see cref="SessionStopCommand"/>.</summary>
/// <param name="Session">The session id shown by <c>rl session list</c>.</param>
public sealed record SessionStopInput(
    [property: Argument("session", help: "The session id shown by 'rl session list'.")]
    string Session);

/// <summary>Output of <see cref="SessionStopCommand"/>.</summary>
/// <param name="Session">The stopped session, or null when the id is unknown.</param>
/// <param name="Stopped">Whether the stop request reached a session.</param>
/// <param name="PlaySessionFinished">Whether a matching running play session was closed.</param>
/// <param name="Error">Why the session could not be stopped.</param>
public sealed record SessionStopOutput(
    SessionRow? Session, bool Stopped, bool PlaySessionFinished, string? Error)
    : IPresentableResult
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        if (Session is null)
            return [new("Session", Error ?? "not found")];
        var fields = new List<ResultField>
        {
            new("Session", Session.SessionId),
            new("Process", Stopped ? "stopped" : "not stopped"),
            new("Play session", PlaySessionFinished ? "finished as stopped" : "unchanged"),
        };
        return fields;
    }
}

internal static class SessionDisplay
{
    internal static PresentationView Missing(string? error) => PresentationView.Detail("Process session", [
        PresentedField.Of("", error ?? "Session not found.", Emphasis.Warning),
        PresentedField.Of("Next", "rl session list"),
    ]);

    internal static FieldsSection Tail(string? text) => new([
        PresentedField.Of("", string.IsNullOrEmpty(text) ? "No output captured." : text),
    ]) { Title = "Log tail" };
}
