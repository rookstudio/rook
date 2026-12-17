using Re.Module.Sdk;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>The launcher's version identity: product informational version plus the module
/// contract version the host composes against.</summary>
internal static class LauncherIdentity
{
    internal static string Version() =>
        $"{ProductVersion()} (module contract {ModuleContract.Version}; "
        + $"contracts {typeof(ModuleContract).Assembly.GetName().Version!.ToString(3)})";

    /// <summary>The assembly file version is numeric; the release identity may carry a prerelease
    /// suffix. Use the informational version and drop only the build metadata after '+' or 'dash'.</summary>
    internal static string ProductVersion() => ReadModelCompatibilityRules.ProductVersion();
}
