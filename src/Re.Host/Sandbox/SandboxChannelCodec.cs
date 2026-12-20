using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Host.Sandbox;

/// <summary>Outcome of reading one frame. End of stream between frames is distinct from a
/// truncated frame; malformed input becomes a typed error instead of an exception.</summary>
internal sealed record SandboxFrameReadResult
{
    internal SandboxFrame? Frame { get; private init; }
    internal SandboxChannelError? Error { get; private init; }
    internal bool IsEndOfStream { get; private init; }
    internal bool Succeeded => Frame is not null;

    internal static SandboxFrameReadResult Success(SandboxFrame frame) => new() { Frame = frame };

    internal static SandboxFrameReadResult Failure(SandboxChannelError error) => new() { Error = error };

    internal static SandboxFrameReadResult EndOfStream { get; } = new() { IsEndOfStream = true };
}

/// <summary>Outcome of validating and writing one frame.</summary>
internal sealed record SandboxChannelWriteResult
{
    internal bool Succeeded { get; private init; }
    internal SandboxChannelError? Error { get; private init; }

    internal static SandboxChannelWriteResult Success { get; } = new() { Succeeded = true };

    internal static SandboxChannelWriteResult Failure(SandboxChannelError error) => new() { Error = error };
}

/// <summary>Strict codec for the 4-byte big-endian length-prefixed, UTF-8 JSON channel. The reader
/// checks the declared length before allocating, handles partial reads, rejects invalid UTF-8,
/// duplicates, unknown or missing members, non-finite numbers, excess depth/collections and
/// trailing data. The writer validates the same bounds and closed payload before emitting bytes.</summary>
internal static class SandboxChannelCodec
{
    private static readonly SandboxWireJsonContext Json = SandboxWireJsonContext.Default;

