using System.Globalization;
using Re.Abi;
using Re.Application;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.GameKit;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Surfaces the daemon lifecycle and operation attach as product commands. The daemon is
/// the launcher's own helper process, not a kernel-world effect, so this plugin holds no store or
/// journal — it talks to the running daemon through the typed client.</summary>
internal sealed class DaemonProductPlugin(
    IApplicationApi api, IDaemonControl control, bool machineReadable) : IPlugin
{
    internal static readonly PluginId Id = new("re.daemon");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IDaemonOperations>(
            _ => new DaemonOperationsAdapter(api, control, machineReadable));
        builder.AddDaemonCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns daemon lifecycle and attach commands into typed client calls. A non-follow
/// JSON attach returns one bounded snapshot; every other attach streams progress/log events and
/// ends with the terminal result on standard output. Detaching never cancels the operation.</summary>
internal sealed class DaemonOperationsAdapter(
    IApplicationApi api, IDaemonControl control, bool machineReadable) : IDaemonOperations
{
    private const int OperationsPageSize = 200;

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
        var lifecycle = await control.StartAsync(ct);
        var message = lifecycle switch
        {
            DaemonLifecycle.AlreadyRunning => "already running",
            DaemonLifecycle.Started => "started",
            DaemonLifecycle.StartTimedOut => "did not come up in time",
            DaemonLifecycle.RestartRequired =>
                "restart required: the daemon answers with an incompatible protocol; "
                + "run `rl daemon stop` and start it again",
            _ => lifecycle.ToString(),
        };
        var succeeded = lifecycle is DaemonLifecycle.Started or DaemonLifecycle.AlreadyRunning;
        var status = await control.GetStatusAsync(ct);
        var fields = new List<ResultField>
        {
            new("Daemon", message),
            new("Socket", status.Endpoint),
        };
        var payloadPid = succeeded ? status.Pid : null;
        if (payloadPid is { } pid)
            fields.Add(new ResultField("Pid", pid.ToString(CultureInfo.InvariantCulture)));
        var result = new ProductCommandResult(
            succeeded,
            fields,
            new DaemonLifecyclePayload(message, status.Endpoint, payloadPid));
        return succeeded
            ? result
            : result with { Error = new ProductError("daemon.start-failed", message) };
    }

    private async Task<ProductCommandResult> StopAsync(CancellationToken ct)
    {
        var lifecycle = await control.StopAsync(graceSeconds: 10, cancelActive: false, ct);
        if (lifecycle is DaemonLifecycle.StalePid)
        {
            return ProductCommandResult.Failure(
                "The daemon pid file is stale: it does not identify this launcher's process, so "
                + "nothing was signalled.");
        }
        if (lifecycle is DaemonLifecycle.RestartRequired)
        {
            return ProductCommandResult.Failure(
                "The daemon at the endpoint speaks an incompatible protocol and no verified pid "
                + "could be signalled; stop it manually and run `rl daemon start`.");
        }
        var message = lifecycle switch
        {
            DaemonLifecycle.NotRunning => "not running",
            DaemonLifecycle.Stopped => "stopped",
            DaemonLifecycle.Signalled => "stopped (signalled)",
            _ => null,
        };
        return message is null
            ? ProductCommandResult.Failure($"The daemon stop returned '{lifecycle}'.")
            : new ProductCommandResult(
                true,
                [new ResultField("Daemon", message)],
                new DaemonLifecyclePayload(message));
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var status = await control.GetStatusAsync(ct);
        var fields = new List<ResultField>
        {
            new("Running", status.Listening ? "true" : "false"),
            new("Daemon", status.Listening ? "running" : "not running"),
            new("Socket", status.Endpoint),
        };
        if (status.Pid is { } pid)
        {
            fields.Add(new ResultField(
                "Pid",
                status.PidAlive
                    ? pid.ToString(CultureInfo.InvariantCulture)
                    : $"{pid} (stale)"));
        }
        string? skew = null;
        string? version = null;
        string? protocol = null;
        if (status.Listening)
        {
            var snapshot = status.Snapshot;
            version = snapshot?.DaemonVersion ?? "unknown (incompatible daemon)";
            protocol = snapshot is { } reported
                ? reported.WireVersion.ToString(CultureInfo.InvariantCulture)
                : "unknown";
            fields.Add(new ResultField("Version", version));
            fields.Add(new ResultField("Protocol", protocol));
            if (status.IncompatibleReason is { } reason)
                skew = IncompatibleMessage(reason);
            else if (snapshot is null)
                skew = "The daemon did not report a status snapshot; run `rl daemon stop` and start it again.";
            else
                skew = SkewReason(snapshot);
            if (skew is not null)
                fields.Add(new ResultField("Skew", skew));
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
        if (skew is null)
            details.Add(PresentedField.Of("Next", status.Listening ? "rl ops list" : "rl daemon start"));
        return new RichProductResult(
            true,
            fields,
            PresentationView.Detail("Background service", details),
            new LauncherDaemonStatusView(
                status.Listening,
                status.Endpoint,
                status.Pid,
                status.PidAlive)
            {
                Version = version,
                Protocol = protocol,
                Skew = skew,
            });
    }

    private static string? SkewReason(DaemonStatusSnapshot snapshot)
    {
        var launcher = LauncherIdentity.Version();
        if (!string.Equals(snapshot.DaemonVersion, launcher, StringComparison.Ordinal))
        {
            return $"daemon {snapshot.DaemonVersion} does not match launcher {launcher}; "
                + "run `rl daemon stop` and start it again";
        }
        var contract = ModuleContract.Version.ToString(CultureInfo.InvariantCulture);
        if (!string.Equals(snapshot.ModuleContractVersion, contract, StringComparison.Ordinal))
        {
            return $"daemon module contract {snapshot.ModuleContractVersion} does not match "
                + $"{contract}; run `rl daemon stop` and start it again";
        }
        if (snapshot.WireVersion != DaemonWire.WireVersion)
        {
            return $"daemon protocol {snapshot.WireVersion} does not match {DaemonWire.WireVersion}; "
                + "run `rl daemon stop` and start it again";
        }
        if (snapshot.ApiMajor != ApplicationApiVersion.Major)
        {
            return $"daemon API {snapshot.ApiMajor} does not match {ApplicationApiVersion.Major}; "
                + "run `rl daemon stop` and start it again";
        }
        return null;
    }

    private async Task<ProductCommandResult> CancelAsync(string operation, CancellationToken ct)
    {
        var status = await control.GetStatusAsync(ct);
        if (!status.Listening)
        {
            return ProductCommandResult.Failure(
                "The daemon is not running. Start it with `rl daemon start`.");
        }
        if (status.IncompatibleReason is not null || status.Snapshot is null)
            return ProductCommandResult.Failure(IncompatibleMessage(status));
        try
        {
            var result = await api.CancelOperationAsync(operation, ct);
            if (result.Accepted)
            {
                return new ProductCommandResult(
                    true,
                    [
                        new ResultField("Operation", operation),
                        new ResultField("Status", "cancellation requested"),
                    ],
                    new DaemonOperationPayload(operation, "cancellation-requested"));
            }
            if (string.Equals(result.Code, ApiErrorCodes.OperationFinished, StringComparison.Ordinal))
            {
                return ProductCommandResult.Failure(
                    result.Message ?? $"Operation '{operation}' has already finished.");
            }
            if (string.Equals(result.Code, ApiErrorCodes.OperationNotFound, StringComparison.Ordinal))
                return ProductCommandResult.Failure($"No operation '{operation}' is hosted.");
            return ProductCommandResult.Failure(
                result.Message ?? $"No operation '{operation}' is hosted.");
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.OperationNotFound)
        {
            return ProductCommandResult.Failure($"No operation '{operation}' is hosted.");
        }
        catch (ApiException exception) when (
            exception.Error.Code is DaemonErrorCodes.RestartRequired
                or DaemonErrorCodes.ProtocolMismatch
                or DaemonErrorCodes.ApiIncompatible
                or DaemonErrorCodes.ModuleContractMismatch)
        {
            return ProductCommandResult.Failure(IncompatibleMessage(exception.Error.Code));
        }
        catch (ApiException exception) when (
            exception.Error.Code is DaemonErrorCodes.Unavailable
                or DaemonErrorCodes.ConnectionClosed)
        {
            return ProductCommandResult.Failure(
                "The daemon is not running. Start it with `rl daemon start`.");
        }
    }

    private static ProductCommandResult EmptyOperations(bool running) =>
        new RichProductResult(true, [new("Running", running ? "true" : "false"), new("Operations", "none")],
            PresentationView.Detail("Background operations", running
                ? [PresentedField.Of("", "The daemon is running. No operations are active.")]
                : [
                    PresentedField.Of("", "The daemon is stopped. No operations are active."),
                    PresentedField.Of("Next", "rl daemon start"),
                ]), new LauncherOperationListView([], false));

    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        var status = await control.GetStatusAsync(ct);
        if (!status.Listening)
            return EmptyOperations(running: false);
        if (status.IncompatibleReason is not null || status.Snapshot is null)
            return ProductCommandResult.Failure(IncompatibleMessage(status));

        var page = await api.QueryOperationsAsync(
            new OperationsQuery(
                IncludeFinished: true,
                Page: new PageRequest(OperationsPageSize)),
            ct);
        var ops = page.Items;
        // The cursor is bound to the daemon's mutation counter, which advances on operation
        // progress, logs, prompts and cancellation. Following it would make `ops list` fail with
        // query.stale-cursor whenever an operation is live, so this surface stays one bounded
        // page and reports truncation instead.
        var truncated = !string.IsNullOrWhiteSpace(page.NextCursor);
        if (ops.Count == 0)
            return EmptyOperations(running: true);

        var ordered = ops.OrderByDescending(op => op.StartedAt).ToList();
        // The flat fields stay the machine-readable and plain-text truth; the table below only adds
        // the coloured view a drawing surface prefers.
        var fields = ordered
            .Select(op =>
            {
                var token = StatusToken(op.Status);
                return new ResultField(
                    op.OperationId,
                    $"{token} {Percent(op.Fraction)}"
                        + (op.Stage is { Length: > 0 } stage ? $" — {stage}" : string.Empty));
            })
            .ToList();
        if (truncated)
            fields.Add(new ResultField("Truncated", "yes"));
        var table = ProductPresentation.Table(
            $"Background operations ({ordered.Count})",
            [" ", "Operation", "Status", "Progress", "Stage"],
            ordered.Select(op =>
            {
                var token = StatusToken(op.Status);
                var (glyph, emphasis) = StatusStyle(token);
                return new[]
                {
                    ProductPresentation.Cell(glyph, emphasis),
                    ProductPresentation.Cell(op.OperationId, Emphasis.Accent),
                    ProductPresentation.Cell(token, emphasis),
                    ProductPresentation.Cell(Percent(op.Fraction), Emphasis.Muted),
                    ProductPresentation.Cell(
                        op.Stage is { Length: > 0 } stage ? stage : null),
                };
            }));
        var view = truncated
            ? new PresentationView([
                .. table.Sections,
                new FieldsSection([
                    PresentedField.Of(
                        "Truncated",
                        $"showing the newest {ordered.Count} operations; older operations are not listed",
                        Emphasis.Warning),
                ]),
            ])
            : table;
        var payload = new LauncherOperationListView(
            ordered.Select(op => new LauncherOperationSummaryView(
                op.OperationId,
                op.Title,
                StatusToken(op.Status),
                op.Fraction,
                op.Stage,
                op.StartedAt.ToString("O"),
                op.CompletedAt?.ToString("O"))).ToArray(),
            truncated);
        return new RichProductResult(true, fields, view, payload);
    }

    /// <summary>Maps an operation status onto the lowercase wire token shared with the daemon
    /// status/operation contracts.</summary>
    private static string StatusToken(OperationStatus status) => status switch
    {
        OperationStatus.Pending => "pending",
        OperationStatus.Running => "running",
        OperationStatus.Succeeded => "succeeded",
        OperationStatus.Failed => "failed",
        OperationStatus.Canceled => "cancelled",
        OperationStatus.RecoveryRequired => "recovery-required",
        _ => status.ToString().ToLowerInvariant(),
    };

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
            "recovery-required" or "recoveryrequired" => ("▲", Emphasis.Warning),
            _ => ("·", Emphasis.Neutral),
        };

    private async Task<ProductCommandResult> AttachAsync(
        string operationId,
        bool follow,
        CancellationToken ct)
    {
        var status = await control.GetStatusAsync(ct);
        if (!status.Listening)
        {
            return ProductCommandResult.Failure(
                "The daemon is not running. Start it with `rl daemon start`.");
        }
        if (status.IncompatibleReason is not null || status.Snapshot is null)
            return ProductCommandResult.Failure(IncompatibleMessage(status));
        if (!follow && machineReadable)
            return await AttachSnapshotAsync(operationId, ct);

        IProgress<OperationProgress> render = machineReadable
            ? new JsonOperationProgress(Console.Error)
            : new ConsoleOperationProgress(Console.Error);
        OperationProgress? last = null;
        OperationStatus? finalStatus = null;
        var any = false;
        try
        {
            await foreach (var evt in api.WatchOperationAsync(operationId, 0, ct))
            {
                switch (evt)
                {
                    case OperationPromptEvent:
                        // Prompt answers belong to the command session's interactive surface; an
                        // attach view only observes progress, logs and the terminal state.
                        break;
                    case OperationProgressEvent progress:
                        any = true;
                        last = progress.Progress;
                        render.Report(progress.Progress);
                        break;
                    case OperationLogEvent log:
                        any = true;
                        var level = LogLevelParser.TryParse(log.Level, out var parsed)
                            ? parsed
                            : LogLevel.Unknown;
                        LogStream.Write(
                            Console.Error,
                            new LogRecord(log.Message, level),
                            machineReadable);
                        break;
                    case OperationFinishedEvent finished:
                        any = true;
                        finalStatus = finished.Status;
                        break;
                }
                if (finalStatus is not null)
                    break;
            }
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.OperationNotFound)
        {
            return ProductCommandResult.Failure(
                $"No operation '{operationId}' is hosted. See `rl ops list`.");
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.OperationResyncRequired)
        {
            return ProductCommandResult.Failure(
                $"The daemon could not replay operation '{operationId}' without a gap: "
                + $"{exception.Error.Message} Run `rl ops list` and attach again.");
        }
        catch (ApiException exception) when (
            exception.Error.Code is DaemonErrorCodes.RestartRequired
                or DaemonErrorCodes.ProtocolMismatch
                or DaemonErrorCodes.ApiIncompatible
                or DaemonErrorCodes.ModuleContractMismatch)
        {
            return ProductCommandResult.Failure(IncompatibleMessage(exception.Error.Code));
        }
        catch (ApiException exception) when (
            exception.Error.Code is DaemonErrorCodes.Unavailable
                or DaemonErrorCodes.ConnectionClosed)
        {
            return ProductCommandResult.Failure(
                "The daemon is not running or the connection closed. Start it with `rl daemon start`.");
        }

        if (!any)
        {
            return ProductCommandResult.Failure(
                $"No operation '{operationId}' is hosted. See `rl ops list`.");
        }
        var value = finalStatus ?? last?.Status ?? OperationStatus.Succeeded;
        var succeeded = finalStatus is null or OperationStatus.Succeeded;
        var result = new ProductCommandResult(
            succeeded,
            [
                new ResultField("Operation", operationId),
                new ResultField("Status", StatusToken(value)),
            ],
            new DaemonOperationPayload(
                operationId,
                StatusToken(value),
                last?.Stage,
                Title: null,
                Fraction: last?.Fraction));
        return succeeded
            ? result
            : result with
            {
                Error = new ProductError(
                    "daemon.operation.failed",
                    $"Operation '{operationId}' ended with status {StatusToken(value)}."),
            };
    }

    private async Task<ProductCommandResult> AttachSnapshotAsync(
        string operationId,
        CancellationToken ct)
    {
        OperationSummary? summary;
        try
        {
            summary = await api.GetOperationAsync(operationId, ct);
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.OperationNotFound)
        {
            summary = null;
        }
        catch (ApiException exception) when (
            exception.Error.Code is DaemonErrorCodes.RestartRequired
                or DaemonErrorCodes.ProtocolMismatch
                or DaemonErrorCodes.ApiIncompatible
                or DaemonErrorCodes.ModuleContractMismatch)
        {
            return ProductCommandResult.Failure(IncompatibleMessage(exception.Error.Code));
        }
        catch (ApiException exception) when (
            exception.Error.Code is DaemonErrorCodes.Unavailable
                or DaemonErrorCodes.ConnectionClosed)
        {
            return ProductCommandResult.Failure(
                "The daemon is not running or the connection closed. Start it with `rl daemon start`.");
        }
        if (summary is null)
        {
            return ProductCommandResult.Failure(
                $"No operation '{operationId}' is hosted. See `rl ops list`.");
        }
        var fields = new List<ResultField>
        {
            new("Operation", operationId),
            new("Status", StatusToken(summary.Status)),
        };
        if (summary.Stage is { Length: > 0 } stage)
            fields.Add(new ResultField("Stage", stage));
        var succeeded = summary.Status is not (
            OperationStatus.Failed or OperationStatus.Canceled or OperationStatus.RecoveryRequired);
        var result = new ProductCommandResult(
            succeeded,
            fields,
            new DaemonOperationPayload(
                operationId,
                StatusToken(summary.Status),
                summary.Stage,
                summary.Title,
                summary.Fraction));
        return succeeded
            ? result
            : result with
            {
                Error = new ProductError(
                    "daemon.operation.failed",
                    $"Operation '{operationId}' ended with status {StatusToken(summary.Status)}."),
            };
    }

    private static string IncompatibleMessage(DaemonClientStatus status) =>
        IncompatibleMessage(status.IncompatibleReason ?? DaemonErrorCodes.ProtocolMismatch);

    private static string IncompatibleMessage(string reason) =>
        $"The daemon speaks an incompatible protocol ({reason}); "
        + "run `rl daemon stop` and start it again.";
}
