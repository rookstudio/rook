using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Re.Platform;

namespace Re.Platform.Local;

/// <summary>What a launch of one Java executable reported, before the probe turns it into a
/// <see cref="JavaRuntimeInfo"/>.</summary>
internal readonly record struct JavaProbeResult(string? Output, string? Failure);

/// <summary>Probes a Java executable with <c>-version</c>, one bounded process start and no shell.
/// The version parser and the process start are injectable so a game-facing test never needs a
/// real JVM.</summary>
public sealed partial class JavaVersionProbe : IJavaRuntimeProbe
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(1);

    private readonly TimeSpan _timeout;
    private readonly Func<string, CancellationToken, Task<JavaProbeResult>> _runAsync;

    /// <summary>Creates a probe that starts the executable for real.</summary>
    public JavaVersionProbe(TimeSpan? timeout = null)
    {
        _timeout = timeout ?? DefaultTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_timeout, TimeSpan.Zero);
        _runAsync = StartAndReadAsync;
    }

    /// <summary>Creates a probe over a supplied process start; tests use this instead of a JVM.</summary>
    internal JavaVersionProbe(
        TimeSpan timeout,
        Func<string, CancellationToken, Task<JavaProbeResult>> runAsync)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(runAsync);
        _timeout = timeout;
        _runAsync = runAsync;
    }

    /// <inheritdoc />
    public async Task<JavaRuntimeInfo> InspectAsync(
        string executable,
        int minimumMajor,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumMajor);

        if (!File.Exists(executable))
        {
            return new JavaRuntimeInfo(
                executable, false, false, null, "Java executable was not found.");
        }

        var result = await _runAsync(executable, ct).ConfigureAwait(false);
        if (result.Failure is { } failure)
            return new JavaRuntimeInfo(executable, true, false, null, failure);
        if (string.IsNullOrWhiteSpace(result.Output))
        {
            return new JavaRuntimeInfo(
                executable, true, false, null, "Java exited without reporting a version.");
        }

        var major = ParseMajor(result.Output);
        if (major is null)
        {
            return new JavaRuntimeInfo(
                executable, true, false, null, "Java returned output this probe does not understand.");
        }

        var compatible = major.Value >= minimumMajor;
        return new JavaRuntimeInfo(
            executable,
            true,
            compatible,
            major,
            compatible
                ? $"Java {major.Value}"
                : $"Java {major.Value} is older than the required Java {minimumMajor}.");
    }

    /// <summary>Extracts the feature version from <c>java -version</c> output, mapping the legacy
    /// <c>1.8.0</c> shape to <c>8</c>. Returns null when no quoted version is present.</summary>
    internal static int? ParseMajor(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var match = VersionPattern().Match(output);
        if (!match.Success)
            return null;

        var components = match.Groups["version"].Value.Split('.', '_', '-', '+');
        if (!TryParseComponent(components[0], out var first) || first <= 0)
            return null;
        if (first == 1
            && components.Length > 1
            && TryParseComponent(components[1], out var legacy)
            && legacy > 0)
        {
            return legacy;
        }

        return first;
    }

    private static bool TryParseComponent(string? value, out int parsed) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed);

    private async Task<JavaProbeResult> StartAndReadAsync(
        string executable,
        CancellationToken ct)
    {
        Process? started;
        try
        {
            started = Process.Start(new ProcessStartInfo(executable)
            {
                ArgumentList = { "-version" },
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception exception) when (exception is Win32Exception
            or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return new JavaProbeResult(null, "Java executable could not be started.");
        }

        if (started is null)
            return new JavaProbeResult(null, "Java executable could not be started.");

        using var process = started;
        // Both pipes drain concurrently so a chatty JVM cannot fill one and deadlock. The drains
        // deliberately ignore the probe token so a kill can still read what the JVM wrote.
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var deadline = new CancellationTokenSource(_timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, ct);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Kill(process);
            await DrainAsync(stdout, stderr).ConfigureAwait(false);
            return new JavaProbeResult(null, "Java did not answer within the probe timeout.");
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            await DrainAsync(stdout, stderr).ConfigureAwait(false);
            throw;
        }

        string[] streams;
        try
        {
            streams = await Task.WhenAll(stdout, stderr)
                .WaitAsync(_timeout, ct)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Kill(process);
            await DrainAsync(stdout, stderr).ConfigureAwait(false);
            return new JavaProbeResult(null, "Java did not answer within the probe timeout.");
        }

        return new JavaProbeResult(streams[0] + "\n" + streams[1], null);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or NotSupportedException or Win32Exception)
        {
            // The process vanished between the check and the kill; nothing is left to stop.
        }
    }

    private static async Task DrainAsync(Task<string> stdout, Task<string> stderr)
    {
        try
        {
            await Task.WhenAll(stdout, stderr).WaitAsync(DrainGrace).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is TimeoutException
            or OperationCanceledException or IOException or InvalidOperationException)
        {
            Observe(stdout);
            Observe(stderr);
        }
    }

    private static void Observe(Task task) =>
        _ = task.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    [GeneratedRegex("version\\s+\"(?<version>[^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
