using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Respect.CommandLine;

namespace Re.Cli;

/// <summary>Runs a module command in a fresh launcher process.
///
/// The host still owns the command declaration, parsing, help and completion; only execution
/// crosses the process boundary. That keeps the descriptor surface typed while a module's command
/// side effects, working directory and lifetime stay outside the host. The worker is the same
/// executable with <c>RL_MODULE_WORKER=1</c>, so it loads modules normally and disables its own
/// isolation branch instead of recursing.</summary>
public sealed class IsolatedCommandInvoker : ICommandInvoker
{
    /// <summary>The invocation target a contribution declares when it executes in a worker.</summary>
    public const string Target = "rl-isolated";

    /// <summary>The stable diagnostic code for a worker that could not start or answer.</summary>
    public const string FailureCode = "RL3001";

    private readonly string _executable;
    private readonly ImmutableArray<string> _argumentsPrefix;

    /// <summary>Creates an invoker over <paramref name="executable"/>. <paramref name="argumentsPrefix"/>
    /// carries the entry assembly path when the host itself is running under the <c>dotnet</c>
    /// driver.</summary>
    public IsolatedCommandInvoker(
        string executable,
        IReadOnlyList<string>? argumentsPrefix = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        _executable = executable;
        _argumentsPrefix = argumentsPrefix is null
            ? []
            : [.. argumentsPrefix.Where(argument => argument is not null)];
    }

    /// <inheritdoc />
    public bool CanInvoke(CommandId commandId, string invocationTarget) =>
        string.Equals(invocationTarget, Target, StringComparison.Ordinal);

    /// <inheritdoc />
    public async ValueTask<CommandResult> InvokeAsync(
        CommandContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var start = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
        };
        foreach (var argument in _argumentsPrefix)
            start.ArgumentList.Add(argument);
        foreach (var argument in context.RawArguments)
            start.ArgumentList.Add(argument);
        start.Environment["RL_MODULE_WORKER"] = "1";
        start.Environment["RL_MODULE_WORKER_QUIET"] = "1";

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
            {
                return Failure($"The launcher worker '{_executable}' did not start.");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Failure($"The launcher worker '{_executable}' could not start: {exception.Message}");
        }

        using var cancellation = cancellationToken.Register(() => TryKill(process));

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var stdoutTask = PumpAsync(
            process.StandardOutput, stdout, context.Output, standardOutput: true);
        var stderrTask = PumpAsync(
            process.StandardError, stderr, context.Output, standardOutput: false);

        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
                TryKill(process);
        }

        if (cancellationToken.IsCancellationRequested)
            throw new OperationCanceledException(cancellationToken);

        var exitCode = process.ExitCode;
        if (!context.Output.IsMachineReadable)
            return CommandResult.FromExitCode(exitCode);

        return ReadEnvelope(context, stdout.ToString(), stderr.ToString(), exitCode);
    }

    private static async Task PumpAsync(
        StreamReader reader,
        StringBuilder buffer,
        IOutput output,
        bool standardOutput)
    {
        var chunk = new char[4096];
        while (true)
        {
            var read = await reader.ReadAsync(chunk).ConfigureAwait(false);
            if (read == 0)
                return;

            var text = new string(chunk, 0, read);
            buffer.Append(text);
            if (output.IsMachineReadable)
                continue;

            if (standardOutput)
                output.Write(text);
            else
                output.WriteError(text);
        }
    }

    private static CommandResult ReadEnvelope(
        CommandContext context,
        string stdout,
        string stderr,
        int exitCode)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            var detail = string.IsNullOrWhiteSpace(stderr)
                ? "it produced no output"
                : stderr.Trim();
            return new CommandResult
            {
                ExitCode = exitCode == 0 ? 1 : exitCode,
                Diagnostics =
                [
                    Diagnostic.Error(FailureCode,
                        $"The launcher worker returned no JSON envelope: {detail}"),
                ],
            };
        }

        try
        {
            using var document = JsonDocument.Parse(stdout);
            var root = document.RootElement;

            if (root.TryGetProperty("data", out var data) && data.ValueKind is not JsonValueKind.Null)
                context.Output.SetData(JsonNode.Parse(data.GetRawText()));

            if (root.TryGetProperty("diagnostics", out var diagnostics)
                && diagnostics.ValueKind is JsonValueKind.Array)
            {
                var parsed = JsonSerializer.Deserialize(
                    diagnostics.GetRawText(), CommandModelJson.DiagnosticListTypeInfo);
                if (!parsed.IsDefaultOrEmpty)
                {
                    foreach (var diagnostic in parsed)
                        context.Output.WriteDiagnostic(diagnostic);
                }
            }

            return CommandResult.FromExitCode(exitCode);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            var detail = string.IsNullOrWhiteSpace(stderr)
                ? exception.Message
                : $"{exception.Message}: {stderr.Trim()}";
            return new CommandResult
            {
                ExitCode = exitCode == 0 ? 1 : exitCode,
                Diagnostics =
                [
                    Diagnostic.Error(FailureCode,
                        $"The launcher worker returned an unreadable JSON envelope: {detail}"),
                ],
            };
        }
    }

    private static CommandResult Failure(string message) => new()
    {
        ExitCode = 1,
        Diagnostics = [Diagnostic.Error(FailureCode, message)],
    };

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            // The worker exited between the check and the kill; nothing is left to stop.
        }
    }
}
