using System.Globalization;
using System.Reflection;
using Re.Module.Sdk;

namespace Re.Product;

/// <summary>Which build, module contract, trust mode, catalog generation and catalog mutation
/// revision produced one passive read-model observation. Every passive snapshot carries it so a
/// reader can reject an incompatible file without opening product.db or loading a module.</summary>
internal sealed record ReadModelValidationContext(
    string ProductVersion,
    string ModuleContractVersion,
    string? CatalogGeneration = null,
    string? TrustMode = null,
    string? CatalogRevision = null)
{
    internal static ReadModelValidationContext Current(
        string? catalogGeneration,
        string? trustMode,
        string? catalogRevision = null) =>
        new(
            ReadModelCompatibilityRules.ProductVersion(),
            ReadModelCompatibilityRules.ModuleContractVersion(),
            catalogGeneration,
            trustMode,
            catalogRevision);
}

/// <summary>The current compatibility facts a passive reader compares a snapshot against.</summary>
internal sealed record ReadModelCompatibility(
    string Scope,
    string? TrustMode,
    string? CatalogGeneration,
    bool RequireCatalogGeneration = false,
    bool RequireScope = true,
    string? CatalogRevision = null,
    bool RequireCatalogRevision = false);

/// <summary>The one shared compatibility contract for host-owned passive read models: scope,
/// launcher product version, module contract version, trust mode (fail-closed when the current
/// mode is known), the current catalog generation (required for models bound to catalog state)
/// and, for the command surface, the catalog mutation revision.</summary>
internal static class ReadModelCompatibilityRules
{
    private const string UnknownVersion = "unknown";

    internal static string ProductVersion()
    {
        var assembly = typeof(ReadModelCompatibilityRules).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
            return assembly.GetName().Version?.ToString(3) ?? UnknownVersion;
        var plus = informational.IndexOf('+');
        return plus < 0 ? informational : informational[..plus];
    }

    internal static string ModuleContractVersion() =>
        ModuleContract.Version.ToString(CultureInfo.InvariantCulture);

    internal static string ScopeFor(string? profileRoot, string? portableRoot)
    {
        if (!string.IsNullOrWhiteSpace(profileRoot))
            return "profile:" + Path.GetFullPath(profileRoot);
        if (!string.IsNullOrWhiteSpace(portableRoot))
            return "portable:" + Path.GetFullPath(portableRoot);
        return "user";
    }

    internal static bool ValidateCompatibility(
        string scope,
        ReadModelValidationContext? context,
        ReadModelCompatibility expected,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (context is null)
        {
            error = "Read-model snapshot has no validation context.";
            return false;
        }
        if (expected.RequireScope
            && !string.Equals(scope, expected.Scope, StringComparison.Ordinal))
        {
            error = $"Read-model snapshot scope '{scope}' does not match this profile ('{expected.Scope}').";
            return false;
        }
        var productVersion = ProductVersion();
        if (!string.Equals(context.ProductVersion, productVersion, StringComparison.Ordinal))
        {
            error = $"Read-model snapshot product version '{context.ProductVersion}' "
                + $"does not match current version '{productVersion}'.";
            return false;
        }
        var moduleContract = ModuleContractVersion();
        if (!string.Equals(context.ModuleContractVersion, moduleContract, StringComparison.Ordinal))
        {
            error = $"Read-model snapshot module contract version "
                + $"'{context.ModuleContractVersion}' does not match current contract "
                + $"'{moduleContract}'.";
            return false;
        }
        var expectedTrust = expected.TrustMode;
        var recordedTrust = context.TrustMode;
        if (!string.IsNullOrWhiteSpace(expectedTrust))
        {
            if (string.IsNullOrWhiteSpace(recordedTrust)
                || !string.Equals(recordedTrust, expectedTrust, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Read-model snapshot trust mode "
                    + $"'{recordedTrust ?? UnknownVersion}' does not match current mode "
                    + $"'{expectedTrust}'.";
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(recordedTrust))
        {
            error = $"Read-model snapshot trust mode '{recordedTrust}' does not match "
                + $"current mode '{UnknownVersion}'.";
            return false;
        }
        if (expected.RequireCatalogGeneration)
        {
            if (string.IsNullOrWhiteSpace(expected.CatalogGeneration))
            {
                error = "The current catalog generation is unavailable.";
                return false;
            }
            if (!string.Equals(
                    context.CatalogGeneration,
                    expected.CatalogGeneration,
                    StringComparison.Ordinal))
            {
                error = $"Read-model snapshot catalog generation "
                    + $"'{context.CatalogGeneration ?? "none"}' does not match current "
                    + $"generation '{expected.CatalogGeneration}'.";
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(expected.CatalogGeneration)
            && !string.Equals(
                context.CatalogGeneration,
                expected.CatalogGeneration,
                StringComparison.Ordinal))
        {
            error = $"Read-model snapshot catalog generation "
                + $"'{context.CatalogGeneration ?? "none"}' does not match current "
                + $"generation '{expected.CatalogGeneration}'.";
            return false;
        }
        if (expected.RequireCatalogRevision)
        {
            if (!string.Equals(
                    context.CatalogRevision,
                    expected.CatalogRevision,
                    StringComparison.Ordinal))
            {
                error = $"Read-model snapshot catalog revision "
                    + $"'{context.CatalogRevision ?? "none"}' does not match current revision "
                    + $"'{expected.CatalogRevision ?? "none"}'.";
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(expected.CatalogRevision)
            && !string.Equals(
                context.CatalogRevision,
                expected.CatalogRevision,
                StringComparison.Ordinal))
        {
            error = $"Read-model snapshot catalog revision "
                + $"'{context.CatalogRevision ?? "none"}' does not match current revision "
                + $"'{expected.CatalogRevision}'.";
            return false;
        }
        error = string.Empty;
        return true;
    }
}
