using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Re.GameKit;

/// <summary>One non-shell child process. Output is bounded; a timeout kills the whole tree unless
/// the caller opted out.</summary>
public sealed record ToolRequest(
    string Program,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null,
    TimeSpan? Timeout = null,
    int OutputLimit = 64 * 1024,
    bool KillTree = true);

/// <summary>The bounded result of a tool invocation.</summary>
public sealed record ToolResult(
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    bool Truncated);

/// <summary>Runs install-time tools (Butler, tar, host scripts) without a shell. This is not the
/// kernel's game-process supervisor; it is for bounded setup work.</summary>
public sealed class ToolRunner
{
    /// <summary>Runs one program to completion or its timeout.</summary>
    public async Task<ToolResult> RunAsync(
        ToolRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Program);
        if (request.OutputLimit <= 0)
            throw new ArgumentOutOfRangeException(nameof(request), "OutputLimit must be positive.");

        var start = new ProcessStartInfo(request.Program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
            start.WorkingDirectory = request.WorkingDirectory;
        foreach (var argument in request.Arguments)
            start.ArgumentList.Add(argument);
        if (request.Environment is not null)
        {
            foreach (var pair in request.Environment)
                start.Environment[pair.Key] = pair.Value;
        }

        Process process;
        try
        {
            process = Process.Start(start)
                ?? throw new ToolException("The tool could not be started.");
        }
        catch (Exception exception) when (exception is Win32Exception
            or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            throw new ToolException($"The tool '{request.Program}' could not be started.", exception);
        }

        using (process)
        {
            var output = ReadBoundedAsync(process.StandardOutput, request.OutputLimit, ct);
            var error = ReadBoundedAsync(process.StandardError, request.OutputLimit, ct);
            using var deadline = request.Timeout is { } timeout
                ? new CancellationTokenSource(timeout)
                : null;
            using var linked = deadline is null
                ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                : CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            var timedOut = false;
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                timedOut = true;
                Kill(process, request.KillTree);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Kill(process, request.KillTree);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            var streams = await Task.WhenAll(output, error).ConfigureAwait(false);
            return new ToolResult(
                timedOut || process.HasExited ? process.ExitCode : null,
                streams[0].Text,
                streams[1].Text,
                timedOut,
                streams[0].Truncated || streams[1].Truncated);
        }
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(
        StreamReader reader,
        int limit,
        CancellationToken ct)
    {
        var builder = new StringBuilder(Math.Min(limit, 4096));
        var truncated = false;
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (builder.Length < limit)
            {
                var take = Math.Min(read, limit - builder.Length);
                builder.Append(buffer, 0, take);
                if (take < read)
                    truncated = true;
            }
            else
            {
                truncated = true;
            }
        }
        return (builder.ToString(), truncated);
    }

    private static void Kill(Process process, bool tree)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: tree);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or NotSupportedException or Win32Exception)
        {
            // The process vanished between the check and the kill.
        }
    }
}

/// <summary>A tool invocation could not start or complete.</summary>
public sealed class ToolException(string message, Exception? inner = null)
    : Exception(message, inner);
