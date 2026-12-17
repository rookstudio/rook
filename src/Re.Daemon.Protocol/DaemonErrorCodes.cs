namespace Re.Daemon.Protocol;

/// <summary>Stable daemon transport and handshake refusal codes. Domain refusals keep their own
/// <c>ApiErrorCodes</c> identities; these cover framing, authentication, version skew,
/// admission and lifecycle.</summary>
public static class DaemonErrorCodes
{
    /// <summary>The daemon endpoint is absent or refuses connections.</summary>
    public const string Unavailable = "daemon.unavailable";

    /// <summary>The peer token or peer identity was not accepted.</summary>
    public const string Unauthorized = "daemon.unauthorized";

    /// <summary>The frame magic, version, header flags or hello wire version is incompatible.</summary>
    public const string ProtocolMismatch = "daemon.protocol-mismatch";

    /// <summary>The API major version is incompatible.</summary>
    public const string ApiIncompatible = "daemon.api-incompatible";

    /// <summary>A requested capability bit is not offered by the server.</summary>
    public const string CapabilityUnsupported = "daemon.capability-unsupported";

    /// <summary>The frame payload exceeds its kind limit.</summary>
    public const string FrameTooLarge = "daemon.frame-too-large";

    /// <summary>The frame header or JSON object is malformed, truncated or has trailing data.</summary>
    public const string FrameMalformed = "daemon.frame-malformed";

    /// <summary>A connection or call admission queue is over its bound.</summary>
    public const string Overloaded = "daemon.overloaded";

    /// <summary>The daemon is stopping and refuses new work.</summary>
    public const string ShuttingDown = "daemon.shutting-down";

    /// <summary>The cached catalog identity no longer matches and the client must resync.</summary>
    public const string ReloadRequired = "daemon.reload-required";

    /// <summary>A pre-typed or incompatible daemon must be stopped and restarted.</summary>
    public const string RestartRequired = "daemon.restart-required";

    /// <summary>The call discriminator has no handler in this protocol version.</summary>
    public const string UnsupportedMethod = "daemon.unsupported-method";

    /// <summary>The connection was closed before the call completed.</summary>
    public const string ConnectionClosed = "daemon.connection-closed";

    /// <summary>The daemon is draining or otherwise busy with active work.</summary>
    public const string Busy = "daemon.busy";

    /// <summary>A call or stream was cancelled.</summary>
    public const string Cancelled = "daemon.cancelled";

    /// <summary>The client module contract version does not match the server.</summary>
    public const string ModuleContractMismatch = "module.contract-mismatch";
}
