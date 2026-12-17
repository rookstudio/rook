using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Sandbox.HostileRunner;

/// <summary>Direct real-host channel runner for the hostile managed worker fixture. It uses the
/// same planner, launch request, helper locator, executor and strict framed channel as the
/// launcher and existing probe, adds a bounded cancellation deadline, and reports one JSON
/// document so the Python qualification harness can classify terminal, refusal, protocol
/// rejection and cancellation outcomes.</summary>
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
    };

    private static async Task<int> Main(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine("hostile-runner: " + exception.Message);
            return 2;
        }

        try
        {
            return await RunAsync(options).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            WriteJson(new
            {
                schema = "rook.sandbox.hostile-host-run.v1",
                stage = "error",
                outcome = "error",
                detail = Bound(exception.GetType().Name + ": " + exception.Message, 512),
            });
            return 1;
        }
    }

    private static async Task<int> RunAsync(Options options)
    {
        var runtimeRoot = Path.GetFullPath(options.WorkerRoot);
        var executable = Path.Combine(runtimeRoot, "Re.Sandbox.Worker");
        if (!Directory.Exists(runtimeRoot) || !File.Exists(executable))
        {
            WriteJson(new
            {
                schema = "rook.sandbox.hostile-host-run.v1",
                stage = "input",
                outcome = "invalid",
                detail = "worker root or executable is missing",
            });
            return 2;
        }

        var profile = SandboxProfiles.LinuxX64ManagedV1;
        var readOnlyRoots = Directory.Exists("/usr")
            ? ImmutableArray.Create(Path.GetDirectoryName(runtimeRoot)!, "/usr")
            : ImmutableArray.Create(Path.GetDirectoryName(runtimeRoot)!);
        var request = new SandboxLaunchRequest(
            executable,
            runtimeRoot,
            readOnlyRoots,
            DotnetDiagnosticsEnvironment.CreateMinimal(runtimeRoot));
        var planned = LinuxSandboxPlanner.Plan(profile, request);
        if (!planned.IsAllowed || planned.Plan is null)
        {
            WriteJson(new
            {
                schema = "rook.sandbox.hostile-host-run.v1",
                stage = "plan",
                outcome = "refused",
                status = "PlanRefused",
                refusals = Refusals(planned.Refusals),
            });
            return 3;
        }

        var handshake = new SandboxHandshake(
            profile.Id,
            profile.Version,
            new string('a', 64),
            "hostile-invocation",
            "hostile-session");
        var executor = new SandboxExecutor(new SandboxHelperLocator(options.ReleaseRoot));
        using var cts = new CancellationTokenSource();
        if (options.CancelAfterMs > 0)
            cts.CancelAfter(options.CancelAfterMs);
        var result = await executor.ExecuteChannelAsync(
                planned.Plan,
                request,
                handshake,
                options.Operation,
                cts.Token)
            .ConfigureAwait(false);

        var terminalKind = result.Terminal?.Kind.ToString();
        var cancelledCode = result.Terminal?.Payload is SandboxCancelledPayload cancelled
            ? cancelled.Code
            : null;
        var unavailable = !result.Refusals.IsDefaultOrEmpty &&
            result.Refusals.Any(refusal => string.Equals(
                refusal.Code,
                SandboxRefusals.Unavailable,
                StringComparison.Ordinal));

        WriteJson(new
        {
            schema = "rook.sandbox.hostile-host-run.v1",
            stage = "execute",
            outcome = result.IsSuccess
                ? "success"
                : result.Status.ToString().ToLowerInvariant(),
            status = result.Status.ToString(),
            isSuccess = result.IsSuccess,
            exitCode = result.ExitCode,
            terminalKind,
            result = result.ResultValue,
            failureCode = result.FailureCode,
            failureMessage = result.FailureMessage,
            cancelledCode,
            protocolError = result.ProtocolError is null
                ? null
                : new
                {
                    code = result.ProtocolError.Code,
                    detail = Bound(result.ProtocolError.Detail ?? string.Empty, 512),
                },
            refusals = Refusals(result.Refusals),
            stderr = Bound(result.Stderr, 2048),
            stderrLength = result.Stderr.Length,
            stderrTruncated = result.StderrTruncated,
            durationMs = Math.Round(result.Duration.TotalMilliseconds, 3),
        });

        if (result.IsSuccess)
            return 0;
        return unavailable ? 3 : 1;
    }

    private static object[] Refusals(ImmutableArray<SandboxRefusal> refusals) =>
        refusals.IsDefaultOrEmpty
            ? []
            : refusals.Select(refusal => (object)new
            {
                code = refusal.Code,
                reason = refusal.Reason.ToString(),
                detail = Bound(refusal.Detail ?? string.Empty, 512),
            }).ToArray();

    private static string Bound(string value, int limit)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        var length = Math.Min(value.Length, limit);
        var builder = new System.Text.StringBuilder(length);
        for (var index = 0; index < length; index++)
        {
            var character = value[index];
            builder.Append(character < ' ' || character == '\u007f' ? ' ' : character);
        }

        return builder.ToString();
    }

    private static void WriteJson(object value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, Json));

    private sealed record Options(
        string ReleaseRoot,
        string WorkerRoot,
        string Operation,
        int CancelAfterMs)
    {
        internal static Options Parse(string[] args)
        {
            string? releaseRoot = null;
            string? workerRoot = null;
            string? operation = null;
            var cancelAfterMs = 0;
            for (var index = 0; index < args.Length; index++)
            {
                var arg = args[index];
                if (index + 1 >= args.Length)
                    throw new ArgumentException($"missing value after {arg}");
                var value = args[++index];
                switch (arg)
                {
                    case "--release-root":
                        releaseRoot = value;
                        break;
                    case "--worker-root":
                        workerRoot = value;
                        break;
                    case "--operation":
                        operation = value;
                        break;
                    case "--cancel-after-ms":
                        if (!int.TryParse(
                                value,
                                NumberStyles.None,
                                CultureInfo.InvariantCulture,
                                out cancelAfterMs) ||
                            cancelAfterMs < 0)
                            throw new ArgumentException("--cancel-after-ms must be a non-negative integer");
                        break;
                    default:
                        throw new ArgumentException($"unknown argument {arg}");
                }
            }

            if (string.IsNullOrWhiteSpace(releaseRoot))
                throw new ArgumentException("--release-root is required");
            if (string.IsNullOrWhiteSpace(workerRoot))
                throw new ArgumentException("--worker-root is required");
            if (string.IsNullOrWhiteSpace(operation))
                throw new ArgumentException("--operation is required");
            return new Options(releaseRoot, workerRoot, operation, cancelAfterMs);
        }
    }
}
