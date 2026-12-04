using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Re.Platform;

namespace Re.Platform.Local;

/// <summary>Host-owned process sessions with captured output, bounded retention and explicit stop.
/// The process starts once; the session survives in <see cref="List"/> until the host is disposed
/// so a command can still read the tail after exit.</summary>
public sealed class LocalProcessSessions : IProcessSessions, IAsyncDisposable
{
    private const int OutputLimit = 16 * 1024 * 1024;
    private readonly string _logRoot;
    private readonly ConcurrentDictionary<string, LocalProcessSession> _sessions =
        new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Creates the host over a directory for per-session logs.</summary>
    public LocalProcessSessions(string logRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logRoot);
        _logRoot = Path.GetFullPath(logRoot);
        Directory.CreateDirectory(_logRoot);
    }

    /// <inheritdoc />
    public Task<IProcessSession> StartAsync(
        ProcessSessionSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        var id = $"proc-{Guid.NewGuid():N}";
        var session = new LocalProcessSession(id, _logRoot, spec);
        if (!_sessions.TryAdd(id, session))
            throw new InvalidOperationException($"process session id '{id}' is already in use");
        return Task.FromResult<IProcessSession>(session);
    }

    /// <inheritdoc />
    public IReadOnlyList<IProcessSession> List() =>
        _sessions.Values.OrderBy(session => session.Id, StringComparer.Ordinal).ToArray();

    /// <inheritdoc />
    public IProcessSession? Find(string id) =>
        !string.IsNullOrWhiteSpace(id) && _sessions.TryGetValue(id, out var session)
            ? session
            : null;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var session in _sessions.Values)
            await session.DisposeAsync().ConfigureAwait(false);
    }
}

internal sealed class LocalProcessSession : IProcessSession
{
    private const int OutputLimit = 16 * 1024 * 1024;
    private readonly Process _process = new();
    private readonly string _logPath;
    private readonly Task<ProcessSessionResult> _completion;
    private readonly StringBuilder _tail = new();
    private readonly object _gate = new();
    private readonly long _startedAt = Stopwatch.GetTimestamp();
    private readonly IReadOnlyDictionary<string, string> _censor;
    private readonly StreamWriter _log;
    private readonly Task _stdout;
    private readonly Task _stderr;
    private int _disposed;

    public LocalProcessSession(string id, string logRoot, ProcessSessionSpec spec)
    {
        Id = id;
        _logPath = Path.Combine(logRoot, id + ".log");
        _censor = spec.Censor;
        _log = new StreamWriter(
            new FileStream(_logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
        };

        var start = new ProcessStartInfo
        {
            FileName = spec.Executable,
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in spec.Arguments)
            start.ArgumentList.Add(argument);
        if (spec.ScrubSensitiveEnvironment)
        {
            foreach (var name in start.Environment.Keys.ToArray())
                if (IsSensitive(name) && !spec.Environment.ContainsKey(name))
                    start.Environment.Remove(name);
        }
        foreach (var (name, value) in spec.Environment)
            start.Environment[name] = value;

        _process.StartInfo = start;
        try
        {
            if (!_process.Start())
            {
                _completion = Task.FromResult(new ProcessSessionResult(
                    Started: false, Successful: false, ExitCode: null,
                    Error: "the operating system declined to start the process",
                    Duration: Stopwatch.GetElapsedTime(_startedAt)));
                _stdout = Task.CompletedTask;
                _stderr = Task.CompletedTask;
                return;
            }
        }
        catch (Exception error) when (
            error is InvalidOperationException or System.ComponentModel.Win32Exception
                or IOException or UnauthorizedAccessException)
        {
            _completion = Task.FromResult(new ProcessSessionResult(
                Started: false, Successful: false, ExitCode: null,
                Error: Censor(error.Message), Duration: Stopwatch.GetElapsedTime(_startedAt)));
            _stdout = Task.CompletedTask;
            _stderr = Task.CompletedTask;
            return;
        }

        _stdout = PumpAsync(_process.StandardOutput, "out");
        _stderr = PumpAsync(_process.StandardError, "err");
        _completion = CompleteAsync();
    }

    public string Id { get; }
    public int? ProcessId => _process.Id is > 0 ? _process.Id : null;
    public bool HasExited => _completion.IsCompleted || _process.HasExited;
    public int? ExitCode => _completion.IsCompletedSuccessfully && _process.HasExited
        ? _process.ExitCode
        : null;
    public string? OutputPath => _logPath;

    public Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default) =>
        _completion.WaitAsync(ct);

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_completion.IsCompleted)
            return;
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It exited between the check and the kill.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The process is already gone or not ours; waiting below still gives one outcome.
        }
        await _completion.WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task<string> ReadOutputAsync(
        int maxChars = 64 * 1024, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxChars);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_tail.Length > 0)
            {
                var start = Math.Max(0, _tail.Length - maxChars);
                return _tail.ToString(start, _tail.Length - start);
            }
        }

        // The process may have written nothing yet; the captured file is still the durable copy.
        // A concurrently draining writer can briefly hold the file, so a transient failure yields
        // the empty tail rather than failing a status/log read.
        await _log.FlushAsync(ct).ConfigureAwait(false);
        try
        {
            await using var stream = new FileStream(
                _logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            var take = (int)Math.Min(length, maxChars);
            if (take == 0)
                return string.Empty;
            stream.Seek(-take, SeekOrigin.End);
            using var reader = new StreamReader(
                stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        await _stdout.ConfigureAwait(false);
        await _stderr.ConfigureAwait(false);
        await _log.DisposeAsync().ConfigureAwait(false);
        _process.Dispose();
    }

    private async Task<ProcessSessionResult> CompleteAsync()
    {
        try
        {
            await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            // Drain both pumps before closing the outcome so ReadOutputAsync sees the final tail.
            await _stdout.ConfigureAwait(false);
            await _stderr.ConfigureAwait(false);
            await _log.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            return new ProcessSessionResult(
                Started: true,
                Successful: _process.ExitCode == 0,
                ExitCode: _process.ExitCode,
                Error: _process.ExitCode == 0 ? null : $"process exited with code {_process.ExitCode}",
                Duration: Stopwatch.GetElapsedTime(_startedAt));
        }
        catch (Exception error) when (error is InvalidOperationException or IOException)
        {
            return new ProcessSessionResult(
                Started: true, Successful: false, ExitCode: null,
                Error: Censor(error.Message), Duration: Stopwatch.GetElapsedTime(_startedAt));
        }
    }

    private async Task PumpAsync(StreamReader reader, string stream)
    {
        var buffer = new char[4096];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), CancellationToken.None)
                .ConfigureAwait(false);
            if (read == 0)
                break;
            var text = Censor(new string(buffer, 0, read));
            lock (_gate)
            {
                _tail.Append(text);
                if (_tail.Length > OutputLimit)
                    _tail.Remove(0, _tail.Length - OutputLimit);
            }
            await _log.WriteAsync(text.AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
    }

    private string Censor(string value)
    {
        foreach (var (literal, replacement) in _censor)
            if (literal.Length > 0)
                value = value.Replace(literal, replacement, StringComparison.Ordinal);
        return value;
    }

    private static bool IsSensitive(string name)
    {
        string[] markers =
        [
            "PASSWORD", "PASSWD", "SECRET", "TOKEN", "CREDENTIAL", "API_KEY",
            "APIKEY", "PRIVATE_KEY", "ACCESS_KEY", "AUTH_KEY",
        ];
        foreach (var marker in markers)
            if (name.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}
