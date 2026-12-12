using Re.Product;
using Re.Vocab.Core;

namespace Re.Application.Operations;

/// <summary>The client half of a <c>--background</c> submit, shared by every command that can defer
/// its long apply to the daemon. Each command records its pending desired state locally, then hands
/// the reconcile and confirm to the daemon through these helpers: the work outlives the CLI, and any
/// later <c>rl attach</c> re-joins the same live view.</summary>
public static class DaemonBackground
{
    /// <summary>Reports why a background submit cannot proceed — no daemon wired into this build, or
    /// none running — or null when a daemon is running and ready to serve.</summary>
    public static async Task<ProductCommandResult?> UnavailableAsync(
        DaemonGateway? daemon, CancellationToken ct)
    {
        if (daemon is null)
            return ProductCommandResult.Failure(
                "Background operations are not available in this build.");
        if (!await daemon.IsRunningAsync(ct).ConfigureAwait(false))
            return ProductCommandResult.Failure(
                "The daemon is not running. Start it with `rl daemon start`.");
        return null;
    }

    /// <summary>Starts one ordinary CLI command under the daemon and returns its operation id after
    /// the acknowledgement. The command runs in its own child, so a caller that must outlive the
    /// CLI (a log follow, for example) does not have to invent a second daemon protocol. The caller
    /// is responsible for checking that a daemon is running and for choosing a stable operation id.</summary>
    public static async Task<ProductCommandResult> SubmitCommandAsync(
        DaemonGateway daemon,
        IReadOnlyList<string> argv,
        string operationId,
        TimeSpan timeout,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(daemon);
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        var request = new DaemonRequest(
            DaemonProtocol.Command,
            OperationId: operationId,
            Argv: argv,
            TimeoutSeconds: Math.Clamp(
                (int)Math.Ceiling(timeout.TotalSeconds),
                1,
                24 * 60 * 60));
        await foreach (var frame in daemon.SendAsync(request, ct).ConfigureAwait(false))
        {
            if (frame.Type == DaemonFrame.Error)
                return ProductCommandResult.Failure(
                    frame.Message ?? "the daemon refused the command");
            if (frame.Type == DaemonFrame.Ack)
            {
                return new ProductCommandResult(
                    true,
                    [
                        new ResultField("Operation", operationId),
                        new ResultField("Status", "submitted"),
                    ],
                    new LauncherOperationView(operationId, "submitted"));
            }
        }

        return ProductCommandResult.Failure(
            "The daemon ended the request without acknowledging the command.");
    }

    /// <summary>Submits one request and, unless output is machine-readable, tails its live view to the
    /// terminal until the operation is terminal. Under --json it prints the operation id after the ack
    /// and detaches; either way the operation keeps running in the daemon if the CLI exits or is
    /// interrupted, exactly as <c>rl attach</c> would leave it. The caller owns the terminal
    /// <c>render</c> view this feeds while tailing, so this client half never constructs a surface;
    /// null draws nothing.</summary>
    public static async Task<ProductCommandResult> SubmitAsync(
        DaemonGateway daemon,
        bool machineReadable,
        DaemonRequest request,
        CancellationToken ct,
        IProgress<OperationProgress>? render = null)
    {
        string? operationId = null;
        OperationProgress? last = null;
        await foreach (var frame in daemon.SendAsync(request, ct).ConfigureAwait(false))
        {
            if (frame.Type == DaemonFrame.Error)
                return ProductCommandResult.Failure(
                    frame.Message ?? "the daemon refused the submit");
            if (frame.Type == DaemonFrame.Ack)
            {
                operationId = frame.OperationId;
                if (machineReadable)
                    break;
                continue;
            }
            if (frame.Progress is { } snapshot)
            {
                last = snapshot;
                if (!machineReadable)
                    render?.Report(snapshot);
            }
        }

        if (operationId is null)
            return ProductCommandResult.Failure("The daemon did not acknowledge the submit.");
        var status = last?.Status.ToString() ?? "submitted";
        return new ProductCommandResult(
            last is null || last.Status is OperationStatus.Succeeded,
            [
                new ResultField("Operation", operationId),
                new ResultField("Status", status),
            ],
            new LauncherOperationView(operationId, status));
    }
}
