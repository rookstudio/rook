namespace Re.Daemon.Protocol;

/// <summary>Stable wire constants for the typed daemon protocol. The four-byte magic carries the
/// protocol generation name so a reader can reject a non-typed or legacy stream before parsing any
/// body bytes.</summary>
public static class DaemonWire
{
    /// <summary>Four-byte ASCII frame magic.</summary>
    public const string Magic = "RKD1";

    /// <summary>Frame header and handshake wire version.</summary>
    public const int WireVersion = 1;

    /// <summary>Whether a raw byte names one of the closed frame kinds.</summary>
    public static bool IsKnownFrameKind(byte kind) => kind is >= 1 and <= 8;

    /// <summary>Whether a value names one of the closed frame kinds.</summary>
    public static bool IsKnownFrameKind(DaemonFrameKind kind) => IsKnownFrameKind((byte)kind);
}

/// <summary>Closed discriminator in the fixed binary frame header.</summary>
public enum DaemonFrameKind : byte
{
    /// <summary>Connection handshake: <c>HelloRequest</c> or <c>HelloResponse</c>.</summary>
    Hello = 1,

    /// <summary>Client unary call: a <see cref="DaemonCall"/> derived record.</summary>
    Call = 2,

    /// <summary>Server unary reply: a <see cref="DaemonReply"/> derived record.</summary>
    Reply = 3,

    /// <summary>Stream event on a server-assigned stream id: a <see cref="DaemonStreamEvent"/>.</summary>
    Event = 4,

    /// <summary>Stream control on a stream id: a <see cref="DaemonStreamControl"/>.</summary>
    StreamControl = 5,

    /// <summary>Connection or call error: an <c>ApiError</c>.</summary>
    Error = 6,

    /// <summary>Heartbeat ping: a <see cref="PingCall"/>.</summary>
    Ping = 7,

    /// <summary>Heartbeat pong: a <see cref="PongReply"/>.</summary>
    Pong = 8,
}
