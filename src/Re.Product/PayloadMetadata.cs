using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Re.Product;

/// <summary>The result of registering one source-generated payload metadata context.</summary>
public enum PayloadMetadataRegistration
{
    /// <summary>The context was added to the payload metadata registry.</summary>
    Registered,

    /// <summary>The same context or an equivalent instance of its type was already registered;
    /// the registry is unchanged.</summary>
    AlreadyRegistered,
}

/// <summary>Public registration seam for module-owned source-generated payload JSON metadata.
/// A module registers its generated <see cref="JsonSerializerContext"/> once from its module or
/// plugin configuration so the CLI can serialize the module's machine payloads through
/// source-generated metadata without reflection or loading the module's UI assemblies. The
/// registry is process-wide and thread-safe; re-registering the same context is idempotent and a
/// conflicting registration or incompatible metadata for one payload type fails closed. Register
/// before the context's payload types are serialized; registering later is supported and takes
/// effect on the next resolution.</summary>
public static class PayloadMetadata
{
    private static readonly object Gate = new();

    // The shared first-party contexts always come first, so first-party surface metadata is
    // deterministic even when a module context also contains the same shared types. Reads take
    // one immutable snapshot; registrations replace it under the gate.
    private static JsonSerializerContext[] _contexts = [SharedPayloadJsonContext.Default];

    /// <summary>Registers one source-generated <see cref="JsonSerializerContext"/>. Passing the
    /// same instance again or another instance of the same context type with compatible options
    /// is idempotent and returns <see cref="PayloadMetadataRegistration.AlreadyRegistered"/>.
    /// Registering a second instance of the same context type with incompatible options throws
    /// <see cref="InvalidOperationException"/>; a null context throws
    /// <see cref="ArgumentNullException"/>.</summary>
    public static PayloadMetadataRegistration Register(JsonSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        lock (Gate)
        {
            var contexts = _contexts;
            for (var index = 0; index < contexts.Length; index++)
            {
                var existing = contexts[index];
                if (ReferenceEquals(existing, context))
                    return PayloadMetadataRegistration.AlreadyRegistered;
            }

            var contextType = context.GetType();
            for (var index = 0; index < contexts.Length; index++)
            {
                var existing = contexts[index];
                if (existing.GetType() != contextType)
                    continue;
                if (OptionsCompatible(existing.Options, context.Options))
                    return PayloadMetadataRegistration.AlreadyRegistered;
                throw new InvalidOperationException(
                    $"A payload metadata context of type '{Describe(contextType)}' is already "
                    + "registered with incompatible options; register one option set per "
                    + "source-generated context type.");
            }

            var next = new JsonSerializerContext[contexts.Length + 1];
            Array.Copy(contexts, next, contexts.Length);
            next[^1] = context;
            Volatile.Write(ref _contexts, next);
            return PayloadMetadataRegistration.Registered;
        }
    }

    /// <summary>Resolves the source-generated metadata for <paramref name="type"/> from the
    /// registered contexts. Returns null when no context covers the type. Two contexts covering
    /// the same type with incompatible metadata fail closed with
    /// <see cref="InvalidOperationException"/> instead of silently choosing one.</summary>
    internal static JsonTypeInfo? Resolve(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var contexts = Volatile.Read(ref _contexts);
        JsonSerializerContext? owner = null;
        JsonTypeInfo? resolved = null;
        for (var index = 0; index < contexts.Length; index++)
        {
            var context = contexts[index];
            JsonTypeInfo? candidate;
            try
            {
                candidate = context.GetTypeInfo(type);
            }
            catch (NotSupportedException)
            {
                continue;
            }

            if (candidate is null)
                continue;
            if (resolved is null)
            {
                resolved = candidate;
                owner = context;
                continue;
            }

            if (!AreCompatible(owner!, resolved, context, candidate))
            {
                throw new InvalidOperationException(
                    $"Payload metadata for type '{type.FullName ?? type.Name}' conflicts between "
                    + $"registered contexts '{Describe(owner!.GetType())}' and "
                    + $"'{Describe(context.GetType())}'.");
            }
        }

        return resolved;
    }

    private static string Describe(Type type) => type.FullName ?? type.Name;

    private static bool AreCompatible(
        JsonSerializerContext leftContext,
        JsonTypeInfo left,
        JsonSerializerContext rightContext,
        JsonTypeInfo right) =>
        AreCompatible(leftContext, left, rightContext, right, new HashSet<Type>());

