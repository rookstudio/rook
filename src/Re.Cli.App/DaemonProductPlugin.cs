using Re.LauncherHost;
using System.Reflection;
using Re.Abi;
using Re.Application;
using Re.Application.Operations;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.GameKit;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Surfaces the daemon lifecycle and operation attach as product commands. The daemon is
/// the launcher's own helper process, not a kernel-world effect, so this plugin holds no store or
/// journal — it only talks to a <see cref="DaemonGateway"/> over the socket.</summary>
internal sealed class DaemonProductPlugin(DaemonGateway daemon, bool machineReadable) : IPlugin
{
    internal static readonly PluginId Id = new("re.daemon");

    public void Configure(IPluginBuilder builder)
    {
        // The daemon reads its own in-flight ledger back after a restart through the component store,
        // so its record type must be registered in a plugin the daemon process loads.
        builder.Component<DaemonOperationRecord>();
        builder.Component<DaemonCommandHistoryRecord>();
        builder.Export<IDaemonOperations>(_ => new DaemonOperationsAdapter(daemon, machineReadable));
        builder.AddDaemonCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns daemon lifecycle and attach commands into round trips over the
/// <see cref="DaemonGateway"/>. Under <c>--json</c> a live attach does not tail: it returns the
/// first replayed snapshot (or an error/terminal status) and detaches, so the machine-readable path
/// is a single bounded result rather than a stream.</summary>
internal sealed class DaemonOperationsAdapter(DaemonGateway daemon, bool machineReadable)
    : IDaemonOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation, object input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            return operation switch
            {
                "daemon.start" => await StartAsync(ct),
                "daemon.stop" => await StopAsync(ct),
                "daemon.status" => await StatusAsync(ct),
                "daemon.cancel" when input is DaemonCancelInput value =>
                    await CancelAsync(value.Operation, ct),
                "daemon.probe" when input is DaemonProbeInput value =>
                    await DaemonBackground.SubmitAsync(
                        daemon,
                        machineReadable,
                        new DaemonRequest(
                            DaemonProtocol.Submit,
                            Kind: "probe",
                            Target: Math.Clamp(value.Seconds, 1, 60).ToString(
                                System.Globalization.CultureInfo.InvariantCulture)),
                        ct,
                        machineReadable ? null : new ConsoleOperationProgress(Console.Error)),
                "ops.list" => await ListAsync(ct),
                "attach" when input is AttachInput value =>
                    await AttachAsync(value.Operation, value.Follow, ct),
                _ => ProductCommandResult.Failure(
                    $"Daemon operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(ex.Message);
        }
    }

    private async Task<ProductCommandResult> StartAsync(CancellationToken ct)
    {
        var lifecycle = await daemon.StartAsync(ct);
        var message = lifecycle switch
        {
            DaemonLifecycle.AlreadyRunning => "already running",
            DaemonLifecycle.Started => "started",
            DaemonLifecycle.StartTimedOut => "did not come up in time",
            _ => lifecycle.ToString(),
        };
        var fields = new List<ResultField>
        {
            new("Daemon", message),
            new("Socket", daemon.SocketPath),
        };
        if (lifecycle is DaemonLifecycle.Started or DaemonLifecycle.AlreadyRunning
            && (await daemon.StatusAsync(ct)).Pid is { } pid)
        {
            fields.Add(new ResultField("Pid", pid.ToString()));
        }
        return new ProductCommandResult(lifecycle is not DaemonLifecycle.StartTimedOut, fields);
    }

    private async Task<ProductCommandResult> StopAsync(CancellationToken ct)
    {
        var lifecycle = await daemon.StopAsync(ct);
        if (lifecycle is DaemonLifecycle.StalePid)
        {
            return ProductCommandResult.Failure(
                "The daemon pid file is stale: it does not identify this launcher's process, so "
                + "nothing was signalled.");
        }
        var message = lifecycle switch
        {
            DaemonLifecycle.NotRunning => "not running",
            DaemonLifecycle.Stopped => "stopped",
            DaemonLifecycle.Signalled => "stopped (signalled)",
            _ => lifecycle.ToString(),
        };
        return ProductCommandResult.Success("Daemon", message);
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var status = await daemon.StatusAsync(ct);
        var fields = new List<ResultField>
        {
            new("Running", status.Listening ? "true" : "false"),
            new("Daemon", status.Listening ? "running" : "not running"),
            new("Socket", status.SocketPath),
        };
        if (status.Pid is { } pid)
            fields.Add(new ResultField(
                "Pid", status.PidAlive ? pid.ToString() : $"{pid} (stale)"));
        if (status.Listening)
        {
            fields.Add(new ResultField(
                "Version", status.DaemonVersion ?? "unknown (pre-handshake daemon)"));
            fields.Add(new ResultField(
                "Protocol",
                status.ProtocolVersion is { } protocol
                    ? protocol.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : "unknown"));
            var current = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3);
            if (status.DaemonVersion is { } running && current is { } launcher
                && !string.Equals(running, launcher, StringComparison.Ordinal))
            {
                fields.Add(new ResultField(
                    "Skew",
                    $"daemon {running} does not match launcher {launcher}; "
                    + "run `rl daemon stop` and start it again"));
            }
            else if (status.ProtocolCompatible == false)
            {
                fields.Add(new ResultField(
                    "Skew",
                    $"daemon protocol {status.ProtocolVersion} does not match "
                    + $"{DaemonProtocol.CurrentVersion}; run `rl daemon stop` and start it again"));
            }
        }
        // Asking whether the daemon runs is a successful read in both states: exit 0 lets a
        // script branch on the field instead of treating "not running" as an operation failure.
        var details = fields.Where(field => field.Label != "Running").Select(field =>
            PresentedField.Of(field.Label, field.Value, field.Label switch
            {
                "Daemon" => status.Listening ? Emphasis.Positive : Emphasis.Muted,
                "Skew" => Emphasis.Warning,
                "Pid" when !status.PidAlive => Emphasis.Warning,
                _ => Emphasis.Neutral,
            })).ToList();
        if (!details.Any(field => field.Label == "Skew"))
            details.Add(PresentedField.Of("Next", status.Listening ? "rl ops list" : "rl daemon start"));
        return new RichProductResult(
            true,
            fields,
            PresentationView.Detail("Background service", details),
            new LauncherDaemonStatusView(
                status.Listening,
                status.SocketPath,
                status.Pid,
                status.PidAlive));
    }

