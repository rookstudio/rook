using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Sandbox.Guest;

/// <summary>Host-call argument for <c>extension.resolve</c>: only the opaque point id. The
/// consumer module identity is bound by the guest session, never named by the guest.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionPointResolveRequest(string Point);

/// <summary>Host-call argument for <c>extension.invoke</c>: point, honored contribution id,
/// opaque operation id and the bounded strict JSON request.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionOperationInvocationRequest(
    string Point,
    string ContributionId,
    string Operation,
    JsonElement Request);

/// <summary>Worker invocation spec request for one guest provider contribution operation. The
/// host builds this from its own honored contribution proxy; guest code never supplies it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionOperationWorkerRequest(
    string PluginId,
    string Point,
    string ContributionKey,
    string Operation,
    JsonElement Request);

/// <summary>Worker invocation envelope body for kind <c>extension-operation</c>.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionOperationInvocationSpec(
    string Kind,
    GuestExtensionOperationWorkerRequest Request);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionPointContractDto(
    string Point,
    string Id,
    int Version,
    string? Digest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionPointContributionMetaDto(
    string? Id,
    int Priority,
    string? Description);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionPointContributionDto(
    string ContributionId,
    string Source,
    GuestExtensionPointContributionMetaDto Meta,
    string Descriptor);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionPointVerdictDto(
    string Point,
    string Source,
    string Verdict,
    string? Reason,
    string? ContributionId,
    string? ReasonCode,
    string? ModuleId,
    string? ModuleVersion);

/// <summary>Host response value for <c>extension.resolve</c>, mirroring the resolved contract
/// point view as bounded JSON DTOs instead of live objects.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestExtensionPointDto(
    string Id,
    GuestExtensionPointContractDto Contract,
    IReadOnlyList<string> Operations,
    IReadOnlyList<GuestExtensionPointContributionDto> Contributions,
    string Status,
    IReadOnlyList<GuestExtensionPointVerdictDto> Verdicts);

/// <summary>Strict JSON parsing/serialization helpers for the extension-point host-call seam.</summary>
internal static class GuestExtensionPointJson
{
    internal const int MaxEnvelopeBytes = GuestHostReplyCodec.MaxRequestBytes;

    internal static T? TryParse<T>(string? json, int maxBytes, out string? error)
        where T : class
    {
        error = null;
        if (string.IsNullOrEmpty(json))
        {
            error = "JSON is empty";
            return null;
        }
        try
        {
            using var document = GuestJson.ParseStrict(json, maxBytes, maxDepth: 32);
            if (GuestJson.FindDuplicateProperty(document.RootElement) is not null)
            {
                error = "JSON contains a duplicate property";
                return null;
            }
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "JSON must be an object";
                return null;
            }
            var value = JsonSerializer.Deserialize<T>(document.RootElement, GuestJson.StrictOptions);
            if (value is null)
            {
                error = "JSON value is missing";
                return null;
            }
            return value;
        }
        catch (JsonException exception)
        {
            error = $"JSON is invalid: {exception.Message}";
            return null;
        }
    }

    internal static JsonElement? TryParseStrictElement(
        ReadOnlyMemory<byte> bytes, int maxBytes, out string? error)
    {
        error = null;
        if (bytes.IsEmpty)
        {
            error = "JSON is empty";
            return null;
        }
        if (bytes.Length > maxBytes)
        {
            error = $"JSON exceeds {maxBytes} bytes";
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32,
            });
            if (GuestJson.FindDuplicateProperty(document.RootElement) is not null)
            {
                error = "JSON contains a duplicate property";
                return null;
            }
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            error = "JSON is not valid strict UTF-8 JSON";
            return null;
        }
    }

    internal static bool TryGetStrictBytes(
        JsonElement element, int maxBytes, out byte[] bytes, out string? error)
    {
        bytes = [];
        if (element.ValueKind == JsonValueKind.Undefined)
        {
            error = "JSON value is missing";
            return false;
        }
        var text = element.GetRawText();
        int count;
        try
        {
            count = Encoding.UTF8.GetByteCount(text);
        }
        catch (EncoderFallbackException)
        {
            error = "JSON is not valid UTF-8";
            return false;
        }
        if (count > maxBytes)
        {
            error = $"JSON exceeds {maxBytes} bytes";
            return false;
        }
        bytes = Encoding.UTF8.GetBytes(text);
        error = null;
        return true;
    }

    internal static JsonElement ToElement<T>(T value) =>
        JsonSerializer.SerializeToElement(value, GuestJson.Options);
}
