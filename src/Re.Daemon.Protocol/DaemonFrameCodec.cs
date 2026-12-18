using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Re.Product.Api;

namespace Re.Daemon.Protocol;

/// <summary>Typed refusal raised by the protocol boundary when a header or body violates the
/// framing contract. <see cref="Error"/> carries the stable <see cref="DaemonErrorCodes"/> code and
/// bounded details safe to send in an error frame.</summary>
public sealed class DaemonProtocolException : Exception
{
    /// <summary>Creates a refusal from one typed <see cref="ApiError"/>.</summary>
    public DaemonProtocolException(ApiError error) : base(error.Message)
    {
        Error = error;
    }

    /// <summary>Creates a refusal with a stable code, message and optional bounded details.</summary>
    public DaemonProtocolException(
        string code,
        string message,
        IReadOnlyDictionary<string, string>? details = null)
        : this(new ApiError(code, message, details))
    {
    }

    /// <summary>The structured protocol refusal.</summary>
    public ApiError Error { get; }

    /// <summary>The stable error code alias of <see cref="Error"/>.</summary>
    public string Code => Error.Code;

    internal static DaemonProtocolException TruncatedHeader(int bytesRead) =>
        Malformed(
            "The connection ended inside a frame header.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["expectedHeaderBytes"] = DaemonFrameHeader.Size.ToString(CultureInfo.InvariantCulture),
                ["readHeaderBytes"] = bytesRead.ToString(CultureInfo.InvariantCulture),
            });

    internal static DaemonProtocolException Malformed(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        new(DaemonErrorCodes.FrameMalformed, message, details);

    internal static DaemonProtocolException ProtocolMismatch(
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        new(DaemonErrorCodes.ProtocolMismatch, message, details);

    internal static DaemonProtocolException FrameTooLarge(
        DaemonFrameKind kind,
        long length,
        int limit) =>
        new(
            DaemonErrorCodes.FrameTooLarge,
            "The frame payload exceeds the limit for its frame kind.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["frameKind"] = ((byte)kind).ToString(CultureInfo.InvariantCulture),
                ["payloadLength"] = length.ToString(CultureInfo.InvariantCulture),
                ["limit"] = limit.ToString(CultureInfo.InvariantCulture),
            });
}

/// <summary>One decoded frame: the validated header plus its typed source-generated body.</summary>
public sealed record DaemonFrame<TPayload>(DaemonFrameHeader Header, TPayload Payload);

/// <summary>Framed binary-header + single-object UTF-8 JSON body codec. All body metadata comes
/// from <see cref="DaemonProtocolJsonContext"/>; there is no reflection serializer path. Read
/// bounds are validated from the header before any body buffer is allocated.</summary>
public static class DaemonFrameCodec
{
    /// <summary>Writes one validated frame. The payload is trusted to be one of the closed types
    /// for <paramref name="kind"/>; it is serialized fully through the source-generated root
    /// metadata, bounded against the effective frame limit (kind limit, 64 KiB control limit,
    /// 1 MiB ordinary reply limit or the separate outcome-reply ceiling) and refused before any
    /// header byte is written when oversized. The header and body are issued as two writes, so the
    /// connection layer must serialize one writer per stream.</summary>
    public static async ValueTask WriteFrameAsync(
        Stream stream,
        DaemonFrameKind kind,
        uint correlationId,
        object payload,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(payload);
        ct.ThrowIfCancellationRequested();
        var typeInfo = ResolveWriteTypeInfo(kind, payload, out var control, out var outcome);
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, typeInfo);
        var limit = WritePayloadLimit(kind, control, outcome);
        if (body.Length > limit)
            throw DaemonProtocolException.FrameTooLarge(kind, body.Length, limit);
        var header = new DaemonFrameHeader(kind, correlationId, body.Length);
        header.Validate();
        var headerBuffer = ArrayPool<byte>.Shared.Rent(DaemonFrameHeader.Size);
        try
        {
            header.Encode(headerBuffer.AsSpan(0, DaemonFrameHeader.Size));
            await stream.WriteAsync(
                headerBuffer.AsMemory(0, DaemonFrameHeader.Size), ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(headerBuffer);
        }
    }