    internal static async ValueTask<SandboxFrameReadResult> ReadFrameAsync(
        Stream input,
        SandboxChannelLimits limits,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var limitError = limits.Validate();
        if (limitError is not null)
            return SandboxFrameReadResult.Failure(limitError);

        var prefix = new byte[SandboxProtocol.LengthPrefixBytes];
        var prefixStatus = await ReadExactAsync(input, prefix, ct).ConfigureAwait(false);
        switch (prefixStatus)
        {
            case ReadStatus.EndOfStream:
                return SandboxFrameReadResult.EndOfStream;
            case ReadStatus.Truncated:
                return SandboxFrameReadResult.Failure(
                    new(SandboxChannelErrorReason.TruncatedFrame, "length prefix is truncated"));
        }

        var declaredLength = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (declaredLength == 0)
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame length is zero"));
        if (declaredLength > (uint)limits.MaxFrameBytes)
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.FrameTooLarge, "declared frame length exceeds the limit"));

        var payload = new byte[(int)declaredLength];
        var payloadStatus = await ReadExactAsync(input, payload, ct).ConfigureAwait(false);
        if (payloadStatus != ReadStatus.Complete)
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.TruncatedFrame, "frame payload is truncated"));

        return DecodeFrame(payload, limits);
    }

    internal static async ValueTask<SandboxChannelWriteResult> WriteFrameAsync(
        Stream output,
        SandboxFrame frame,
        SandboxChannelLimits limits,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(output);
        var limitError = limits.Validate();
        if (limitError is not null)
            return SandboxChannelWriteResult.Failure(limitError);

        var frameError = SandboxFrameRules.Validate(frame, limits);
        if (frameError is not null)
            return SandboxChannelWriteResult.Failure(frameError);

        byte[] payload;
        try
        {
            var envelope = new SandboxWireEnvelope
            {
                Version = frame.Version,
                Kind = SandboxFrameKinds.ToWire(frame.Kind),
                Sequence = frame.Sequence,
                InvocationId = frame.InvocationId,
                CallId = frame.CallId,
                Payload = ToWirePayload(frame.Payload),
            };
            payload = JsonSerializer.SerializeToUtf8Bytes(envelope, Json.SandboxWireEnvelope);
        }
        catch (JsonException)
        {
            return SandboxChannelWriteResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame could not be serialized"));
        }
        catch (ArgumentException)
        {
            return SandboxChannelWriteResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame could not be serialized"));
        }

        if (payload.Length == 0)
            return SandboxChannelWriteResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "serialized frame is empty"));
        if (payload.Length > limits.MaxFrameBytes)
            return SandboxChannelWriteResult.Failure(
                new(SandboxChannelErrorReason.FrameTooLarge, "serialized frame exceeds the limit"));

        var prefix = new byte[SandboxProtocol.LengthPrefixBytes];
        BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)payload.Length);
        await output.WriteAsync(prefix, ct).ConfigureAwait(false);
        await output.WriteAsync(payload, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
        return SandboxChannelWriteResult.Success;
    }

    private static SandboxFrameReadResult DecodeFrame(byte[] payload, SandboxChannelLimits limits)
    {
        string text;
        try
        {
            text = SandboxProtocol.StrictUtf8.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame is not valid UTF-8"));
        }

        var scanError = ScanJson(payload, limits);
        if (scanError is not null)
            return SandboxFrameReadResult.Failure(scanError);

        SandboxWireEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<SandboxWireEnvelope>(text, Json.SandboxWireEnvelope);
        }
        catch (JsonException)
        {
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame JSON is malformed"));
        }
        if (envelope is null)
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame JSON is null"));
        if (!SandboxFrameKinds.TryParse(envelope.Kind, out var kind))
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame kind is unknown"));
        if (envelope.Payload.ValueKind != JsonValueKind.Object)
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame payload must be an object"));

        SandboxFramePayload? mapped;
        try
        {
            mapped = DeserializePayload(kind, envelope.Payload.GetRawText());
        }
        catch (JsonException)
        {
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame payload is malformed"));
        }
        if (mapped is null)
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "frame payload is missing required fields"));

        var invocationId = envelope.InvocationId;
        if (invocationId is null)
            return SandboxFrameReadResult.Failure(
                new(SandboxChannelErrorReason.InvalidFrame, "invocationId is required"));

        var frame = new SandboxFrame(
            envelope.Version,
            kind,
            envelope.Sequence,
            invocationId,
            envelope.CallId,
            mapped);
        var frameError = SandboxFrameRules.Validate(frame, limits);
        return frameError is null
            ? SandboxFrameReadResult.Success(frame)
            : SandboxFrameReadResult.Failure(frameError);
    }

    private static SandboxChannelError? ScanJson(ReadOnlySpan<byte> payload, SandboxChannelLimits limits)
    {
        var readerOptions = new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = SandboxProtocol.MaximumDepth,
        };
        try
        {
            var reader = new Utf8JsonReader(payload, readerOptions);
            var depth = 0;
            var rootValues = 0;
            var arrayStack = new bool[limits.MaxDepth + 1];
            var countStack = new int[limits.MaxDepth + 1];
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                    {
                        if (depth == 0)
                        {
                            rootValues++;
                            if (rootValues > 1)
                                return new(
                                    SandboxChannelErrorReason.InvalidFrame,
                                    "frame contains trailing JSON values");
                        }

                        if (depth > 0 && arrayStack[depth])
                        {
                            countStack[depth]++;
                            if (countStack[depth] > limits.MaxCollectionItems)
                                return new(
                                    SandboxChannelErrorReason.CollectionTooLarge,
                                    "array exceeds the collection limit");
                        }

                        depth++;
                        if (depth > limits.MaxDepth)
                            return new(
                                SandboxChannelErrorReason.DepthExceeded,
                                "JSON depth exceeds the limit");
                        arrayStack[depth] = reader.TokenType == JsonTokenType.StartArray;
                        countStack[depth] = 0;
                        break;
                    }
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                    {
                        if (depth == 0)
                            return new(SandboxChannelErrorReason.InvalidFrame, "unexpected JSON end");
                        depth--;
                        break;
                    }
                    default:
                    {
                        if (depth == 0)
                        {
                            rootValues++;
                            if (rootValues > 1)
                                return new(
                                    SandboxChannelErrorReason.InvalidFrame,
                                    "frame contains trailing JSON values");
                        }

                        if (depth > 0 && arrayStack[depth])
                        {
                            countStack[depth]++;
                            if (countStack[depth] > limits.MaxCollectionItems)
                                return new(
                                    SandboxChannelErrorReason.CollectionTooLarge,
                                    "array exceeds the collection limit");
                        }

                        break;
                    }
                }
            }

            return depth == 0
                ? null
                : new(SandboxChannelErrorReason.InvalidFrame, "unterminated JSON value");
        }
        catch (JsonException)
        {
            return new(SandboxChannelErrorReason.InvalidFrame, "frame JSON is invalid");
        }
    }

    private static async ValueTask<ReadStatus> ReadExactAsync(
        Stream input,
        Memory<byte> buffer,
        CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await input.ReadAsync(buffer[offset..], ct).ConfigureAwait(false);
            if (read == 0)
                return offset == 0 ? ReadStatus.EndOfStream : ReadStatus.Truncated;
            offset += read;
        }

        return ReadStatus.Complete;
    }

    private static JsonElement ToWirePayload(SandboxFramePayload payload) => payload switch
    {
        SandboxHelloPayload hello => JsonSerializer.SerializeToElement(
            new SandboxWireHandshakePayload
            {
                ProfileId = hello.ProfileId,
                ProfileVersion = hello.ProfileVersion,
                DescriptorDigest = hello.DescriptorDigest,
                SessionId = hello.SessionId,
            },
            Json.SandboxWireHandshakePayload),
        SandboxReadyPayload ready => JsonSerializer.SerializeToElement(
            new SandboxWireHandshakePayload
            {
                ProfileId = ready.ProfileId,
                ProfileVersion = ready.ProfileVersion,
                DescriptorDigest = ready.DescriptorDigest,
                SessionId = ready.SessionId,
            },
            Json.SandboxWireHandshakePayload),
        SandboxInvokePayload invoke => JsonSerializer.SerializeToElement(
            new SandboxWireInvokePayload { Operation = invoke.Operation },
            Json.SandboxWireInvokePayload),
        SandboxRequestPayload request => JsonSerializer.SerializeToElement(
            new SandboxWireRequestPayload
            {
                Operation = request.Operation,
                ResourceId = request.ResourceId,
                Arguments = request.Arguments,
            },
            Json.SandboxWireRequestPayload),
        SandboxResponsePayload response => JsonSerializer.SerializeToElement(
            new SandboxWireValuePayload { Value = response.Value },
            Json.SandboxWireValuePayload),
        SandboxCancelPayload cancel => JsonSerializer.SerializeToElement(
            new SandboxWireCodePayload { Code = cancel.Code },
            Json.SandboxWireCodePayload),
        SandboxResultPayload result => JsonSerializer.SerializeToElement(
            new SandboxWireValuePayload { Value = result.Value },
            Json.SandboxWireValuePayload),
        SandboxFailurePayload failure => JsonSerializer.SerializeToElement(
            new SandboxWireFailurePayload { Code = failure.Code, Message = failure.Message },
            Json.SandboxWireFailurePayload),
        SandboxCancelledPayload cancelled => JsonSerializer.SerializeToElement(
            new SandboxWireCodePayload { Code = cancelled.Code },
            Json.SandboxWireCodePayload),
        _ => throw new ArgumentOutOfRangeException(nameof(payload), payload, "unknown frame payload"),
    };

    private static SandboxFramePayload? DeserializePayload(SandboxFrameKind kind, string raw)
    {
        switch (kind)
        {
            case SandboxFrameKind.Hello:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireHandshakePayload>(raw, Json.SandboxWireHandshakePayload);
                return wire is { ProfileId: { } profileId, DescriptorDigest: { } digest, SessionId: { } sessionId }
                    ? new SandboxHelloPayload(profileId, wire.ProfileVersion, digest, sessionId)
                    : null;
            }
            case SandboxFrameKind.Ready:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireHandshakePayload>(raw, Json.SandboxWireHandshakePayload);
                return wire is { ProfileId: { } profileId, DescriptorDigest: { } digest, SessionId: { } sessionId }
                    ? new SandboxReadyPayload(profileId, wire.ProfileVersion, digest, sessionId)
                    : null;
            }
            case SandboxFrameKind.Invoke:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireInvokePayload>(raw, Json.SandboxWireInvokePayload);
                return wire is { Operation: { } operation }
                    ? new SandboxInvokePayload(operation)
                    : null;
            }
            case SandboxFrameKind.Request:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireRequestPayload>(raw, Json.SandboxWireRequestPayload);
                return wire is { Operation: { } operation, Arguments: { } arguments }
                    ? new SandboxRequestPayload(operation, wire.ResourceId, arguments)
                    : null;
            }
            case SandboxFrameKind.Response:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireValuePayload>(raw, Json.SandboxWireValuePayload);
                return wire is { Value: { } value }
                    ? new SandboxResponsePayload(value)
                    : null;
            }
            case SandboxFrameKind.Cancel:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireCodePayload>(raw, Json.SandboxWireCodePayload);
                return wire is { Code: { } code }
                    ? new SandboxCancelPayload(code)
                    : null;
            }
            case SandboxFrameKind.Result:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireValuePayload>(raw, Json.SandboxWireValuePayload);
                return wire is { Value: { } value }
                    ? new SandboxResultPayload(value)
                    : null;
            }
            case SandboxFrameKind.Failure:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireFailurePayload>(raw, Json.SandboxWireFailurePayload);
                return wire is { Code: { } code, Message: { } message }
                    ? new SandboxFailurePayload(code, message)
                    : null;
            }
            case SandboxFrameKind.Cancelled:
            {
                var wire = JsonSerializer.Deserialize<SandboxWireCodePayload>(raw, Json.SandboxWireCodePayload);
                return wire is { Code: { } code }
                    ? new SandboxCancelledPayload(code)
                    : null;
            }
            default:
                return null;
        }
    }

    private enum ReadStatus
    {
        Complete,
        EndOfStream,
        Truncated,
    }
}

