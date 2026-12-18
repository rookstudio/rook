using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>One fully serialized frame ready for the connection writer: the validated 16-byte
/// header plus the source-generated UTF-8 JSON body. Prepared once so queue byte accounting and
/// the written bytes cannot disagree.</summary>
internal sealed record PreparedDaemonFrame(
    DaemonFrameKind Kind,
    uint CorrelationId,
    byte[] Header,
    byte[] Body)
{
    internal int TotalBytes => Header.Length + Body.Length;
}

/// <summary>Server-side frame preparation and direct-write helpers over the shared
/// <see cref="DaemonProtocolJsonContext"/> metadata. Every payload is serialized through its
/// source-generated type info and bounded before any header byte exists; no reflection path and
/// no untyped JSON payload is used.</summary>
internal static class DaemonWireWriter
{
    internal static PreparedDaemonFrame Prepare(
        DaemonFrameKind kind,
        uint correlationId,
        object payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var (typeInfo, limit) = Resolve(kind, payload);
        byte[] body;
        try
        {
            body = JsonSerializer.SerializeToUtf8Bytes(payload, typeInfo);
        }
        catch (Exception exception) when (
            exception is NotSupportedException or InvalidOperationException or JsonException)
        {
            throw new InvalidOperationException(
                $"The {kind} payload could not be serialized by the source-generated context: "
                + ApiRedaction.RedactText(exception.Message),
                exception);
        }
        if (body.Length > limit)
            throw DaemonProtocolException.FrameTooLarge(kind, body.Length, limit);
        var header = new DaemonFrameHeader(kind, correlationId, body.Length);
        header.Validate();
        var headerBytes = new byte[DaemonFrameHeader.Size];
        header.Encode(headerBytes);
        return new PreparedDaemonFrame(kind, correlationId, headerBytes, body);
    }

    internal static async Task WriteFlushAsync(
        Stream stream,
        PreparedDaemonFrame frame,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(frame);
        await stream.WriteAsync(frame.Header, ct).ConfigureAwait(false);
        await stream.WriteAsync(frame.Body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    internal static Task WriteFlushAsync(
        Stream stream,
        DaemonFrameKind kind,
        uint correlationId,
        object payload,
        CancellationToken ct) =>
        WriteFlushAsync(stream, Prepare(kind, correlationId, payload), ct);

    private static (JsonTypeInfo Info, int Limit) Resolve(DaemonFrameKind kind, object payload)
    {
        switch (kind)
        {
            case DaemonFrameKind.Hello:
                return payload switch
                {
                    HelloRequest => (
                        DaemonProtocolJsonContext.Default.HelloRequest,
                        DaemonLimits.MaxControlFrameBytes),
                    HelloResponse => (
                        DaemonProtocolJsonContext.Default.HelloResponse,
                        DaemonLimits.MaxControlFrameBytes),
                    _ => throw Invalid(kind, payload),
                };
            case DaemonFrameKind.Call:
                if (payload is not DaemonCall call)
                    throw Invalid(kind, payload);
                return (
                    DaemonProtocolJsonContext.Default.DaemonCall,
                    IsControlCall(call)
                        ? DaemonLimits.MaxControlFrameBytes
                        : DaemonLimits.MaxCallFrameBytes);
            case DaemonFrameKind.Reply:
                if (payload is not DaemonReply reply)
                    throw Invalid(kind, payload);
                return (
                    DaemonProtocolJsonContext.Default.DaemonReply,
                    reply is OperationOutcomeReply
                        ? DaemonLimits.MaxOperationOutcomeReplyBytes
                        : IsControlReply(reply)
                            ? DaemonLimits.MaxControlFrameBytes
                            : DaemonLimits.MaxCallFrameBytes);
            case DaemonFrameKind.Event:
                return payload is DaemonStreamEvent
                    ? (DaemonProtocolJsonContext.Default.DaemonStreamEvent, DaemonLimits.MaxFrameBytes)
                    : throw Invalid(kind, payload);
            case DaemonFrameKind.StreamControl:
                return payload is DaemonStreamControl
                    ? (DaemonProtocolJsonContext.Default.DaemonStreamControl, DaemonLimits.MaxControlFrameBytes)
                    : throw Invalid(kind, payload);
            case DaemonFrameKind.Error:
                return payload is ApiError
                    ? (DaemonProtocolJsonContext.Default.ApiError, DaemonLimits.MaxControlFrameBytes)
                    : throw Invalid(kind, payload);
            case DaemonFrameKind.Ping:
                return payload is PingCall
                    ? (DaemonProtocolJsonContext.Default.PingCall, DaemonLimits.MaxControlFrameBytes)
                    : throw Invalid(kind, payload);
            case DaemonFrameKind.Pong:
                return payload is PongReply
                    ? (DaemonProtocolJsonContext.Default.PongReply, DaemonLimits.MaxControlFrameBytes)
                    : throw Invalid(kind, payload);
            default:
                throw Invalid(kind, payload);
        }
    }

    private static bool IsControlCall(DaemonCall call) =>
        call is AcknowledgeResyncCall or StatusCall or StopCall or DrainCall or CancelDrainCall
            or ReloadCall;

    private static bool IsControlReply(DaemonReply reply) =>
        reply is AcknowledgeResyncReply or StatusReply or StopReply or DrainReply
            or ControlOkReply or ReloadReply;

    private static ArgumentException Invalid(DaemonFrameKind kind, object payload) =>
        new(
            $"A {kind} frame cannot carry payload type '{payload.GetType().Name}'.",
            nameof(payload));
}