    private async Task<ProductCommandResult> CancelAsync(string operation, CancellationToken ct)
    {
        if (!await daemon.IsRunningAsync(ct))
            return ProductCommandResult.Failure(
                "The daemon is not running. Start it with `rl daemon start`.");
        if (!await daemon.CancelAsync(operation, ct))
            return ProductCommandResult.Failure($"No operation '{operation}' is hosted.");
        return ProductCommandResult.Success("Operation", $"{operation}: cancellation requested");
    }

    private static ProductCommandResult EmptyOperations(bool running) =>
        new RichProductResult(true, [new("Running", running ? "true" : "false"), new("Operations", "none")],
            PresentationView.Detail("Background operations", running
                ? [PresentedField.Of("", "The daemon is running. No operations are active.")]
                : [
                    PresentedField.Of("", "The daemon is stopped. No operations are active."),
                    PresentedField.Of("Next", "rl daemon start"),
                ]), new LauncherOperationListView([]));

    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        if (!await daemon.IsRunningAsync(ct))
            return EmptyOperations(running: false);

        var ops = new List<DaemonOpSummary>();
        await foreach (var frame in daemon.SendAsync(new DaemonRequest(DaemonProtocol.List), ct))
        {
            if (frame.Type == DaemonFrame.Error)
                return ProductCommandResult.Failure(frame.Message ?? "the daemon reported an error");
            if (frame.Ops is { } listed)
                ops.AddRange(listed);
        }

        if (ops.Count == 0)
            return EmptyOperations(running: true);

