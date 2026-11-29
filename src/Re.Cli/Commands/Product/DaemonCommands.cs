using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Daemon lifecycle and operation-attach use cases exposed to product surfaces.</summary>
public interface IDaemonOperations : IProductOperations;

/// <summary>Starts the background daemon that hosts long operations beyond the CLI's lifetime.</summary>
[Command("re.daemon/daemon.start", Summary = "Start the background operation daemon",
    Description =
        "Launch a detached daemon that keeps long operations — and their live progress — running "
        + "after the CLI exits, so a later 'rl attach' can re-attach a view.",
    Examples = new[] { "rl daemon start" })]
public sealed class DaemonStartCommand(IDaemonOperations service)
    : ProductCommand<IDaemonOperations, DaemonStartInput>(service, "daemon.start");

/// <summary>Input for starting the daemon: it takes none.</summary>
public sealed record DaemonStartInput();

/// <summary>Stops a running daemon.</summary>
[Command("re.daemon/daemon.stop", Summary = "Stop the background operation daemon",
    Description =
        "Ask a running daemon to shut down gracefully, falling back to signalling its recorded pid.",
    Examples = new[] { "rl daemon stop" })]
public sealed class DaemonStopCommand(IDaemonOperations service)
    : ProductCommand<IDaemonOperations, DaemonStopInput>(service, "daemon.stop");

/// <summary>Input for stopping the daemon: it takes none.</summary>
public sealed record DaemonStopInput();

/// <summary>Reports whether the daemon is running.</summary>
[Command("re.daemon/daemon.status", Summary = "Show the background daemon's status",
    PayloadType = "LauncherDaemonStatusView",
    Examples = new[] { "rl daemon status" })]
public sealed class DaemonStatusCommand(IDaemonOperations service)
    : ProductCommand<IDaemonOperations, DaemonStatusInput>(service, "daemon.status");

/// <summary>Input for the daemon status: it takes none.</summary>
public sealed record DaemonStatusInput();

/// <summary>Lists the operations a running daemon is hosting.</summary>
[Command("re.daemon/ops.list", Summary = "List operations the daemon is hosting",
    PayloadType = "LauncherOperationListView",
    Examples = new[] { "rl ops list" })]
public sealed class OpsListCommand(IDaemonOperations service)
    : ProductCommand<IDaemonOperations, OpsListInput>(service, "ops.list");

/// <summary>Input for listing hosted operations: it takes none.</summary>
public sealed record OpsListInput();

/// <summary>Requests cancellation of one hosted operation.</summary>
[Command("re.daemon/daemon.cancel", Summary = "Cancel a hosted operation",
    Description =
        "Ask the daemon to cancel one operation. The operation owns its cancellation token, so "
        + "closing this command or detaching an attach view does not stop the work.",
    Examples = new[] { "rl daemon cancel instance:install:MyPack" })]
public sealed class DaemonCancelCommand(IDaemonOperations service)
    : ProductCommand<IDaemonOperations, DaemonCancelInput>(service, "daemon.cancel");

/// <summary>Input for cancelling one operation.</summary>
public sealed record DaemonCancelInput(
    [property: Argument("operation", help: "The operation id shown by 'rl ops list'.")]
    string Operation);

/// <summary>Submits a benign operation for proving attach, detach and cancel end to end.</summary>
[Command("re.daemon/daemon.probe", Summary = "Submit a diagnostic operation",
    Description =
        "Submit a short, side-effect-free operation to the daemon. It exists so attach, detach and "
        + "cancel can be exercised against the real socket; the operation reports progress and "
        + "finishes on its own unless it is cancelled.",
    Examples = new[] { "rl --json daemon probe --seconds 5", "rl attach daemon:probe --follow" })]
public sealed class DaemonProbeCommand(IDaemonOperations service)
    : ProductCommand<IDaemonOperations, DaemonProbeInput>(service, "daemon.probe");

/// <summary>Input for the diagnostic daemon operation.</summary>
public sealed record DaemonProbeInput(
    [property: Option("--seconds", help: "How long the probe should run (default 3, capped at 60).")]
    int Seconds = 3);

/// <summary>Re-attaches a live progress view to an operation the daemon is hosting.</summary>
[Command("re.daemon/attach", Summary = "Attach a live view to a running operation",
    Execution = CommandExecution.LongRunning,
    Description =
        "Replay a hosted operation's progress history and then tail it live until it ends. "
        + "Detaching (Ctrl-C) leaves the operation running in the daemon. With --json, "
        + "--follow streams one progress frame per line on standard error until the terminal "
        + "frame; without it the command returns the first snapshot and detaches.",
    Examples = new[] { "rl attach instance:install:MyPack", "rl --json attach instance:install:MyPack --follow" })]
public sealed class AttachCommand(IDaemonOperations service)
    : ProductCommand<IDaemonOperations, AttachInput>(service, "attach");

/// <summary>Input for attaching to a hosted operation.</summary>
public sealed record AttachInput(
    [property: Argument("operation", help:
        "The operation id to attach to (as shown by 'rl ops list').")]
    string Operation,
    [property: Flag("--follow", help:
        "Stream progress frames until the operation ends; --json keeps the frames on standard "
        + "error and the final result on standard output.")]
    bool Follow = false);

/// <summary>Adds the daemon lifecycle, ops-list and attach commands to a plugin.</summary>
public static class DaemonCommandRegistration
{
    /// <summary>Registers daemon, ops and attach commands.</summary>
    public static void AddDaemonCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<DaemonStartCommand, DaemonStartInput, ProductCommandResult>();
        builder.AddCommand<DaemonStopCommand, DaemonStopInput, ProductCommandResult>();
        builder.AddCommand<DaemonStatusCommand, DaemonStatusInput, ProductCommandResult>();
        builder.AddCommand<OpsListCommand, OpsListInput, ProductCommandResult>();
        builder.AddCommand<DaemonCancelCommand, DaemonCancelInput, ProductCommandResult>();
        builder.AddCommand<DaemonProbeCommand, DaemonProbeInput, ProductCommandResult>();
        builder.AddCommand<AttachCommand, AttachInput, ProductCommandResult>();
    }
}
