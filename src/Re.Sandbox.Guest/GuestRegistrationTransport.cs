using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Re.Sandbox.Guest;

/// <summary>Registration-only transport for guest registration results that exceed the normal
/// bounded host-call reply envelope. Small values use the normal envelope; rich values use a
/// compact compressed envelope in one roundtrip when it fits, otherwise bounded host-call chunks.
/// Every other host call keeps the strict 64 KiB envelope bounds.</summary>
public static class GuestRegistrationTransport
{
    /// <summary>Host-call operation that opens a bounded registration chunk upload.</summary>
    public const string BeginOperation = "guest.registration.begin";

    /// <summary>Host-call operation that appends one bounded registration chunk.</summary>
    public const string ChunkOperation = "guest.registration.chunk";

    /// <summary>Host-call operation that commits a completed registration chunk upload.</summary>
    public const string CommitOperation = "guest.registration.commit";

    /// <summary>Registration value property holding a compact inline registration payload.</summary>
    public const string InlineProperty = "registrationPayload";

    /// <summary>Encoding token for a gzip-compressed base64 inline registration payload.</summary>
    public const string InlineEncoding = "gzip+base64";

    /// <summary>Schema version for every registration transport document.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Largest accepted decompressed or chunked registration value, in UTF-8 bytes.</summary>
    public const int MaxRegistrationBytes = 4 * 1024 * 1024;

    /// <summary>Largest raw bytes one registration chunk host call may carry.</summary>
    public const int MaxChunkBytes = 24 * 1024;

    /// <summary>Largest base64 characters an inline compressed payload may carry.</summary>
    public const int MaxInlineBase64Length = GuestHostReplyCodec.MaxReplyBytes;

    /// <summary>Largest compressed bytes an inline registration payload may carry.</summary>
    public const int MaxInlineCompressedBytes = (MaxInlineBase64Length / 4) * 3;

    /// <summary>Attempts to encode a registration value into one bounded reply envelope. The
    /// normal envelope is preferred; when it is too large a bounded compressed envelope is tried.
    /// On overflow, returns the already serialized value for staging, or null if too large.</summary>
    public static bool TryEncodeInline(
        JsonElement value,
        out string replyJson,
        out byte[]? overflow)
    {
        overflow = null;
        if (GuestHostReplyCodec.TrySerialize(new GuestHostCallReply(true, value), out replyJson))
            return true;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, GuestJson.Options);
        if (bytes.Length > MaxRegistrationBytes)
            return false;
        overflow = bytes;

