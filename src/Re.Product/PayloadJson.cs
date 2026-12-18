using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Re.Product;

/// <summary>Serializer for CLI machine payloads. Metadata comes from the source-generated
/// <see cref="JsonSerializerContext"/> instances registered through
/// <see cref="PayloadMetadata"/>; resolution is by declared payload type and never walks a CLR
/// type at the call site. First-party in-repo payloads must have generated metadata; only legacy
/// external/third-party contract-4 and dynamic payload types use the isolated fallback
/// resolver.</summary>
internal static class PayloadJson
{
    private static readonly DefaultJsonTypeInfoResolver Fallback = new();
    private static readonly JsonSerializerOptions FallbackOptions = CreateFallbackOptions();

    /// <summary>Whether <paramref name="type"/> has metadata from a registered source-generated
    /// context; the legacy fallback resolver is deliberately not consulted.</summary>
    internal static bool HasGeneratedMetadata(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return PayloadMetadata.Resolve(type) is not null;
    }

    /// <summary>Serializes one typed machine payload through the registered source-generated
    /// metadata. A null or <see cref="object"/> declared type resolves the runtime payload type
    /// for the metadata lookup; in-repo payload types that lack generated metadata fail closed and
    /// only legacy external/dynamic types fall back to reflection metadata.</summary>
    internal static JsonNode? ToNode(object? value, Type? declaredType = null)
    {
        if (value is null)
            return null;
        var type = declaredType is null || declaredType == typeof(object)
            ? value.GetType()
            : declaredType;
        var info = PayloadMetadata.Resolve(type);
        if (info is null)
        {
            if (IsFirstPartyAssembly(type.Assembly))
            {
                throw new InvalidOperationException(
                    $"Payload type '{type.FullName ?? type.Name}' has no registered "
                    + "source-generated JSON metadata. Register the owning "
                    + "JsonSerializerContext with PayloadMetadata.Register.");
            }
            info = FallbackOptions.GetTypeInfo(type);
        }
        return JsonSerializer.SerializeToNode(value, info);
    }

    /// <summary>Serializes diagnostic evidence as a JSON element through the same metadata
    /// pipeline.</summary>
    internal static JsonElement? ToElement(IReadOnlyDictionary<string, string>? details)
    {
        if (details is null)
            return null;
        var copy = details as Dictionary<string, string>
            ?? new Dictionary<string, string>(details, StringComparer.Ordinal);
        var info = PayloadMetadata.Resolve(typeof(Dictionary<string, string>))
            ?? FallbackOptions.GetTypeInfo(typeof(Dictionary<string, string>));
        return JsonSerializer.SerializeToElement(copy, info);
    }

    private static bool IsFirstPartyAssembly(Assembly assembly) =>
        assembly.GetName().Name is
            "Re.Cli" or "rl" or "Re.Product" or "Re.Module.Contracts" or
            "Re.Modules" or "Re.Module.Accounts" or "Re.Module.Sharing" or
            "Re.LauncherHost" or "Re.Kernel" or "Re.Host" or "Re.Application" or
            "Re.GameKit" or "Re.Platform.Local";

    private static JsonSerializerOptions CreateFallbackOptions() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = Fallback,
    };
}
