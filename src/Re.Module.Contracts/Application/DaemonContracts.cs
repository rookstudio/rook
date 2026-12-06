namespace Re.Application.Operations;

/// <summary>A request the CLI sends to the daemon. Fields beyond <see cref="Op"/> apply only to the
/// operations that use them, so one flat shape covers every verb. A mod, pack or Java submit carries
/// the pending revision and generation the CLI recorded during its local prepare phase: the daemon
/// reconciles the instance and, on a full success, promotes that exact pending revision to active —
/// the same confirm the foreground path issues in-process, moved across the socket unchanged.
/// A command request carries the argv and, for a session, the operation id the caller wants it to
/// appear under.</summary>
public sealed record DaemonRequest(
    string Op,
    string? Id = null,
    string? Kind = null,
    string? Target = null,
    string? AllowSources = null,
    long? Revision = null,
    string? Generation = null,
    string? OperationId = null,
    IReadOnlyList<string>? Argv = null,
    bool? MachineReadable = null,
    bool? PromptStream = null,
    bool? Wait = null,
    int? TimeoutSeconds = null,
    long? AfterSequence = null,
    string? PromptId = null,
    bool? Confirmed = null,
    string? Text = null,
    bool? HasSelection = null,
    int? SelectedIndex = null)
{
    /// <summary>The wire contract the sender speaks. A daemon that carries the handshake refuses a
    /// request from another generation instead of executing a shape it may misread. Older senders
    /// omit it and are still accepted by older daemons.</summary>
    public int? ProtocolVersion { get; init; }
}