    /// <summary>Reads one complete header, validating magic, version, kind, flags, reserved byte,
    /// correlation rule and the per-kind payload bound before any body buffer exists. Returns null
    /// when the stream ends cleanly between frames.</summary>
    public static async ValueTask<DaemonFrameHeader?> ReadHeaderAsync(
        Stream stream,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var buffer = ArrayPool<byte>.Shared.Rent(DaemonFrameHeader.Size);
        try
        {
            var read = await stream.ReadAsync(
                buffer.AsMemory(0, DaemonFrameHeader.Size), ct).ConfigureAwait(false);
            if (read == 0)
                return null;
            while (read < DaemonFrameHeader.Size)
            {
                var next = await stream.ReadAsync(
                    buffer.AsMemory(read, DaemonFrameHeader.Size - read), ct).ConfigureAwait(false);
                if (next == 0)
                    throw DaemonProtocolException.TruncatedHeader(read);
                read += next;
            }
            return DaemonFrameHeader.Decode(buffer.AsSpan(0, DaemonFrameHeader.Size));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads one complete frame whose expected kind and root metadata are known ahead of
    /// time. Returns null on clean end-of-stream between frames. The header kind must equal
    /// <paramref name="expectedKind"/>; a mismatch is malformed and no body is read.</summary>
    public static async ValueTask<DaemonFrame<TPayload>?> ReadFrameAsync<TPayload>(
        Stream stream,
        DaemonFrameKind expectedKind,
        JsonTypeInfo<TPayload> typeInfo,
        CancellationToken ct = default)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        var header = await ReadHeaderAsync(stream, ct).ConfigureAwait(false);
        if (header is null)
            return null;
        if (header.Value.Kind != expectedKind)
        {
            throw DaemonProtocolException.Malformed(
                "The frame kind does not match the expected frame kind.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["expectedKind"] = ((byte)expectedKind).ToString(CultureInfo.InvariantCulture),
                    ["actualKind"] = ((byte)header.Value.Kind).ToString(CultureInfo.InvariantCulture),
                    ["correlationId"] = header.Value.CorrelationId.ToString(CultureInfo.InvariantCulture),
                });
        }
        var payload = await ReadBodyAsync(stream, header.Value, typeInfo, ct).ConfigureAwait(false);
        return new DaemonFrame<TPayload>(header.Value, payload);
    }