internal sealed class SandboxWireEnvelope
{
    [JsonPropertyName("version"), JsonRequired]
    public int Version { get; init; }

    [JsonPropertyName("kind"), JsonRequired]
    public string? Kind { get; init; }

    [JsonPropertyName("sequence"), JsonRequired]
    public long Sequence { get; init; }

    [JsonPropertyName("invocationId"), JsonRequired]
    public string? InvocationId { get; init; }

    [JsonPropertyName("callId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CallId { get; init; }

    [JsonPropertyName("payload"), JsonRequired]
    public JsonElement Payload { get; init; }
}

internal sealed class SandboxWireHandshakePayload
{
    [JsonPropertyName("profileId"), JsonRequired]
    public string? ProfileId { get; init; }

    [JsonPropertyName("profileVersion"), JsonRequired]
    public int ProfileVersion { get; init; }

    [JsonPropertyName("descriptorDigest"), JsonRequired]
    public string? DescriptorDigest { get; init; }

    [JsonPropertyName("sessionId"), JsonRequired]
    public string? SessionId { get; init; }
}

internal sealed class SandboxWireInvokePayload
{
    [JsonPropertyName("operation"), JsonRequired]
    public string? Operation { get; init; }
}

internal sealed class SandboxWireRequestPayload
{
    [JsonPropertyName("operation"), JsonRequired]
    public string? Operation { get; init; }

    [JsonPropertyName("resourceId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResourceId { get; init; }

    [JsonPropertyName("arguments"), JsonRequired]
    public string? Arguments { get; init; }
}

internal sealed class SandboxWireValuePayload
{
    [JsonPropertyName("value"), JsonRequired]
    public string? Value { get; init; }
}

internal sealed class SandboxWireCodePayload
{
    [JsonPropertyName("code"), JsonRequired]
    public string? Code { get; init; }
}

internal sealed class SandboxWireFailurePayload
{
    [JsonPropertyName("code"), JsonRequired]
    public string? Code { get; init; }

    [JsonPropertyName("message"), JsonRequired]
    public string? Message { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    AllowTrailingCommas = false,
    NumberHandling = JsonNumberHandling.Strict,
    RespectNullableAnnotations = true,
    MaxDepth = SandboxProtocol.MaximumDepth)]
[JsonSerializable(typeof(SandboxWireEnvelope))]
[JsonSerializable(typeof(SandboxWireHandshakePayload))]
[JsonSerializable(typeof(SandboxWireInvokePayload))]
[JsonSerializable(typeof(SandboxWireRequestPayload))]
[JsonSerializable(typeof(SandboxWireValuePayload))]
[JsonSerializable(typeof(SandboxWireCodePayload))]
[JsonSerializable(typeof(SandboxWireFailurePayload))]
internal sealed partial class SandboxWireJsonContext : JsonSerializerContext;

/// <summary>Result of encoding one host call reply into a Response frame value.</summary>
internal sealed record SandboxHostCallEncodeResult(
    string? Envelope,
    SandboxChannelError? Error)
{
    internal bool Succeeded => Envelope is not null && Error is null;
}

/// <summary>Result of decoding one Response frame value into a host call reply.</summary>
internal sealed record SandboxHostCallDecodeResult(
    SandboxHostCallReply? Reply,
    SandboxChannelError? Error)
{
    internal bool Succeeded => Reply is not null && Error is null;
}

/// <summary>Strict codec for the bounded JSON envelope carried in a Response frame value:
/// <c>{"ok":true,"value":"..."}</c> or <c>{"ok":false,"code":"...","message":"..."}</c>.
/// Malformed JSON, unknown fields, duplicate fields, wrong value kinds, missing required fields
/// and out-of-bound strings are refused.</summary>
internal static class SandboxHostCallCodec
{
    private const int EnvelopeMaximumDepth = 4;

    internal static SandboxHostCallEncodeResult Encode(
        SandboxHostCallReply? reply,
        SandboxChannelLimits? limits = null)
    {
        var effective = limits ?? SandboxChannelLimits.Default;
        var limitError = effective.Validate();
        if (limitError is not null)
            return new(null, limitError);
        if (reply is null)
            return new(null, new(
                SandboxChannelErrorReason.InvalidFrame,
                "host call reply is null"));
        var replyError = reply.Validate(effective);
        if (replyError is not null)
            return new(null, replyError);

        byte[] bytes;
        try
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
                   {
                       Indented = false,
                       SkipValidation = false,
                   }))
            {
                writer.WriteStartObject();
                writer.WriteBoolean("ok", reply.Succeeded);
                if (reply.Succeeded)
                {
                    if (reply.Value is not null)
                        writer.WriteString("value", reply.Value);
                }
                else
                {
                    writer.WriteString("code", reply.Code!);
                    if (reply.Message is not null)
                        writer.WriteString("message", reply.Message);
                }

                writer.WriteEndObject();
            }

            bytes = stream.ToArray();
        }
        catch (ArgumentException)
        {
            return new(null, new(
                SandboxChannelErrorReason.InvalidFrame,
                "host call reply could not be encoded"));
        }

        if (bytes.Length > effective.MaxStringBytes)
        {
            return new(null, new(
                SandboxChannelErrorReason.StringTooLarge,
                "encoded host call reply exceeds the string limit"));
        }

        try
        {
            return new(SandboxProtocol.StrictUtf8.GetString(bytes), null);
        }
        catch (DecoderFallbackException)
        {
            return new(null, new(
                SandboxChannelErrorReason.InvalidFrame,
                "host call reply is not valid Unicode"));
        }
    }

    internal static SandboxHostCallDecodeResult Decode(
        string? envelope,
        SandboxChannelLimits? limits = null)
    {
        var effective = limits ?? SandboxChannelLimits.Default;
        var limitError = effective.Validate();
        if (limitError is not null)
            return new(null, limitError);
        if (envelope is null)
            return new(null, Invalid("host call reply envelope is required"));
        if (!SandboxFieldValidation.IsBoundedString(envelope, effective.MaxStringBytes))
        {
            return new(null, new(
                SandboxChannelErrorReason.StringTooLarge,
                "host call reply envelope exceeds the string limit or is not valid Unicode"));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(envelope, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = EnvelopeMaximumDepth,
            });
        }
        catch (JsonException)
        {
            return new(null, Invalid("host call reply envelope is malformed"));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(null, Invalid("host call reply envelope must be an object"));

            var seenOk = false;
            var seenValue = false;
            var seenCode = false;
            var seenMessage = false;
            bool? ok = null;
            string? value = null;
            string? code = null;
            string? message = null;
            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "ok":
                        if (seenOk)
                            return new(null, Duplicate("ok"));
                        seenOk = true;
                        if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            return new(null, Invalid("host call ok must be a boolean"));
                        ok = property.Value.GetBoolean();
                        break;
                    case "value":
                        if (seenValue)
                            return new(null, Duplicate("value"));
                        seenValue = true;
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return new(null, Invalid("host call value must be a string"));
                        value = property.Value.GetString();
                        break;
                    case "code":
                        if (seenCode)
                            return new(null, Duplicate("code"));
                        seenCode = true;
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return new(null, Invalid("host call code must be a string"));
                        code = property.Value.GetString();
                        break;
                    case "message":
                        if (seenMessage)
                            return new(null, Duplicate("message"));
                        seenMessage = true;
                        if (property.Value.ValueKind != JsonValueKind.String)
                            return new(null, Invalid("host call message must be a string"));
                        message = property.Value.GetString();
                        break;
                    default:
                        return new(null, Invalid("host call reply contains an unknown field"));
                }
            }

            if (ok is null)
                return new(null, Invalid("host call ok field is required"));

            SandboxHostCallReply reply;
            if (ok.Value)
            {
                if (seenCode || seenMessage)
                {
                    return new(null, Invalid(
                        "successful host call reply must not carry code or message"));
                }

                reply = new SandboxHostCallReply(true, Value: value);
            }
            else
            {
                if (seenValue)
                    return new(null, Invalid("failed host call reply must not carry a value"));
                if (!seenCode || string.IsNullOrEmpty(code))
                    return new(null, Invalid("failed host call reply requires a code"));
                reply = new SandboxHostCallReply(false, Code: code, Message: message);
            }

            var replyError = reply.Validate(effective);
            return replyError is null
                ? new(reply, null)
                : new(null, replyError);
        }
    }

    private static SandboxChannelError Invalid(string detail) =>
        new(SandboxChannelErrorReason.InvalidFrame, detail);

    private static SandboxChannelError Duplicate(string field) =>
        new(SandboxChannelErrorReason.InvalidFrame, $"host call reply field '{field}' is duplicated");
}
