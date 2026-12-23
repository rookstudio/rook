using System.Reflection;
using Re.Abi;
using Re.Product;

namespace Re.Module.Testing;

/// <summary>Assertions that module payloads resolve through registered source-generated JSON
/// metadata instead of the reflection fallback.</summary>
public static class ModulePayloadConformance
{
    private static readonly MethodInfo HasGeneratedMetadataMethod =
        typeof(PayloadMetadata).Assembly
            .GetType("Re.Product.PayloadJson", throwOnError: true)!
            .GetMethod(
                "HasGeneratedMetadata",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException(
            "Re.Product.PayloadJson.HasGeneratedMetadata is missing.");

    /// <summary>Whether <paramref name="payload"/> resolves through metadata from a registered
    /// source-generated context. The reflection fallback is not consulted.</summary>
    public static bool HasGeneratedMetadata(Type payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return (bool)HasGeneratedMetadataMethod.Invoke(null, [payload])!;
    }

    /// <summary>Asserts <paramref name="payload"/> resolves through registered source-generated
    /// metadata, throwing when it would fall back to reflection.</summary>
    public static void AssertGenerated(Type payload, string? because = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (HasGeneratedMetadata(payload))
            return;
        var name = payload.FullName ?? payload.Name;
        throw new InvalidOperationException(
            $"{name} must have registered source-generated payload metadata"
            + (string.IsNullOrWhiteSpace(because) ? "." : $": {because}."));
    }

    /// <summary>Asserts every payload in <paramref name="payloads"/> resolves through
    /// registered source-generated metadata.</summary>
    public static void AssertGenerated(IEnumerable<Type> payloads, string? because = null)
    {
        ArgumentNullException.ThrowIfNull(payloads);
        foreach (var payload in payloads)
            AssertGenerated(payload, because);
    }

    /// <summary>Asserts <paramref name="assembly"/> declares at least one payload and every
    /// payload type marked by <see cref="PayloadAttribute"/> (plus each explicit payload) has
    /// registered source-generated metadata.</summary>
    public static void AssertGenerated(
        Assembly assembly,
        bool inheritAttributes = true,
        params Type[] explicitPayloads)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(explicitPayloads);
        var declared = assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<PayloadAttribute>(inheritAttributes))
            .Select(attribute => attribute.PayloadType)
            .Where(type => type != typeof(void) && !type.ContainsGenericParameters)
            .Distinct()
            .ToArray();
        if (declared.Length == 0)
        {
            throw new InvalidOperationException(
                $"{assembly.GetName().Name} declares no payloads with {nameof(PayloadAttribute)}.");
        }

        AssertGenerated(declared);
        AssertGenerated(explicitPayloads);
    }
}