    /// <summary>Reads and decodes the body for a header previously returned by
    /// <see cref="ReadHeaderAsync"/>. Revalidates the header, rejects empty, BOM, non-object,
    /// null, trailing-token and unknown-discriminator bodies, and enforces the tightened control
    /// limit on control calls and replies.</summary>
    public static async ValueTask<TPayload> ReadBodyAsync<TPayload>(
        Stream stream,
        DaemonFrameHeader header,
        JsonTypeInfo<TPayload> typeInfo,
        CancellationToken ct = default)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        header.Validate();
        var details = FrameDetails(header);
        if (header.PayloadLength == 0)
        {
            throw DaemonProtocolException.Malformed(
                "The frame payload is empty; a JSON object is required.", details);
        }
        var limit = DaemonLimits.MaxPayloadBytes(header.Kind);
        if (header.PayloadLength > limit)
            throw DaemonProtocolException.FrameTooLarge(header.Kind, header.PayloadLength, limit);
        // The header bound is checked before this rent; no oversized body buffer is allocated.
        var buffer = ArrayPool<byte>.Shared.Rent(header.PayloadLength);
        try
        {
            try
            {
                await stream.ReadExactlyAsync(
                    buffer.AsMemory(0, header.PayloadLength), ct).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                details["expectedBodyBytes"] = header.PayloadLength.ToString(CultureInfo.InvariantCulture);
                throw DaemonProtocolException.Malformed(
                    "The connection ended inside a frame body.", details);
            }
            var payload = DeserializeBody(
                buffer.AsSpan(0, header.PayloadLength), header, details, typeInfo);
            ValidatePayloadLimit(header, payload);
            ValidateRequiredPayload(payload, details);
            return payload;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static int WritePayloadLimit(
        DaemonFrameKind kind,
        bool control,
        bool outcome)
    {
        if (control)
            return DaemonLimits.MaxControlFrameBytes;
        if (outcome)
            return DaemonLimits.MaxOperationOutcomeReplyBytes;
        return kind == DaemonFrameKind.Reply
            ? DaemonLimits.MaxCallFrameBytes
            : DaemonLimits.MaxPayloadBytes(kind);
    }

    private static JsonTypeInfo ResolveWriteTypeInfo(
        DaemonFrameKind kind,
        object payload,
        out bool control,
        out bool outcome)
    {
        control = false;
        outcome = false;
        switch (kind)
        {
            case DaemonFrameKind.Hello:
                return payload switch
                {
                    HelloRequest => DaemonProtocolJsonContext.Default.HelloRequest,
                    HelloResponse => DaemonProtocolJsonContext.Default.HelloResponse,
                    _ => throw InvalidPayload(kind, payload),
                };
            case DaemonFrameKind.Call:
                if (payload is not DaemonCall call)
                    throw InvalidPayload(kind, payload);
                control = IsControlCall(call);
                return DaemonProtocolJsonContext.Default.DaemonCall;
            case DaemonFrameKind.Reply:
                if (payload is not DaemonReply reply)
                    throw InvalidPayload(kind, payload);
                control = IsControlReply(reply);
                outcome = reply is OperationOutcomeReply;
                return DaemonProtocolJsonContext.Default.DaemonReply;
            case DaemonFrameKind.Event:
                if (payload is not DaemonStreamEvent)
                    throw InvalidPayload(kind, payload);
                return DaemonProtocolJsonContext.Default.DaemonStreamEvent;
            case DaemonFrameKind.StreamControl:
                if (payload is not DaemonStreamControl)
                    throw InvalidPayload(kind, payload);
                return DaemonProtocolJsonContext.Default.DaemonStreamControl;
            case DaemonFrameKind.Error:
                if (payload is not ApiError)
                    throw InvalidPayload(kind, payload);
                return DaemonProtocolJsonContext.Default.ApiError;
            case DaemonFrameKind.Ping:
                if (payload is not PingCall)
                    throw InvalidPayload(kind, payload);
                return DaemonProtocolJsonContext.Default.PingCall;
            case DaemonFrameKind.Pong:
                if (payload is not PongReply)
                    throw InvalidPayload(kind, payload);
                return DaemonProtocolJsonContext.Default.PongReply;
            default:
                throw DaemonProtocolException.Malformed(
                    "The frame kind is not defined.");
        }
    }

    private static ArgumentException InvalidPayload(DaemonFrameKind kind, object payload) =>
        new(
            $"A {kind} frame cannot carry payload type '{payload.GetType().Name}'.",
            nameof(payload));

    private static TPayload DeserializeBody<TPayload>(
        ReadOnlySpan<byte> body,
        DaemonFrameHeader header,
        Dictionary<string, string> details,
        JsonTypeInfo<TPayload> typeInfo)
        where TPayload : notnull
    {
        if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF)
        {
            throw DaemonProtocolException.Malformed(
                "The frame payload must not start with a UTF-8 byte-order mark.", details);
        }
        ValidateBodyShape(body, details);
        try
        {
            var payload = JsonSerializer.Deserialize(body, typeInfo);
            if (payload is null)
            {
                throw DaemonProtocolException.Malformed(
                    "The frame payload must be a non-null JSON object.", details);
            }
            return payload;
        }
        catch (JsonException exception)
        {
            details["reason"] = BoundedReason(exception.Message);
            throw DaemonProtocolException.Malformed(
                $"The frame payload is not a valid {header.Kind} payload.", details);
        }
        catch (NotSupportedException exception)
        {
            details["reason"] = BoundedReason(exception.Message);
            throw DaemonProtocolException.Malformed(
                $"The frame payload does not match a known {header.Kind} type.", details);
        }
        catch (InvalidOperationException exception)
        {
            details["reason"] = BoundedReason(exception.Message);
            throw DaemonProtocolException.Malformed(
                $"The frame payload does not match a known {header.Kind} type.", details);
        }
    }

