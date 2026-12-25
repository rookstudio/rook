using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>Outcome of reading one client <c>Call</c> frame body: either a decoded closed
/// <see cref="DaemonCall"/> or a syntactically valid call whose discriminator this protocol
/// version does not implement (answered with <c>daemon.unsupported-method</c> while keeping the
/// connection open).</summary>
internal abstract record DaemonCallBody;

internal sealed record ParsedDaemonCall(DaemonCall Call) : DaemonCallBody;

internal sealed record UnsupportedDaemonCall(string Method) : DaemonCallBody;

/// <summary>Reads one <c>Call</c> frame body from the stream with the same bounded envelope rules
/// as <see cref="DaemonFrameCodec"/> and maps an unknown discriminator to a typed
/// <see cref="UnsupportedDaemonCall"/> instead of poisoning the connection. The body bytes are
/// validated as a single bounded JSON object, the top-level <c>type</c> discriminator is read with
/// <see cref="Utf8JsonReader"/>, and only known calls are deserialized through the
/// source-generated <see cref="DaemonProtocolJsonContext"/>.</summary>
internal static class DaemonCallFrameReader
{
    private static readonly FrozenSet<string> KnownDiscriminators = FrozenSet.ToFrozenSet(
        [
            // Queries, plans and single-step calls.
            "get-overview",
            "get-game",
            "get-doctor-report",
            "query-instance-diagnostics",
            "get-last-instance-diagnostics",
            "read-instance-log",
            "query-targets",
            "get-target",
            "plan-target-switch",
            "query-checkpoints",
            "preview-launch",
            "query-content-profiles",
            "get-content-profile",
            "search-content",
            "plan-content",
            "set-content-enabled",
            "reorder-content",
            "sort-content",
            "get-deployment-state",
            "plan-deployment",
            "verify-deployment",
            "plan-deployment-purge",
            "query-pack-generations",
            "check-pack",
            "plan-pack-apply",
            "plan-pack-rollback",
            "query-content-updates",
            "plan-content-update-check",
            "set-content-update-policy",
            "plan-content-update",
            "query-accounts",
            "query-account-bindings",
            "set-account-binding",
            "edit-surface",
            "plan-surface-install",
            "plan-surface-form",
            "plan-surface-exchange",
            "exchange-surface",
            "install-surface-package",
            "submit-surface-form",
            "submit-surface-exchange",
            "query-operations",
            "get-operation",
            "cancel-operation",
            "answer-prompt",
            "get-settings",
            "get-setting",
            "set-setting",
            "get-local-identity",
            "rename-local-identity",
            "query-modules",
            "get-module",
            "query-module-registry",
            "query-application-install-triggers",
            "plan-module-install",
            "plan-module-unsandboxed-grant",
            "plan-module-unsandboxed-revoke",
            // Operation starts.
            "select-target",
            "create-target",
            "delete-target",
            "create-checkpoint",
            "restore-checkpoint",
            "launch",
            "apply-content",
            "apply-deployment",
            "ingest-deployment",
            "purge-deployment",
            "apply-pack",
            "pin-pack",
            "rollback-pack",
            "check-content-update",
            "apply-content-update",
            "start-login",
            "refresh-account",
            "remove-account",
            "install-module",
            "grant-module-unsandboxed",
            "revoke-module-unsandboxed",
            // Outcome read and stream opens.
            "get-operation-outcome",
            "watch-operation",
            "watch-state",
            // Daemon control.
            "acknowledge-resync",
            "status",
            "stop",
            "drain",
            "cancel-drain",
            "reload",
        ],
        StringComparer.Ordinal);

