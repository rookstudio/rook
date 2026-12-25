using System.Text.Json;

namespace Re.Sandbox.Guest;

/// <summary>The abstract host-call transport a guest runtime uses for every host-owned operation.
/// The worker adapter implements this over the framed sandbox channel; the runtime never opens a
/// socket, reads the process environment or touches host files outside its bootstrap roots.</summary>
public interface IGuestHostTransport
{
    /// <summary>Invokes one host operation. <paramref name="arguments"/> is JSON and the returned
    /// text must be a <see cref="GuestHostCallReply"/> envelope encoded by
    /// <see cref="GuestHostReplyCodec"/>.</summary>
    ValueTask<string> CallAsync(
        string operation,
        string? resourceId,
        string arguments,
        CancellationToken ct = default);
}

/// <summary>Strict host-call reply envelope: <c>ok</c> plus either <c>value</c> or
/// <c>errorCode</c>/<c>errorMessage</c>.</summary>
public sealed record GuestHostCallReply(
    bool Ok,
    JsonElement? Value = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

/// <summary>Bounded constants and strict codec for <see cref="GuestHostCallReply"/>.</summary>
public static class GuestHostReplyCodec
{
    /// <summary>Largest accepted reply envelope, in UTF-8 bytes.</summary>
    public const int MaxReplyBytes = 64 * 1024;

    /// <summary>Largest accepted request argument JSON, in UTF-8 bytes.</summary>
    public const int MaxRequestBytes = 64 * 1024;

    /// <summary>Largest accepted error code, in UTF-8 bytes.</summary>
    public const int MaxErrorCodeBytes = 128;

    /// <summary>Largest accepted error message, in UTF-8 bytes.</summary>
    public const int MaxErrorMessageBytes = 2048;

    /// <summary>Largest accepted operation or resource token, in UTF-8 bytes.</summary>
    public const int MaxTokenBytes = 256;

    private static readonly string[] ReplyFields = ["ok", "value", "errorCode", "errorMessage"];

    /// <summary>Serializes a reply envelope after validating its bounded shape.</summary>
    public static string Serialize(GuestHostCallReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return SerializeCore(reply, MaxReplyBytes, throwOnOversize: true)!;
    }

    /// <summary>Attempts to serialize a reply envelope within the normal bounded reply size.
    /// Invalid reply shapes still throw; only an oversized envelope returns false.</summary>
    public static bool TrySerialize(GuestHostCallReply reply, out string json)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var serialized = SerializeCore(reply, MaxReplyBytes, throwOnOversize: false);
        if (serialized is null)
        {
            json = string.Empty;
            return false;
        }
        json = serialized;
        return true;
    }

    private static string? SerializeCore(
        GuestHostCallReply reply,
        int maxReplyBytes,
        bool throwOnOversize)
    {
        object envelope;
        if (reply.Ok)
        {
            if (!string.IsNullOrEmpty(reply.ErrorCode) || !string.IsNullOrEmpty(reply.ErrorMessage))
                throw new ArgumentException("A successful reply cannot carry an error code or message.", nameof(reply));
            envelope = new { ok = true, value = reply.Value };
        }
        else
        {
            if (string.IsNullOrWhiteSpace(reply.ErrorCode))
                throw new ArgumentException("A failed reply requires an error code.", nameof(reply));
            ValidateToken(reply.ErrorCode, MaxErrorCodeBytes, "error code");
            var message = reply.ErrorMessage ?? string.Empty;
            ValidateBoundedText(message, MaxErrorMessageBytes, "error message");
            envelope = new { ok = false, errorCode = reply.ErrorCode, errorMessage = message };
        }

        var json = JsonSerializer.Serialize(envelope, GuestJson.Options);
        if (!GuestJson.TryGetUtf8ByteCount(json, out var bytes) || bytes > maxReplyBytes)
        {
            if (throwOnOversize)
                throw new ArgumentException("The reply envelope exceeds the bounded size.", nameof(reply));
            return null;
        }
        return json;
    }

    /// <summary>Parses a reply envelope strictly, rejecting unknown/duplicate fields, malformed
    /// values and oversized messages.</summary>
    public static GuestHostCallReply Parse(string json)
    {
        if (!TryParse(json, out var reply, out var error))
            throw new GuestHostProtocolException(error ?? "The host reply envelope is invalid.");
        return reply!;
    }

    /// <summary>Attempts to parse a reply envelope strictly.</summary>
    public static bool TryParse(string json, out GuestHostCallReply? reply, out string? error)
    {
        reply = null;
        error = null;
        if (json is null)
        {
            error = "Host reply JSON is missing.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(json, MaxReplyBytes, maxDepth: 32);
        }
        catch (JsonException)
        {
            error = "Host reply is not valid strict JSON or exceeds the bounded size.";
            return false;
        }

        using (document)
        {
            try
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    error = "Host reply must be a JSON object.";
                    return false;
                }

                var duplicate = GuestJson.FindDuplicateProperty(root);
                if (duplicate is not null)
                {
                    error = $"Host reply contains duplicate property '{duplicate}'.";
                    return false;
                }

                if (!EnsureOnlyFields(root, out error))
                    return false;

                if (!root.TryGetProperty("ok", out var okElement)
                    || okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = "Host reply field 'ok' must be a boolean.";
                    return false;
                }

                var ok = okElement.GetBoolean();
                var hasValue = root.TryGetProperty("value", out var valueElement);
                var hasCode = root.TryGetProperty("errorCode", out var codeElement);
                var hasMessage = root.TryGetProperty("errorMessage", out var messageElement);

                if (ok)
                {
                    if (hasCode && codeElement.ValueKind != JsonValueKind.Null)
                    {
                        error = "A successful host reply cannot carry 'errorCode'.";
                        return false;
                    }

                    if (hasMessage && messageElement.ValueKind != JsonValueKind.Null)
                    {
                        error = "A successful host reply cannot carry 'errorMessage'.";
                        return false;
                    }

                    JsonElement? value = null;
                    if (hasValue && valueElement.ValueKind != JsonValueKind.Null)
                        value = valueElement.Clone();
                    reply = new GuestHostCallReply(true, value, null, null);
                    return true;
                }

                if (hasValue && valueElement.ValueKind != JsonValueKind.Null)
                {
                    error = "A failed host reply cannot carry 'value'.";
                    return false;
                }

                if (!hasCode || codeElement.ValueKind != JsonValueKind.String)
                {
                    error = "A failed host reply requires a string 'errorCode'.";
                    return false;
                }

                var code = codeElement.GetString()!;
                if (!IsValidToken(code, MaxErrorCodeBytes))
                {
                    error = "Host reply 'errorCode' is empty, too long or contains control characters.";
                    return false;
                }

                string message = string.Empty;
                if (hasMessage && messageElement.ValueKind != JsonValueKind.Null)
                {
                    if (messageElement.ValueKind != JsonValueKind.String)
                    {
                        error = "Host reply 'errorMessage' must be a string.";
                        return false;
                    }

                    message = messageElement.GetString()!;
                    if (!IsBoundedText(message, MaxErrorMessageBytes))
                    {
                        error = "Host reply 'errorMessage' is too long or contains invalid characters.";
                        return false;
                    }
                }

                reply = new GuestHostCallReply(false, null, code, message);
                return true;
            }
            catch (JsonException)
            {
                error = "Host reply is malformed.";
                return false;
            }
        }
    }

    internal static bool EnsureOnlyFields(JsonElement obj, out string? error)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (!ReplyFields.Contains(property.Name, StringComparer.Ordinal))
            {
                error = $"Host reply contains unknown field '{property.Name}'.";
                return false;
            }
        }

        error = null;
        return true;
    }

    internal static bool IsValidToken(string? value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || !GuestJson.TryGetUtf8ByteCount(value, out var bytes) || bytes > maxBytes)
            return false;
        foreach (var character in value)
        {
            if (character <= ' ' || character == '\u007f' || char.IsControl(character))
                return false;
        }

        return true;
    }

    internal static bool IsBoundedText(string value, int maxBytes) =>
        GuestJson.TryGetUtf8ByteCount(value, out var bytes) && bytes <= maxBytes;

    internal static void ValidateToken(string value, int maxBytes, string label)
    {
        if (!IsValidToken(value, maxBytes))
            throw new ArgumentException($"The {label} is empty, too long or contains control characters.");
    }

    internal static void ValidateBoundedText(string? value, int maxBytes, string label)
    {
        if (value is not null && !IsBoundedText(value, maxBytes))
            throw new ArgumentException($"The {label} exceeds {maxBytes} bytes.");
    }
}