    private static bool AreCompatible(
        JsonSerializerContext leftContext,
        JsonTypeInfo left,
        JsonSerializerContext rightContext,
        JsonTypeInfo right,
        HashSet<Type> visited)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (!visited.Add(left.Type))
            return true;
        if (left.Type != right.Type
            || left.Kind != right.Kind
            || !ConverterCompatible(left.Converter, right.Converter)
            || left.ElementType != right.ElementType
            || left.KeyType != right.KeyType
            || left.NumberHandling != right.NumberHandling
            || left.UnmappedMemberHandling != right.UnmappedMemberHandling
            || left.PreferredPropertyObjectCreationHandling
                != right.PreferredPropertyObjectCreationHandling
            || left.IsReadOnly != right.IsReadOnly
            || !OptionsCompatible(left.Options, right.Options)
            || !PolymorphismCompatible(left.PolymorphismOptions, right.PolymorphismOptions))
        {
            return false;
        }

        if (left.Kind == JsonTypeInfoKind.Object)
        {
            if (left.Properties.Count != right.Properties.Count)
                return false;
            for (var index = 0; index < left.Properties.Count; index++)
            {
                if (!PropertyCompatible(
                        leftContext, left.Properties[index],
                        rightContext, right.Properties[index],
                        visited))
                {
                    return false;
                }
            }

            return true;
        }

        // Effective converters for non-object metadata are not fully exposed by the public
        // JsonTypeInfo surface (for example source-generated string enum mode lives inside the
        // converter). Probe enum behavior through the typed metadata so a collection of enums
        // cannot silently change between string names and numbers based on registration order.
        if (!EnumConvertersCompatible(left, right))
            return false;

        var leftUnderlying = Nullable.GetUnderlyingType(left.Type);
        var rightUnderlying = Nullable.GetUnderlyingType(right.Type);
        if (leftUnderlying is not null || rightUnderlying is not null)
        {
            if (leftUnderlying != rightUnderlying
                || !NestedMetadataCompatible(
                    leftContext, leftUnderlying!, rightContext, rightUnderlying!, visited))
            {
                return false;
            }
        }

        if (left.ElementType is not null
            && !NestedMetadataCompatible(
                leftContext, left.ElementType!, rightContext, right.ElementType!, visited))
        {
            return false;
        }

        if (left.KeyType is not null
            && !NestedMetadataCompatible(
                leftContext, left.KeyType!, rightContext, right.KeyType!, visited))
        {
            return false;
        }

