using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Re.Host.Sandbox;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;

namespace Re.SandboxProbe;

/// <summary>Host-side qualification probe for the real helper + worker channel. It uses the same
/// planner, executor and strict codec as the launcher, reports one JSON document and exits 0 only
/// when the confined worker returned a terminal result.</summary>
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
    };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "harness", StringComparison.Ordinal))
            return await HarnessMode.RunAsync(args[1..]).ConfigureAwait(false);

        var options = Options.Parse(args);
        if (options.Error is not null)
        {
            Console.Error.WriteLine("sandbox-probe: " + options.Error);
            return 2;
        }

        if (!Directory.Exists(options.ReleaseRoot) || !Directory.Exists(options.WorkerRoot))
        {
            Console.Error.WriteLine("sandbox-probe: release root or worker root does not exist");
            return 2;
        }

        var profile = SandboxProfiles.LinuxX64ManagedV1;
        var runtimeRoot = Path.GetFullPath(options.WorkerRoot);
        var executable = Path.Combine(runtimeRoot, "Re.Sandbox.Worker");
        if (!File.Exists(executable))
        {
            Console.Error.WriteLine(
                $"sandbox-probe: worker executable is missing at {executable}");
            return 2;
        }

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
            WriteResult(new
            {
                schema = "rook.sandbox.probe.v1",
                outcome = "unavailable",
                stage = "plan",
                refusals = Refusals(planned.Refusals),
            });
            return ExitUnavailable(planned.Refusals);
        }

        var handshake = new SandboxHandshake(
            profile.Id,
            profile.Version,
            new string('a', 64),
            "probe-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            "probe-session");
        var executor = new SandboxExecutor(new SandboxHelperLocator(options.ReleaseRoot));
        var result = await executor.ExecuteChannelAsync(
            planned.Plan,
            request,
            handshake,
            options.Operation,
            CancellationToken.None).ConfigureAwait(false);

        WriteResult(new
        {
            schema = "rook.sandbox.probe.v1",
            outcome = result.IsSuccess ? "qualified" : "refused",
            stage = "execute",
            status = result.Status.ToString(),
            exitCode = result.ExitCode,
            durationMs = Math.Round(result.Duration.TotalMilliseconds, 3),
            result = result.ResultValue,
            protocolError = result.ProtocolError is null
                ? null
                : new { code = result.ProtocolError.Code, detail = result.ProtocolError.Detail },
            refusals = Refusals(result.Refusals),
            stderr = result.Stderr.Length > 512 ? result.Stderr[..512] : result.Stderr,
        });

        if (result.IsSuccess)
            return 0;
        return ExitUnavailable(result.Refusals);
    }

    private static int ExitUnavailable(ImmutableArray<SandboxRefusal> refusals)
    {
        var unavailable = !refusals.IsDefaultOrEmpty
            && refusals.Any(refusal =>
                string.Equals(refusal.Code, SandboxRefusals.Unavailable, StringComparison.Ordinal));
        return unavailable ? 3 : 1;
    }

    private static object[] Refusals(ImmutableArray<SandboxRefusal> refusals) =>
        refusals.IsDefaultOrEmpty
            ? []
            : refusals.Select(refusal => (object)new
            {
                code = refusal.Code,
                reason = refusal.Reason.ToString(),
                detail = refusal.Detail,
            }).ToArray();

    private static void WriteResult(object value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, Json));

    private sealed record Options(string ReleaseRoot, string WorkerRoot, string Operation, string? Error)
    {
        internal static Options Parse(string[] args)
        {
            string? releaseRoot = null;
            string? workerRoot = null;
            var operation = "worker.echo@1:6869";
            for (var index = 0; index < args.Length; index++)
            {
                var arg = args[index];
                string? Next(out string? error)
                {
                    error = null;
                    if (index + 1 >= args.Length)
                    {
                        error = $"missing value after {arg}";
                        return null;
                    }

                    index++;
                    return args[index];
                }

                switch (arg)
                {
                    case "--release-root":
                        releaseRoot = Next(out var e1);
                        if (e1 is not null)
                            return new(string.Empty, string.Empty, operation, e1);
                        break;
                    case "--worker-root":
                        workerRoot = Next(out var e2);
                        if (e2 is not null)
                            return new(string.Empty, string.Empty, operation, e2);
                        break;
                    case "--operation":
                        var value = Next(out var e3);
                        if (e3 is not null)
                            return new(string.Empty, string.Empty, operation, e3);
                        operation = value!;
                        break;
                    case "-h":
                    case "--help":
                        return new(
                            string.Empty,
                            string.Empty,
                            operation,
                            "usage: Re.SandboxProbe --release-root DIR --worker-root DIR [--operation ID]");
                    default:
                        return new(string.Empty, string.Empty, operation, $"unknown argument {arg}");
                }
            }

            if (string.IsNullOrWhiteSpace(releaseRoot))
                return new(string.Empty, string.Empty, operation, "--release-root is required");
            if (string.IsNullOrWhiteSpace(workerRoot))
                return new(string.Empty, string.Empty, operation, "--worker-root is required");
            return new(releaseRoot, workerRoot, operation, null);
        }
    }
}