    internal static async ValueTask<DaemonCallBody> ReadBodyAsync(
        Stream stream,
        DaemonFrameHeader header,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (header.Kind != DaemonFrameKind.Call)
            throw Malformed("The frame kind is not a call.");
        var length = header.PayloadLength;
        if (length == 0)
            throw Malformed("The frame payload is empty; a JSON object is required.");
        var limit = DaemonLimits.MaxCallFrameBytes;
        if (length > limit)
            throw DaemonProtocolException.FrameTooLarge(DaemonFrameKind.Call, length, limit);
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            try
            {
                await stream.ReadExactlyAsync(buffer.AsMemory(0, length), ct).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                throw Malformed(
                    "The connection ended inside a frame body.",
                    ("expectedBodyBytes", length.ToString(CultureInfo.InvariantCulture)));
            }
            var body = buffer.AsSpan(0, length);
            ValidateEnvelope(body);
            var discriminator = ReadTopLevelDiscriminator(body);
            if (discriminator is null)
                throw Malformed("The call payload is missing its 'type' discriminator.");
            if (!KnownDiscriminators.Contains(discriminator))
                return new UnsupportedDaemonCall(discriminator);
            try
            {
                var call = JsonSerializer.Deserialize(
                    body, DaemonProtocolJsonContext.Default.DaemonCall);
                if (call is null)
                    throw Malformed("The frame payload must be a non-null JSON object.");
                if (IsControlCall(call) && header.PayloadLength > DaemonLimits.MaxControlFrameBytes)
                {
                    throw DaemonProtocolException.FrameTooLarge(
                        DaemonFrameKind.Call,
                        header.PayloadLength,
                        DaemonLimits.MaxControlFrameBytes);
                }
                return new ParsedDaemonCall(call);
            }
            catch (JsonException exception)
            {
                throw Malformed(
                    "The frame payload is not a valid call.",
                    ("reason", BoundReason(exception.Message)));
            }
            catch (NotSupportedException exception)
            {
                throw Malformed(
                    "The frame payload does not match a known call type.",
                    ("reason", BoundReason(exception.Message)));
            }
            catch (InvalidOperationException exception)
            {
                throw Malformed(
                    "The frame payload does not match a known call type.",
                    ("reason", BoundReason(exception.Message)));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ValidateEnvelope(ReadOnlySpan<byte> body)
    {
        if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF)
        {
            throw Malformed(
                "The frame payload must not start with a UTF-8 byte-order mark.");
        }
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
                throw Malformed("The frame payload is empty; a JSON object is required.");
            if (reader.TokenType != JsonTokenType.StartObject || body[0] != (byte)'{')
                throw Malformed("The frame payload must be a single JSON object.");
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
                        throw Malformed(
                            "The frame payload contains a duplicate 'type' property.");
                    }
                    seenTypeDepths[currentDepth] = true;
                }
                if (depth == 0)
                    break;
                if (!reader.Read())
                {
                    throw Malformed(
                        "The frame payload ended before the JSON object was complete.");
                }
            }
            if ((int)reader.BytesConsumed != body.Length)
            {
                throw Malformed(
                    "The frame payload must not contain trailing JSON tokens or bytes.");
            }
        }
        catch (JsonException exception)
        {
            throw Malformed(
                "The frame payload is not valid JSON.",
                ("reason", BoundReason(exception.Message)));
        }
    }

    private static string? ReadTopLevelDiscriminator(ReadOnlySpan<byte> body)
    {
        var reader = new Utf8JsonReader(
            body,
            new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName
                || reader.CurrentDepth != 1
                || !reader.ValueTextEquals("type"u8))
            {
                continue;
            }
            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                throw Malformed("The call 'type' discriminator must be a JSON string.");
            return reader.GetString();
        }
        return null;
    }

    private static bool IsControlCall(DaemonCall call) =>
        call is AcknowledgeResyncCall or StatusCall or StopCall or DrainCall or CancelDrainCall
            or ReloadCall;

    private static string BoundReason(string? reason)
    {
        var redacted = ApiRedaction.RedactText(reason ?? string.Empty);
        return redacted.Length <= 512 ? redacted : redacted[..512];
    }

    private static DaemonProtocolException Malformed(
        string message,
        params (string Key, string Value)[] details)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["frameKind"] = ((byte)DaemonFrameKind.Call).ToString(CultureInfo.InvariantCulture),
        };
        foreach (var (key, value) in details)
            map[key] = value;
        return DaemonProtocolException.Malformed(message, map);
    }
}
