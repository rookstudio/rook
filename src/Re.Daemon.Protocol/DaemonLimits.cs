namespace Re.Daemon.Protocol;

/// <summary>Numeric protocol bounds shared by client, server and coordinator alignment. Frame limits
/// bound the JSON payload length (excluding the 16-byte binary header) and are checked before a
/// body buffer is allocated.</summary>
public static class DaemonLimits
{
    /// <summary>Largest payload accepted on any frame kind.</summary>
    public const int MaxFrameBytes = 8 * 1024 * 1024;

    /// <summary>Maximum payload for handshake, heartbeat, error, stream-control, control call and
    /// control reply frames.</summary>
    public const int MaxControlFrameBytes = 64 * 1024;

    /// <summary>Maximum payload for regular calls and their unary replies. Control replies are
    /// further tightened to <see cref="MaxControlFrameBytes"/> and outcome replies use the separate
    /// <see cref="MaxOperationOutcomeReplyBytes"/> ceiling.</summary>
    public const int MaxCallFrameBytes = 1 * 1024 * 1024;

    /// <summary>UTF-8 size reserved around a typed terminal result for the
    /// <see cref="OperationOutcomeReply"/> envelope (discriminator, operation id, status, contract
    /// metadata, diagnostics and wrapper fields).</summary>
    public const int MaxOutcomeEnvelopeBytes = 64 * 1024;

    /// <summary>Maximum payload for an <see cref="OperationOutcomeReply"/> frame: the regular reply
    /// budget plus the outcome envelope headroom. This keeps Product's 1 MiB canonical terminal
    /// result contract (<c>OperationResultContracts.MaxTerminalResultBytes</c>) deliverable without
    /// widening ordinary calls or replies.</summary>
    public const int MaxOperationOutcomeReplyBytes = MaxCallFrameBytes + MaxOutcomeEnvelopeBytes;

    /// <summary>Maximum UTF-8 bytes in one operation log line.</summary>
    public const int MaxLogLineUtf8Bytes = 16 * 1024;

    /// <summary>Maximum canonical bytes for one terminal operation result. This matches Product's
    /// stored canonical result bound (<c>OperationResultContracts.MaxTerminalResultBytes</c>); the
    /// outcome reply transports it inside <see cref="MaxOperationOutcomeReplyBytes"/>.</summary>
    public const int MaxTerminalResultBytes = 1 * 1024 * 1024;

    /// <summary>Retained operation events per operation advertised in the handshake.</summary>
    public const int MaxEventHistory = 512;

    /// <summary>Retained terminal operations advertised in the handshake.</summary>
    public const int MaxRetainedOperations = 256;

    /// <summary>Maximum in-flight unary calls on one connection.</summary>
    public const int MaxConcurrentCallsPerConnection = 32;

    /// <summary>Maximum live stream frames per connection.</summary>
    public const int MaxStreamsPerConnection = 16;

    /// <summary>Maximum concurrent client connections.</summary>
    public const int MaxConnections = 16;

    /// <summary>Maximum queued frames for one stalled stream.</summary>
    public const int MaxStreamQueueFrames = 256;

    /// <summary>Maximum queued bytes for one stalled stream.</summary>
    public const int MaxStreamQueueBytes = 4 * 1024 * 1024;

    /// <summary>Maximum queued frames for one connection writer.</summary>
    public const int MaxConnectionWriteQueueFrames = 512;

    /// <summary>Maximum queued bytes for one connection writer.</summary>
    public const int MaxConnectionWriteQueueBytes = 8 * 1024 * 1024;

    /// <summary>Maximum length of an epoch, catalog generation or trust token accepted in a
    /// resync acknowledgement cursor. Keeps validation and error echoes bounded.</summary>
    public const int MaxResyncCursorTokenChars = 256;

    /// <summary>Maximum accepted resync acknowledgements per connection within
    /// <see cref="ResyncAcknowledgementWindow"/>; excess attempts are refused as
    /// <c>daemon.overloaded</c> without closing the connection.</summary>
    public const int MaxResyncAcknowledgementsPerWindow = 64;

    /// <summary>Fixed rate-limit window for resync acknowledgements on one connection.</summary>
    public static readonly TimeSpan ResyncAcknowledgementWindow = TimeSpan.FromSeconds(10);

    /// <summary>Deadline for the first hello frame on a new connection.</summary>
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Idle heartbeat interval for an open connection.</summary>
    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(30);

    /// <summary>Deadline for writing one frame.</summary>
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Returns the payload bound enforced from the frame kind alone before body
    /// allocation. Reply frames use the outcome-reply ceiling at this coarse stage because the
    /// discriminator is not known yet; ordinary and control calls/replies are tightened once the
    /// body is decoded (1 MiB and 64 KiB respectively).</summary>
    public static int MaxPayloadBytes(DaemonFrameKind kind) => kind switch
    {
        DaemonFrameKind.Hello
            or DaemonFrameKind.StreamControl
            or DaemonFrameKind.Error
            or DaemonFrameKind.Ping
            or DaemonFrameKind.Pong => MaxControlFrameBytes,
        DaemonFrameKind.Call => MaxCallFrameBytes,
        DaemonFrameKind.Reply => MaxOperationOutcomeReplyBytes,
        DaemonFrameKind.Event => MaxFrameBytes,
        _ => throw new ArgumentOutOfRangeException(
            nameof(kind), kind, "The frame kind is not defined."),
    };
}