        var compressed = Compress(bytes);
        if (compressed.LongLength > MaxInlineCompressedBytes)
            return false;
        var payload = new GuestRegistrationInlinePayload(
            SchemaVersion,
            InlineEncoding,
            Convert.ToBase64String(compressed),
            bytes.LongLength);
        var marker = JsonSerializer.SerializeToElement(new { registrationPayload = payload }, GuestJson.Options);
        return GuestHostReplyCodec.TrySerialize(
            new GuestHostCallReply(true, marker),
            out replyJson);
    }

    /// <summary>Attempts to decode an inline compressed registration payload. Returns false when
    /// the value is not an inline payload and should be consumed as an ordinary registration
    /// result; returns true with either the decoded value or an error when a marker is present.</summary>
    public static bool TryDecodeInline(
        JsonElement? value,
        out JsonElement? decoded,
        out string? error)
    {
        decoded = null;
        error = null;
        if (value is not { } element || element.ValueKind != JsonValueKind.Object)
            return false;
        var root = element;
        if (!root.TryGetProperty(InlineProperty, out var markerElement))
            return false;

        var propertyCount = 0;
        foreach (var property in root.EnumerateObject())
        {
            propertyCount++;
            if (!string.Equals(property.Name, InlineProperty, StringComparison.Ordinal))
            {
                error = "The guest registration payload carries an unexpected property.";
                return true;
            }
        }
        if (propertyCount != 1)
        {
            error = "The guest registration payload marker is invalid.";
            return true;
        }

        GuestRegistrationInlinePayload? payload;
        try
        {
            payload = markerElement.Deserialize<GuestRegistrationInlinePayload>(GuestJson.StrictOptions);
        }
        catch (JsonException)
        {
            error = "The guest registration payload marker is invalid.";
            return true;
        }
        if (payload is null
            || payload.SchemaVersion != SchemaVersion
            || !string.Equals(payload.Encoding, InlineEncoding, StringComparison.Ordinal))
        {
            error = "The guest registration payload marker is unsupported.";
            return true;
        }
        if (payload.Size < 0 || payload.Size > MaxRegistrationBytes)
        {
            error = "The guest registration payload size is outside the bounded size.";
            return true;
        }
        if (string.IsNullOrEmpty(payload.Data)
            || payload.Data.Length > MaxInlineBase64Length
            || payload.Data.Length % 4 != 0
            || !IsStrictBase64(payload.Data))
        {
            error = "The guest registration payload data is invalid.";
            return true;
        }

        byte[] compressed;
        try
        {
            compressed = Convert.FromBase64String(payload.Data);
        }
        catch (FormatException)
        {
            error = "The guest registration payload data is not valid base64.";
            return true;
        }
        if (compressed.Length == 0 || compressed.Length > MaxInlineCompressedBytes)
        {
            error = "The guest registration payload data is outside the bounded size.";
            return true;
        }

        byte[] bytes;
        try
        {
            bytes = Decompress(compressed, payload.Size);
        }
        catch (InvalidDataException)
        {
            error = "The guest registration payload is not valid compressed data.";
            return true;
        }
        if (bytes.LongLength != payload.Size)
        {
            error = "The guest registration payload size does not match its data.";
            return true;
        }

        string json;
        try
        {
            json = new UTF8Encoding(
                encoderShouldEmitUTF8Identifier: false,
                throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            error = "The guest registration payload is not valid UTF-8.";
            return true;
        }

        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(json, MaxRegistrationBytes, maxDepth: 64);
        }
        catch (JsonException)
        {
            error = "The guest registration payload is not valid strict JSON.";
            return true;
        }
        using (document)
        {
            var parsed = document.RootElement;
            if (parsed.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(parsed) is not null)
            {
                error = "The guest registration payload must be a strict JSON object without duplicate fields.";
                return true;
            }
            decoded = parsed.Clone();
            return true;
        }
    }

    /// <summary>Uploads a registration value over bounded host-call chunks and returns the staged
    /// marker the worker reports in its terminal result.</summary>
    public static ValueTask<GuestRegistrationStagedResult> StageAsync(
        IGuestHostTransport transport,
        byte[] valueJson,
        CancellationToken ct = default) =>
        StageAsync(new GuestHostCaller(transport), valueJson, MaxRegistrationBytes, ct);

    internal static async ValueTask<GuestRegistrationStagedResult> StageAsync(
        GuestHostCaller caller, byte[] valueJson, int maxBytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(valueJson);
        if (valueJson.LongLength > maxBytes)
        {
            throw new GuestHostCallException(
                ChunkOperation,
                "result.too-large",
                "Staged result exceeds the bounded transfer size.");
        }

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(valueJson));
        var size = valueJson.LongLength;
        await caller.CallDiscardAsync(
                BeginOperation,
                null,
                new GuestRegistrationBeginRequest(SchemaVersion, sha256, size),
                ct)
            .ConfigureAwait(false);
        var offset = 0;
        while (offset < valueJson.Length)
        {
            ct.ThrowIfCancellationRequested();
            var length = Math.Min(MaxChunkBytes, valueJson.Length - offset);
            var data = Convert.ToBase64String(valueJson, offset, length);
            await caller.CallDiscardAsync(
                    ChunkOperation,
                    null,
                    new GuestRegistrationChunkRequest(SchemaVersion, sha256, offset, data),
                    ct)
                .ConfigureAwait(false);
            offset += length;
        }
        var commit = await caller.CallValueAsync<GuestRegistrationCommitReply>(
                CommitOperation,
                null,
                new GuestRegistrationCommitRequest(SchemaVersion, sha256),
                ct)
            .ConfigureAwait(false);
        if (commit.SchemaVersion != SchemaVersion || commit.Size != size)
        {
            throw new GuestHostCallException(
                CommitOperation,
                "registration.invalid",
                "The host registration commit returned an invalid result.");
        }
        return new GuestRegistrationStagedResult(SchemaVersion, sha256, size);
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(bytes, 0, bytes.Length);
        return output.ToArray();
    }

    private static byte[] Decompress(byte[] compressed, long expectedSize)
    {
        using var input = new MemoryStream(compressed, writable: false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream((int)Math.Min(expectedSize, 64 * 1024));
        var buffer = new byte[8192];
        long total = 0;
        while (true)
        {
            var read = gzip.Read(buffer, 0, buffer.Length);
            if (read == 0)
                break;
            total += read;
            if (total > expectedSize || total > MaxRegistrationBytes)
            {
                throw new InvalidDataException(
                    "The decompressed registration payload exceeds its declared or bounded size.");
            }
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static bool IsStrictBase64(string value)
    {
        foreach (var character in value)
        {
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
                or (>= '0' and <= '9') or '+' or '/' or '='))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>Compact registration value marker embedded in one bounded reply envelope.</summary>
public sealed record GuestRegistrationInlinePayload(
    int SchemaVersion,
    string Encoding,
    string Data,
    long Size);

/// <summary>Request opening a bounded registration chunk upload.</summary>
public sealed record GuestRegistrationBeginRequest(int SchemaVersion, string Sha256, long Size);

/// <summary>Request appending one bounded registration chunk at a byte offset.</summary>
public sealed record GuestRegistrationChunkRequest(
    int SchemaVersion,
    string Sha256,
    long Offset,
    string Data);

/// <summary>Request committing a completed registration chunk upload.</summary>
public sealed record GuestRegistrationCommitRequest(int SchemaVersion, string Sha256);

/// <summary>Host reply confirming the committed registration byte count.</summary>
public sealed record GuestRegistrationCommitReply(int SchemaVersion, long Size);

/// <summary>Terminal marker reported after a registration value was staged in chunks.</summary>
public sealed record GuestRegistrationStagedResult(int SchemaVersion, string Sha256, long Size);
