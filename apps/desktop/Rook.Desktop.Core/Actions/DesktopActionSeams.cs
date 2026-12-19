using Re.Product.Api;

namespace Rook.Desktop.Core.Actions;

/// <summary>Explicit seams for product operations the current typed application API cannot
/// perform. They report the exact missing API instead of falling back to reflection, CLI parsing
/// or fabricated host behaviour.</summary>
public static class DesktopActionSeams
{
    /// <summary>Operation token for a module mutation.</summary>
    public const string ModuleMutationOperation = "module.mutate";

    /// <summary>Exact missing surface for module mutations: <see cref="IModulesApi"/> exposes only
    /// read-only inventory, detail, audit and registry queries, with no typed install, update,
    /// remove or rollback operation.</summary>
    public const string MissingModuleMutationApi =
        "IModulesApi exposes read-only module inventory, audit and registry queries only";

    /// <summary>Builds a typed capability-unavailable diagnostic naming the unsupported operation
    /// and the exact missing API surface.</summary>
    public static ApiError Unsupported(string operation, string missingApi)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(missingApi);
        return new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "The typed application API does not expose this operation.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operation"] = operation,
                ["missingApi"] = missingApi,
            });
    }

    /// <summary>Typed refusal for any module mutation requested while the API stays read-only.</summary>
    public static ApiError ModuleMutationUnavailable() =>
        Unsupported(ModuleMutationOperation, MissingModuleMutationApi);
}
