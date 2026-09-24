using Re.Abi;
using Re.Application;
using Re.Application.Operations;
using Re.Cli;
using Re.Cli.Commands.Product;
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
        builder.Export<IDaemonOperations>(_ => new DaemonOperationsAdapter(daemon, machineReadable));
        builder.AddDaemonCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns daemon lifecycle and attach commands into round trips over the
/// <see cref="DaemonGateway"/>. Under <c>--json</c> a live attach does not tail; it reports the
/// last snapshot it saw so the machine-readable path stays a single result rather than a stream.</summary>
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
                "ops.list" => await ListAsync(ct),
                "attach" when input is AttachInput value => await AttachAsync(value.Operation, ct),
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
            _ => "did not come up in time",
        };
        return new ProductCommandResult(
            lifecycle is not DaemonLifecycle.StartTimedOut,
            [new ResultField("Daemon", message), new ResultField("Socket", daemon.SocketPath)]);
    }

    private async Task<ProductCommandResult> StopAsync(CancellationToken ct)
    {
        var lifecycle = await daemon.StopAsync(ct);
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
            new("Daemon", status.Listening ? "running" : "not running"),
            new("Socket", status.SocketPath),
        };
        if (status.Pid is { } pid)
            fields.Add(new ResultField(
                "Pid", status.PidAlive ? pid.ToString() : $"{pid} (stale)"));
        return new ProductCommandResult(status.Listening, fields);
    }

    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        if (!await daemon.IsRunningAsync(ct))
            return ProductCommandResult.Failure(
                "The daemon is not running. Start it with `rl daemon start`.");

        var ops = new List<DaemonOpSummary>();
        await foreach (var frame in daemon.SendAsync(new DaemonRequest(DaemonProtocol.List), ct))
        {
            if (frame.Type == DaemonFrame.Error)
                return ProductCommandResult.Failure(frame.Message ?? "the daemon reported an error");
            if (frame.Ops is { } listed)
                ops.AddRange(listed);
        }

        if (ops.Count == 0)
            return ProductCommandResult.Success("Operations", "none");
        var fields = ops
            .OrderByDescending(op => op.StartedAt)
            .Select(op => new ResultField(
                op.OperationId,
                $"{op.Status.ToLowerInvariant()} {(int)Math.Round(op.Fraction * 100)}%"
                    + (op.Stage is { Length: > 0 } stage ? $" — {stage}" : string.Empty)))
            .ToList();
        return new ProductCommandResult(true, fields);
    }

    private async Task<ProductCommandResult> AttachAsync(string operationId, CancellationToken ct)
    {
        if (!await daemon.IsRunningAsync(ct))
            return ProductCommandResult.Failure(
                "The daemon is not running. Start it with `rl daemon start`.");

        var render = machineReadable ? null : new ConsoleOperationProgress(Console.Error);
        OperationProgress? last = null;
        var any = false;
        await foreach (var frame in daemon.SendAsync(
            new DaemonRequest(DaemonProtocol.Attach, Id: operationId), ct))
        {
            if (frame.Type == DaemonFrame.Error)
                return ProductCommandResult.Failure(frame.Message ?? "the daemon reported an error");
            if (frame.Progress is not { } snapshot)
                continue;
            any = true;
            last = snapshot;
            render?.Report(snapshot);
        }

        if (!any || last is null)
            return ProductCommandResult.Failure(
                $"No operation '{operationId}' is hosted. See `rl ops list`.");
        return new ProductCommandResult(
            last.Status is OperationStatus.Succeeded,
            [
                new ResultField("Operation", operationId),
                new ResultField("Status", last.Status.ToString()),
            ]);
    }
}
