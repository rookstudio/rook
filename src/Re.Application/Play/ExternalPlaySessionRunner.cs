using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Platform;
using Re.Product;

namespace Re.Application.Play;

/// <summary>Tracks game sessions that the launcher does not supervise by observing a declared
/// process identity. Each watch is recorded as a hash-named JSON sidecar under the runtime watch
/// directory, so a restarted daemon can reconcile the same session. A process that was observed and
/// later disappears finishes as <see cref="PlaySessionStates.Exited"/>; a process never observed
/// before the grace window elapses finishes as <see cref="PlaySessionStates.Abandoned"/> without
/// adding play time, because no running evidence was ever captured.</summary>
public sealed class ExternalPlaySessionRunner : IExternalPlaySessions
{
    private const string NeverObservedError =
        "The watched external process was never observed.";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly IPlayTracker _tracker;
    private readonly IPlayStats _stats;
    private readonly IProcessQuery _processes;
    private readonly string _root;
    private readonly string _comparisonRoot;
    private readonly TimeProvider _time;

    /// <summary>Creates a runner over the shared play-time ledger, process query and durable watch
    /// directory.</summary>
    public ExternalPlaySessionRunner(
        IPlayTracker tracker,
        IPlayStats stats,
        IProcessQuery processes,
        string watchDirectory,
        TimeProvider? time = null)
    {
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _stats = stats ?? throw new ArgumentNullException(nameof(stats));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        ArgumentException.ThrowIfNullOrWhiteSpace(watchDirectory);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(watchDirectory));
        _comparisonRoot = _root;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Starts an external watch and returns its running session. The session is forced to
    /// <see cref="PlaySessionSources.External"/> and <see cref="PlayTrackingModes.External"/>, and
    /// its process evidence is persisted before the call returns.</summary>
    public async Task<PlaySession> BeginAsync(
        ExternalPlayWatch watch,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(watch);
        ArgumentNullException.ThrowIfNull(watch.Start);
        ArgumentException.ThrowIfNullOrWhiteSpace(watch.Start.GameId);
        if (!HasEvidence(watch.Evidence))
        {
            throw new ArgumentException(
                "An external play watch needs at least one process name or command-line identity.",
                nameof(watch));
        }

        var start = watch.Start with
        {
            Source = PlaySessionSources.External,
            Tracking = PlayTrackingModes.External,
        };
        var session = await _tracker.BeginAsync(start, ct).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(session);
        var state = new ExternalWatchState(
            session.SessionId,
            session.GameId,
            Names(watch.Evidence),
            CommandLines(watch.Evidence),
            watch.GracePeriod?.Ticks,
            session.StartedAt,
            Observed: false,
            MissingAt: null);
        try
        {
            await WriteStateAsync(state, ct).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await _tracker.FinishAsync(
                    session.SessionId,
                    new PlaySessionFinish(
                        PlaySessionStates.Abandoned,
                        EndedAt: _time.GetUtcNow(),
                        Duration: TimeSpan.Zero,
                        Error: "The external watch state could not be persisted.",
                        Started: false,
                        Successful: false),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The persistence failure is the authoritative error.
            }
            throw;
        }

        return session;
    }

    /// <summary>Stops one external session as <see cref="PlaySessionStates.Stopped"/> and removes
    /// its watch. Returns false when the session is unknown or already terminal.</summary>
    public async Task<bool> StopAsync(string sessionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ct.ThrowIfCancellationRequested();
        var path = StatePath(sessionId);
        ExternalWatchState? state = null;
        if (File.Exists(path))
        {
            state = await ReadStateAsync(path, ct).ConfigureAwait(false);
            if (state is not null
                && !string.Equals(state.SessionId, sessionId, StringComparison.Ordinal))
            {
                state = null;
            }
        }

        var session = await _stats.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
        if (session is null || !session.Running)
        {
            TryDelete(path);
            return false;
        }

        if (state is null
            && !string.Equals(session.Tracking, PlayTrackingModes.External, StringComparison.Ordinal))
        {
            return false;
        }

        var now = _time.GetUtcNow();
        var endedAt = now < session.StartedAt ? session.StartedAt : now;
        var finished = await _tracker.FinishAsync(
            sessionId,
            new PlaySessionFinish(
                PlaySessionStates.Stopped,
                EndedAt: endedAt,
                Duration: endedAt - session.StartedAt,
                ExitCode: null,
                Error: null,
                Started: true,
                Successful: false),
            ct).ConfigureAwait(false);
        TryDelete(path);
        return finished is not null;
    }

