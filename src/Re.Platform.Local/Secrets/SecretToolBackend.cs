using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Re.Platform.Local.Secrets;

internal sealed class SecretToolBackend : ISecretServiceBackend
{
    private const string ApplicationAttribute = "relauncher";
    private const int DiagnosticLimit = 32 * 1024;
    private const int OutputLimit = 1024 * 1024;
    private readonly string _command;

    public SecretToolBackend(string command = "secret-tool")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        _command = command;
    }

    public async Task StoreAsync(string id, string value, CancellationToken ct)
    {
        var result = await RunAsync(
            ["store", "--label=ReLauncher credential", "application", ApplicationAttribute,
                "id", id],
            value,
            ct).ConfigureAwait(false);
        EnsureSucceeded(result);
    }

    public async Task<string?> LookupAsync(string id, CancellationToken ct)
    {
        var result = await RunAsync(
            ["lookup", "application", ApplicationAttribute, "id", id],
            standardInput: null,
            ct).ConfigureAwait(false);
        if (result.ExitCode == 1 && !IsLocked(result.Error) && !IsUnavailable(result.Error))
            return null;

        EnsureSucceeded(result);
        if (result.OutputTruncated)
        {
            throw new SecretVaultUnavailableException(
                "Secret Service returned a secret larger than the supported limit.");
        }

        return RemoveTerminatingNewline(result.Output);
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct)
    {
        if (await LookupAsync(id, ct).ConfigureAwait(false) is null)
            return false;

        var result = await RunAsync(
            ["clear", "application", ApplicationAttribute, "id", id],
            standardInput: null,
            ct).ConfigureAwait(false);
        EnsureSucceeded(result);
        return true;
    }

    private async Task<CommandResult> RunAsync(
        IReadOnlyList<string> arguments,
        string? standardInput,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = new Process
        {
            StartInfo = CreateStartInfo(arguments, standardInput is not null),
        };

        try
        {
            if (!process.Start())
                throw Unavailable();
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            throw Unavailable(ex);
        }

        using var cancellation = ct.Register(static state => TryKill((Process)state!), process);
        var outputTask = ReadBoundedAsync(process.StandardOutput, OutputLimit);
        var errorTask = ReadBoundedAsync(process.StandardError, DiagnosticLimit);
        Exception? inputFailure = null;
        if (standardInput is not null)
        {
            try
            {
                await process.StandardInput.WriteLineAsync(standardInput.AsMemory(), ct)
                    .ConfigureAwait(false);
                await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                inputFailure = ex;
            }
            finally
            {
                process.StandardInput.Close();
            }
        }

        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false);
            throw;
        }

        var output = await outputTask.ConfigureAwait(false);
        var error = await errorTask.ConfigureAwait(false);
        if (inputFailure is not null && process.ExitCode == 0)
            throw Unavailable(inputFailure);
        return new CommandResult(
            process.ExitCode,
            output.Value,
            error.Value,
            output.Truncated);
    }

    private ProcessStartInfo CreateStartInfo(
        IReadOnlyList<string> arguments,
        bool redirectInput)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _command,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // A lookup passes no input, so its standard input is not redirected; setting the input
        // encoding in that case makes Process.Start throw instead of reaching secret-tool.
        if (redirectInput)
            startInfo.StandardInputEncoding = Encoding.UTF8;
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private static async Task<BoundedText> ReadBoundedAsync(StreamReader reader, int limit)
    {
        var retained = new StringBuilder(Math.Min(limit, 4096));
        var buffer = new char[4096];
        var truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            var available = limit - retained.Length;
            if (available > 0)
                retained.Append(buffer, 0, Math.Min(available, read));
            if (read > available)
                truncated = true;
        }

        return new BoundedText(retained.ToString(), truncated);
    }

    private static void EnsureSucceeded(CommandResult result)
    {
        if (result.ExitCode == 0)
            return;
        if (IsLocked(result.Error))
            throw new SecretVaultLockedException("The Secret Service collection is locked.");
        throw Unavailable();
    }

    private static bool IsLocked(string diagnostic) =>
        diagnostic.Contains("locked", StringComparison.OrdinalIgnoreCase)
        || diagnostic.Contains("islock", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnavailable(string diagnostic) =>
        diagnostic.Contains("D-Bus", StringComparison.OrdinalIgnoreCase)
        || diagnostic.Contains("dbus", StringComparison.OrdinalIgnoreCase)
        || diagnostic.Contains("connect", StringComparison.OrdinalIgnoreCase)
        || diagnostic.Contains("service", StringComparison.OrdinalIgnoreCase);

    private static string RemoveTerminatingNewline(string value)
    {
        if (value.EndsWith("\r\n", StringComparison.Ordinal))
            return value[..^2];
        return value.EndsWith('\n') ? value[..^1] : value;
    }

    private static SecretVaultUnavailableException Unavailable(Exception? inner = null) =>
        inner is null
            ? new SecretVaultUnavailableException("Linux Secret Service is unavailable.")
            : new SecretVaultUnavailableException("Linux Secret Service is unavailable.");

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process exited between the state check and the kill request.
        }
        catch (Win32Exception)
        {
            // Cancellation remains authoritative when the operating system already reaped the process.
        }
    }

    private sealed record BoundedText(string Value, bool Truncated);

    private sealed record CommandResult(
        int ExitCode,
        string Output,
        string Error,
        bool OutputTruncated);
}