    private static void ValidateBodyShape(
        ReadOnlySpan<byte> body,
        Dictionary<string, string> details)
    {
        try
        {
            var reader = new Utf8JsonReader(
                body,
                new JsonReaderOptions
                {
                    CommentHandling = JsonCommentHandling.Disallow,
                    AllowTrailingCommas = false,
                });
            if (!reader.Read())
            {
                throw DaemonProtocolException.Malformed(
                    "The frame payload is empty; a JSON object is required.", details);
            }
            if (reader.TokenType != JsonTokenType.StartObject || body[0] != (byte)'{')
            {
                throw DaemonProtocolException.Malformed(
                    "The frame payload must be a single JSON object.", details);
            }
            var depth = 0;
            var seenTypeDepths = new bool[66];
            while (true)
            {
                var token = reader.TokenType;
                var currentDepth = reader.CurrentDepth;
                if (token == JsonTokenType.StartObject)
                {
                    depth++;
                    if (currentDepth + 1 < seenTypeDepths.Length)
                        seenTypeDepths[currentDepth + 1] = false;
                }
                else if (token == JsonTokenType.StartArray)
                {
                    depth++;
                }
                else if (token is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    depth--;
                }
                else if (token == JsonTokenType.PropertyName
                    && currentDepth < seenTypeDepths.Length
                    && reader.ValueTextEquals("type"u8))
                {
                    if (seenTypeDepths[currentDepth])
                    {
                        throw DaemonProtocolException.Malformed(
                            "The frame payload contains a duplicate 'type' property.",
                            details);
                    }
                    seenTypeDepths[currentDepth] = true;
                }
                if (depth == 0)
                    break;
                if (!reader.Read())
                {
                    throw DaemonProtocolException.Malformed(
                        "The frame payload ended before the JSON object was complete.", details);
                }
            }
            if ((int)reader.BytesConsumed != body.Length)
            {
                throw DaemonProtocolException.Malformed(
                    "The frame payload must not contain trailing JSON tokens or bytes.", details);
            }
        }
        catch (JsonException exception)
        {
            details["reason"] = BoundedReason(exception.Message);
            throw DaemonProtocolException.Malformed(
                "The frame payload is not valid JSON.", details);
        }
    }

    private static string BoundedReason(string reason)
    {
        var redacted = ApiRedaction.RedactText(reason);
        return redacted.Length <= 512 ? redacted : redacted[..512];
    }

    private static Dictionary<string, string> FrameDetails(DaemonFrameHeader header) =>
        new(StringComparer.Ordinal)
        {
            ["frameKind"] = ((byte)header.Kind).ToString(CultureInfo.InvariantCulture),
            ["correlationId"] = header.CorrelationId.ToString(CultureInfo.InvariantCulture),
        };

    private static void ValidatePayloadLimit<TPayload>(
        DaemonFrameHeader header,
        TPayload payload)
    {
        int? limit = header.Kind switch
        {
            DaemonFrameKind.Call => payload is DaemonCall call && IsControlCall(call)
                ? DaemonLimits.MaxControlFrameBytes
                : null,
            DaemonFrameKind.Reply => payload switch
            {
                OperationOutcomeReply => DaemonLimits.MaxOperationOutcomeReplyBytes,
                DaemonReply reply when IsControlReply(reply) =>
                    DaemonLimits.MaxControlFrameBytes,
                _ => DaemonLimits.MaxCallFrameBytes,
            },
            _ => null,
        };
        if (limit is { } bound && header.PayloadLength > bound)
        {
            throw DaemonProtocolException.FrameTooLarge(header.Kind, header.PayloadLength, bound);
        }
    }

    private static void ValidateRequiredPayload<TPayload>(
        TPayload payload,
        Dictionary<string, string> details)
    {
        switch (payload)
        {
            case ApiError error:
                ValidateApiError(error, details);
                break;
            case StreamError { Error: { } streamError }:
                ValidateApiError(streamError, details);
                break;
            case OperationOutcomeReply { Error: { } outcomeError }:
                ValidateApiError(outcomeError, details);
                break;
        }
    }

    private static void ValidateApiError(ApiError error, Dictionary<string, string> details)
    {
        if (error.Code is null || error.Message is null)
        {
            throw DaemonProtocolException.Malformed(
                "The error payload is missing a required code or message.", details);
        }
    }

    private static bool IsControlCall(DaemonCall call) =>
        call is AcknowledgeResyncCall or StatusCall or StopCall or DrainCall or CancelDrainCall
            or ReloadCall;

    private static bool IsControlReply(DaemonReply reply) =>
        reply is AcknowledgeResyncReply or StatusReply or StopReply or DrainReply
            or ControlOkReply or ReloadReply;
}