    /// <summary>Reconciles every persisted external watch: heartbeats a still-running process,
    /// enforces the optional grace window after it disappears, finalizes the session once and
    /// removes the watch. Returns how many sessions were finalized.</summary>
    public async Task<int> ReconcileAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(_root))
            return 0;

        IReadOnlyList<string> files;
        try
        {
            files = Directory.EnumerateFiles(_root, "*.json", SearchOption.TopDirectoryOnly)
                .ToArray();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        var finalized = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var state = await ReadStateAsync(file, ct).ConfigureAwait(false);
            if (state is null)
                continue;

            var session = await _stats.GetSessionAsync(state.SessionId, ct).ConfigureAwait(false);
            if (session is null
                || !session.Running
                || !string.Equals(session.Tracking, PlayTrackingModes.External, StringComparison.Ordinal))
            {
                TryDelete(file);
                continue;
            }

            var now = _time.GetUtcNow();
            if (IsFound(state))
            {
                await _tracker.HeartbeatAsync(state.SessionId, ct).ConfigureAwait(false);
                if (!state.Observed || state.MissingAt is not null)
                {
                    await WriteStateAsync(
                        state with { Observed = true, MissingAt = null }, ct).ConfigureAwait(false);
                }
                continue;
            }

            var grace = state.GracePeriodTicks is > 0
                ? TimeSpan.FromTicks(state.GracePeriodTicks.Value)
                : TimeSpan.Zero;
            if (grace > TimeSpan.Zero)
            {
                if (state.MissingAt is null)
                {
                    await WriteStateAsync(state with { MissingAt = now }, ct).ConfigureAwait(false);
                    continue;
                }
                if (now - state.MissingAt.Value < grace)
                    continue;
            }

            var endedAt = now < session.StartedAt ? session.StartedAt : now;
            if (state.Observed)
            {
                await _tracker.FinishAsync(
                    state.SessionId,
                    new PlaySessionFinish(
                        PlaySessionStates.Exited,
                        EndedAt: endedAt,
                        Duration: endedAt - session.StartedAt,
                        ExitCode: null,
                        Error: null,
                        Started: true,
                        Successful: true),
                    ct).ConfigureAwait(false);
            }
            else
            {
                await _tracker.FinishAsync(
                    state.SessionId,
                    new PlaySessionFinish(
                        PlaySessionStates.Abandoned,
                        EndedAt: endedAt,
                        Duration: TimeSpan.Zero,
                        ExitCode: null,
                        Error: NeverObservedError,
                        Started: false,
                        Successful: false),
                    ct).ConfigureAwait(false);
            }
            TryDelete(file);
            finalized++;
        }

        return finalized;
    }

    private bool IsFound(ExternalWatchState state)
    {
        var evidence = new ProcessQuerySpec(
            state.Names ?? [],
            state.CommandLines is { Length: > 0 } lines
                ? lines.Select(line => new ProcessCommandLineMatch(
                    line.ProcessNames ?? [],
                    line.Arguments ?? [])).ToArray()
                : null);
        var result = _processes.Find(evidence);
        return result is not null && result.Running;
    }

    private async Task WriteStateAsync(ExternalWatchState state, CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        var destination = StatePath(state.SessionId);
        var temporary = Path.Combine(
            _root, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state, Json);
            await File.WriteAllBytesAsync(temporary, bytes, ct).ConfigureAwait(false);
            RestrictToUser(temporary);
            File.Move(temporary, destination, overwrite: true);
            RestrictToUser(destination);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private async Task<ExternalWatchState?> ReadStateAsync(string path, CancellationToken ct)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            var state = JsonSerializer.Deserialize<ExternalWatchState>(bytes, Json);
            if (state is null || string.IsNullOrWhiteSpace(state.SessionId))
                return null;
            return state;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException
                or NotSupportedException)
        {
            return null;
        }
    }

    private string StatePath(string sessionId)
    {
        var bytes = Encoding.UTF8.GetBytes(sessionId);
        var key = Convert.ToHexString(SHA256.HashData(bytes))[..32].ToLowerInvariant();
        var path = Path.GetFullPath(Path.Combine(_root, key + ".json"));
        var directory = Path.GetDirectoryName(path);
        if (!string.Equals(
            directory,
            _comparisonRoot,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The external watch path escaped its directory.");
        }
        return path;
    }

    private static bool HasEvidence(ProcessQuerySpec? evidence) =>
        evidence is not null
        && ((evidence.Names is not null
                && evidence.Names.Any(name => !string.IsNullOrWhiteSpace(name)))
            || (evidence.CommandLines is not null
                && evidence.CommandLines.Any(line => line is not null
                    && line.ProcessNames is not null
                    && line.ProcessNames.Any(name => !string.IsNullOrWhiteSpace(name)))));

    private static string[] Names(ProcessQuerySpec evidence) =>
        evidence.Names?
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .ToArray()
        ?? [];

    private static WatchCommandLine[]? CommandLines(ProcessQuerySpec evidence)
    {
        if (evidence.CommandLines is not { Count: > 0 } lines)
            return null;
        var mapped = lines
            .Where(line => line is not null
                && line.ProcessNames is not null
                && line.ProcessNames.Any(name => !string.IsNullOrWhiteSpace(name)))
            .Select(line => new WatchCommandLine(
                line.ProcessNames
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                line.Arguments?.ToArray() ?? []))
            .ToArray();
        return mapped.Length == 0 ? null : mapped;
    }

    private static void RestrictToUser(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

internal sealed record ExternalWatchState(
    string SessionId,
    string GameId,
    string[] Names,
    WatchCommandLine[]? CommandLines,
    long? GracePeriodTicks,
    DateTimeOffset StartedAt,
    bool Observed,
    DateTimeOffset? MissingAt);

internal sealed record WatchCommandLine(string[] ProcessNames, string[] Arguments);
