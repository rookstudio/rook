using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Sandbox.GamesRunner;

/// <summary>Direct real-host channel runner for the test-only games sandbox lab. It uses the
/// same planner, launch request, helper locator, executor and strict framed channel as the
/// launcher, accepts multiple read-only roots, adds /usr and the worker runtime parent, and
/// reports one JSON document for the Python harness.</summary>
internal static class Program
{
    private const string RunSchema = "rook.sandbox.games-host-run.v1";
    private const string WorkerExecutable = "Re.SandboxGames.Worker";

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
            Console.Error.WriteLine("games-host-runner: " + exception.Message);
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
                schema = RunSchema,
                stage = "error",
                outcome = "error",
                detail = Bound(exception.GetType().Name + ": " + exception.Message, 512),
            });
            return 1;
        }
    }

    private static async Task<int> RunAsync(Options options)
    {
        if (!Path.IsPathFullyQualified(options.RuntimeRoot) ||
            !Path.IsPathFullyQualified(options.ReleaseRoot))
        {
            WriteJson(new
            {
                schema = RunSchema,
                stage = "input",
                outcome = "invalid",
                detail = "runtime and release roots must be absolute paths",
            });
            return 2;
        }

        var runtimeRoot = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(options.RuntimeRoot));
        var executable = Path.Combine(runtimeRoot, WorkerExecutable);
        if (!Directory.Exists(runtimeRoot) || !File.Exists(executable))
        {
            WriteJson(new
            {
                schema = RunSchema,
                stage = "input",
                outcome = "invalid",
                detail = "runtime root or worker executable is missing",
            });
            return 2;
        }

        var runtimeParent = Path.GetDirectoryName(runtimeRoot);
        if (string.IsNullOrEmpty(runtimeParent))
        {
            WriteJson(new
            {
                schema = RunSchema,
                stage = "input",
                outcome = "invalid",
                detail = "worker runtime root has no parent directory",
            });
            return 2;
        }

        var roots = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in options.ReadOnlyRoots)
            roots.Add(root);
        if (Directory.Exists("/usr"))
            roots.Add("/usr");
        roots.Add(runtimeParent);

        var profile = SandboxProfiles.LinuxX64ManagedV1;
        var request = new SandboxLaunchRequest(
            executable,
            runtimeRoot,
            ImmutableArray.CreateRange(roots),
            DotnetDiagnosticsEnvironment.CreateMinimal(runtimeRoot));
        var planned = LinuxSandboxPlanner.Plan(profile, request);
        if (!planned.IsAllowed || planned.Plan is null)
        {
            WriteJson(new
            {
                schema = RunSchema,
                stage = "plan",
                outcome = "refused",
                status = "PlanRefused",
                refusals = Refusals(planned.Refusals),
            });
            return 3;
        }

        var suffix = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        var handshake = new SandboxHandshake(
            profile.Id,
            profile.Version,
            new string('a', 64),
            "games-invocation-" + suffix,
            "games-session-" + suffix);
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
            schema = RunSchema,
            stage = "execute",
            outcome = result.IsSuccess
                ? "success"
                : result.Status.ToString().ToLowerInvariant(),
            status = result.Status.ToString(),
            isSuccess = result.IsSuccess,
            unavailable,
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
        var builder = new StringBuilder(length);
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
        ImmutableArray<string> ReadOnlyRoots,
        string RuntimeRoot,
        string ReleaseRoot,
        string Operation,
        int CancelAfterMs)
    {
        internal static Options Parse(string[] args)
        {
            var readOnlyRoots = ImmutableArray.CreateBuilder<string>();
            string? runtimeRoot = null;
            string? releaseRoot = null;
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
                    case "--read-only-root":
                        readOnlyRoots.Add(value);
                        break;
                    case "--runtime-root":
                        runtimeRoot = value;
                        break;
                    case "--release-root":
                        releaseRoot = value;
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

            if (string.IsNullOrWhiteSpace(runtimeRoot))
                throw new ArgumentException("--runtime-root is required");
            if (string.IsNullOrWhiteSpace(releaseRoot))
                throw new ArgumentException("--release-root is required");
            if (string.IsNullOrWhiteSpace(operation))
                throw new ArgumentException("--operation is required");
            return new Options(
                readOnlyRoots.ToImmutable(),
                runtimeRoot,
                releaseRoot,
                operation,
                cancelAfterMs);
        }
    }
}
