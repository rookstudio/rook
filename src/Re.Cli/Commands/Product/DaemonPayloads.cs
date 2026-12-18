namespace Re.Cli.Commands.Product;

/// <summary>Typed machine payload of daemon lifecycle commands.</summary>
public sealed record DaemonLifecyclePayload(
    string Daemon,
    string? Socket = null,
    int? Pid = null);

/// <summary>Typed machine payload of <c>attach</c> and <c>daemon cancel</c>.</summary>
public sealed record DaemonOperationPayload(
    string Operation,
    string Status,
    string? Stage = null,
    string? Title = null,
    double? Fraction = null);