        var ordered = ops.OrderByDescending(op => op.StartedAt).ToList();
        // The flat fields stay the machine-readable and plain-text truth; the table below only adds
        // the coloured view a drawing surface prefers.
        var fields = ordered
            .Select(op => new ResultField(
                op.OperationId,
                $"{op.Status.ToLowerInvariant()} {Percent(op.Fraction)}"
                    + (op.Stage is { Length: > 0 } stage ? $" — {stage}" : string.Empty)))
            .ToList();
        var view = ProductPresentation.Table(
            $"Background operations ({ordered.Count})",
            [" ", "Operation", "Status", "Progress", "Stage"],
            ordered.Select(op =>
            {
                var (glyph, emphasis) = StatusStyle(op.Status);
                return new[]
                {
                    ProductPresentation.Cell(glyph, emphasis),
                    ProductPresentation.Cell(op.OperationId, Emphasis.Accent),
                    ProductPresentation.Cell(op.Status.ToLowerInvariant(), emphasis),
                    ProductPresentation.Cell(Percent(op.Fraction), Emphasis.Muted),
                    ProductPresentation.Cell(
                        op.Stage is { Length: > 0 } stage ? stage : null),
                };
            }));
        var payload = new LauncherOperationListView(
            ordered.Select(op => new LauncherOperationSummaryView(
                op.OperationId,
                op.Title,
                op.Status,
                op.Fraction,
                op.Stage,
                op.StartedAt.ToString("O"),
                op.CompletedAt?.ToString("O"))).ToArray());
        return new RichProductResult(true, fields, view, payload);
    }

    /// <summary>Renders a completion fraction as a whole-percent cell.</summary>
    private static string Percent(double fraction) =>
        $"{(int)Math.Round(Math.Clamp(fraction, 0, 1) * 100)}%";

    /// <summary>Maps an operation's status string to the glyph and emphasis a surface colours it by:
    /// a live or done operation reads positive/accent, a failed or recovery-needing one reads as a
    /// warning or failure, and a cancelled one fades to muted.</summary>
    private static (string Glyph, Emphasis Emphasis) StatusStyle(string status) =>
        status.ToLowerInvariant() switch
        {
            "succeeded" => ("●", Emphasis.Positive),
            "running" => ("●", Emphasis.Accent),
            "pending" => ("○", Emphasis.Info),
            "failed" => ("✗", Emphasis.Negative),
            "canceled" or "cancelled" => ("·", Emphasis.Muted),
            "recoveryrequired" => ("▲", Emphasis.Warning),
            _ => ("·", Emphasis.Neutral),
        };

    private async Task<ProductCommandResult> AttachAsync(
        string operationId,
        bool follow,
        CancellationToken ct)
    {
        if (!await daemon.IsRunningAsync(ct))
            return ProductCommandResult.Failure(
                "The daemon is not running. Start it with `rl daemon start`.");

        if (machineReadable && !follow)
        {
            await foreach (var frame in daemon.SendAsync(
                new DaemonRequest(DaemonProtocol.Attach, Id: operationId), ct))
            {
                if (frame.Type == DaemonFrame.Error)
                    return ProductCommandResult.Failure(
                        frame.Message ?? "the daemon reported an error");
                if (frame.Type == DaemonFrame.FinishedKind)
                {
                    return new ProductCommandResult(
                        string.Equals(frame.Status, "succeeded", StringComparison.OrdinalIgnoreCase),
                        [
                            new ResultField("Operation", operationId),
                            new ResultField("Status", frame.Status ?? "finished"),
                        ]);
                }
                if (frame.Progress is not { } snapshot)
                    continue;
                var fields = new List<ResultField>
                {
                    new("Operation", operationId),
                    new("Status", snapshot.Status.ToString()),
                };
                if (snapshot.Stage is { Length: > 0 } stage)
                    fields.Add(new ResultField("Stage", stage));
                return new ProductCommandResult(true, fields);
            }
            return ProductCommandResult.Failure(
                $"No operation '{operationId}' is hosted. See `rl ops list`.");
        }

        IProgress<OperationProgress> render = machineReadable
            ? new JsonOperationProgress(Console.Error)
            : new ConsoleOperationProgress(Console.Error);
        OperationProgress? last = null;
        string? finalStatus = null;
        var any = false;
        await foreach (var frame in daemon.SendAsync(
            new DaemonRequest(DaemonProtocol.Attach, Id: operationId), ct))
        {
            if (frame.Type == DaemonFrame.Error)
                return ProductCommandResult.Failure(frame.Message ?? "the daemon reported an error");
            if (frame.Type == DaemonFrame.LogKind && frame.Message is { Length: > 0 } message)
            {
                any = true;
                var level = LogLevelParser.TryParse(frame.Level, out var parsed)
                    ? parsed
                    : LogLevel.Unknown;
                LogStream.Write(Console.Error, new LogRecord(message, level), machineReadable);
                continue;
            }
            if (frame.Type == DaemonFrame.FinishedKind)
            {
                any = true;
                finalStatus = frame.Status;
                break;
            }
            if (frame.Progress is not { } snapshot)
                continue;
            any = true;
            last = snapshot;
            render.Report(snapshot);
        }

        if (!any)
            return ProductCommandResult.Failure(
                $"No operation '{operationId}' is hosted. See `rl ops list`.");
        var status = finalStatus
            ?? last?.Status.ToString()
            ?? "finished";
        return new ProductCommandResult(
            finalStatus is null
                || string.Equals(finalStatus, "succeeded", StringComparison.OrdinalIgnoreCase),
            [
                new ResultField("Operation", operationId),
                new ResultField("Status", status),
            ]);
    }
}