        return true;
    }

    private static bool PropertyCompatible(
        JsonSerializerContext leftContext,
        JsonPropertyInfo left,
        JsonSerializerContext rightContext,
        JsonPropertyInfo right,
        HashSet<Type> visited)
    {
        if (!string.Equals(left.Name, right.Name, StringComparison.Ordinal)
            || left.PropertyType != right.PropertyType
            || left.Order != right.Order
            || left.IsRequired != right.IsRequired
            || left.IsExtensionData != right.IsExtensionData
            || left.NumberHandling != right.NumberHandling
            || left.ObjectCreationHandling != right.ObjectCreationHandling
            || left.IsGetNullable != right.IsGetNullable
            || left.IsSetNullable != right.IsSetNullable
            || (left.Get is null) != (right.Get is null)
            || (left.Set is null) != (right.Set is null)
            || (left.ShouldSerialize is null) != (right.ShouldSerialize is null)
            || !ConverterCompatible(left.CustomConverter, right.CustomConverter))
        {
            return false;
        }

        return NestedMetadataCompatible(
            leftContext, left.PropertyType, rightContext, right.PropertyType, visited);
    }

    private static bool NestedMetadataCompatible(
        JsonSerializerContext leftContext,
        Type leftType,
        JsonSerializerContext rightContext,
        Type rightType,
        HashSet<Type> visited)
    {
        var leftNested = TryGetTypeInfo(leftContext, leftType);
        var rightNested = TryGetTypeInfo(rightContext, rightType);
        if (leftNested is null || rightNested is null)
        {
            // Generated contexts expose metadata for every nested property, element and key type.
            // If one context cannot resolve the nested metadata, compatibility cannot be proven.
            return false;
        }

        return AreCompatible(leftContext, leftNested, rightContext, rightNested, visited);
    }

    private static bool EnumConvertersCompatible(JsonTypeInfo left, JsonTypeInfo right)
    {
        if (!left.Type.IsEnum)
            return true;
        return EnumProbeCompatible(left, right, "0")
            && EnumProbeCompatible(left, right, "\"0\"");
    }

    private static bool EnumProbeCompatible(JsonTypeInfo left, JsonTypeInfo right, string json)
    {
        var leftOk = TryProbe(left, json, out var leftBytes);
        var rightOk = TryProbe(right, json, out var rightBytes);
        if (leftOk != rightOk)
            return false;
        return !leftOk
            || (leftBytes is not null && rightBytes is not null
                && leftBytes.AsSpan().SequenceEqual(rightBytes));
    }

    private static bool TryProbe(JsonTypeInfo info, string json, out byte[]? bytes)
    {
        bytes = null;
        try
        {
            var value = JsonSerializer.Deserialize(json, info);
            bytes = JsonSerializer.SerializeToUtf8Bytes(value, info);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonTypeInfo? TryGetTypeInfo(JsonSerializerContext context, Type type)
    {
        try
        {
            return context.GetTypeInfo(type);
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static bool OptionsCompatible(JsonSerializerOptions left, JsonSerializerOptions right)
    {
        if (ReferenceEquals(left, right))
            return true;
        return left.PropertyNameCaseInsensitive == right.PropertyNameCaseInsensitive
            && left.DefaultIgnoreCondition == right.DefaultIgnoreCondition
            && left.NumberHandling == right.NumberHandling
            && left.WriteIndented == right.WriteIndented
            && left.AllowTrailingCommas == right.AllowTrailingCommas
            && left.ReadCommentHandling == right.ReadCommentHandling
            && left.MaxDepth == right.MaxDepth
            && left.DefaultBufferSize == right.DefaultBufferSize
            && left.IgnoreReadOnlyProperties == right.IgnoreReadOnlyProperties
            && left.IgnoreReadOnlyFields == right.IgnoreReadOnlyFields
            && left.IncludeFields == right.IncludeFields
            && left.UnknownTypeHandling == right.UnknownTypeHandling
            && left.UnmappedMemberHandling == right.UnmappedMemberHandling
            && left.PreferredObjectCreationHandling == right.PreferredObjectCreationHandling
            && left.RespectNullableAnnotations == right.RespectNullableAnnotations
            && left.RespectRequiredConstructorParameters == right.RespectRequiredConstructorParameters
            && left.AllowDuplicateProperties == right.AllowDuplicateProperties
            && left.AllowOutOfOrderMetadataProperties == right.AllowOutOfOrderMetadataProperties
            && left.IndentCharacter == right.IndentCharacter
            && left.IndentSize == right.IndentSize
            && string.Equals(left.NewLine, right.NewLine, StringComparison.Ordinal)
            && NamingPolicyCompatible(left.PropertyNamingPolicy, right.PropertyNamingPolicy)
            && NamingPolicyCompatible(left.DictionaryKeyPolicy, right.DictionaryKeyPolicy)
            && TypeCompatible(left.ReferenceHandler, right.ReferenceHandler)
            && TypeCompatible(left.Encoder, right.Encoder)
            && ConvertersCompatible(left.Converters, right.Converters);
    }

    private static bool NamingPolicyCompatible(JsonNamingPolicy? left, JsonNamingPolicy? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null || left.GetType() != right.GetType())
            return false;
        if (Equals(left, right))
            return true;
        return string.Equals(left.ConvertName("SampleProperty"), right.ConvertName("SampleProperty"),
                StringComparison.Ordinal)
            && string.Equals(left.ConvertName("sample_property"), right.ConvertName("sample_property"),
                StringComparison.Ordinal);
    }

    private static bool TypeCompatible(object? left, object? right) =>
        left is null
            ? right is null
            : right is not null && left.GetType() == right.GetType()
                && (ReferenceEquals(left, right) || Equals(left, right));

    private static bool ConvertersCompatible(
        IList<JsonConverter> left, IList<JsonConverter> right)
    {
        if (left.Count != right.Count)
            return false;
        for (var index = 0; index < left.Count; index++)
        {
            if (!ConverterCompatible(left[index], right[index]))
                return false;
        }

        return true;
    }

    private static bool ConverterCompatible(JsonConverter? left, JsonConverter? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null || left.GetType() != right.GetType())
            return false;
        // Source-generated, enum and built-in converters are framework-owned singletons/types
        // whose behavior is compared through metadata and probes. A different instance of a
        // custom converter type can carry arbitrary configuration, so fail closed unless it is
        // literally the same configured instance.
        return left.GetType().Assembly == typeof(JsonSerializer).Assembly;
    }

    private static bool PolymorphismCompatible(
        JsonPolymorphismOptions? left, JsonPolymorphismOptions? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        if (!string.Equals(left.TypeDiscriminatorPropertyName, right.TypeDiscriminatorPropertyName,
                StringComparison.Ordinal)
            || left.IgnoreUnrecognizedTypeDiscriminators != right.IgnoreUnrecognizedTypeDiscriminators
            || left.UnknownDerivedTypeHandling != right.UnknownDerivedTypeHandling
            || left.DerivedTypes.Count != right.DerivedTypes.Count)
        {
            return false;
        }

        for (var index = 0; index < left.DerivedTypes.Count; index++)
        {
            var leftDerived = left.DerivedTypes[index];
            var rightDerived = right.DerivedTypes[index];
            if (leftDerived.DerivedType != rightDerived.DerivedType
                || !Equals(leftDerived.TypeDiscriminator, rightDerived.TypeDiscriminator))
            {
                return false;
            }
        }

        return true;
    }
}
