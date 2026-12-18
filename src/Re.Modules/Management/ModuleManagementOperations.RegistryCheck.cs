using System.Globalization;
using Re.Modules;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

internal sealed partial class ModuleManagementOperations
{
    /// <summary>Checks one source registry before its packages are signed into a release. Unlike
    /// <c>module registry verify</c>, which verifies a signed document, this reads every archive,
    /// ties it to its central entry and runs the same manifest, ABI, packaging and trust checks as
    /// a package install. It never loads module code.</summary>
    private ProductCommandResult RegistryCheck(ModuleRegistryCheckInput input)
    {
        var directory = input.Directory;
        if (!Directory.Exists(directory))
            return ProductCommandResult.Failure($"Registry source '{directory}' does not exist.");

        var keyPath = input.TrustKey;
        if (string.IsNullOrWhiteSpace(keyPath))
            keyPath = Environment.GetEnvironmentVariable("RL_MODULE_TRUST_KEY");
        ModuleTrustPolicy policy;
        // Publication is not an installation: the registry gate must not depend on a mutable
        // local revocation cache. A release can still revoke a published module by version.
        policy = deployment.TrustPolicy with
        {
            Mode = input.AllowUnsigned ? ModuleTrustMode.Permissive : ModuleTrustMode.Pinned,
            RequireRevocation = false,
            RevocationPath = null,
            RevocationPublicKeyPath = null,
            RevocationPublicKeyPem = null,
            RevocationPreviousPublicKeyPath = null,
        };
        if (!string.IsNullOrWhiteSpace(keyPath))
        {
            var fullKey = Path.GetFullPath(keyPath);
            if (!File.Exists(fullKey))
                return ProductCommandResult.Failure($"Trust key '{keyPath}' does not exist.");
            policy = policy with
            {
                PublicKeyPath = fullKey,
                PublicKeyPem = null,
                Keys = [],
            };
        }
        if (!input.AllowUnsigned)
        {

            if (!policy.HasConfiguredKey)
            {
                return ProductCommandResult.Failure(
                    "A pinned registry check needs --trust-key, RL_MODULE_TRUST_KEY or a launcher "
                    + "with an embedded module trust key. Pass --allow-unsigned only for a local "
                    + "draft that will never be published.");
            }
        }

        var result = ModuleRegistryChecker.Check(
            directory,
            policy,
            requireSignature: !input.AllowUnsigned);
        var verified = result.Modules.Count(module => module.Valid);
        var fields = new List<ResultField>
        {
            new("Registry", result.Directory),
            new("Entries", result.Entries.ToString(CultureInfo.InvariantCulture)),
            new("Packages", result.Packages.ToString(CultureInfo.InvariantCulture)),
            new("Verified", verified.ToString(CultureInfo.InvariantCulture)),
            new("Result", result.Valid ? "passed" : "failed"),
        };
        foreach (var module in result.Modules)
        {
            var detail = $"{module.Version}  [{module.Kind}; "
                + $"sha256 {(module.Sha256.Length > 12 ? module.Sha256[..12] + "…" : module.Sha256)}; "
                + $"ABI {module.Abi}; {module.Signature}]";
            if (!module.Valid && module.Error is { Length: > 0 } error)
                detail += $"  ({error})";
            fields.Add(new ResultField(module.Id, detail));
        }

        if (result.Error is not null)
            fields.Add(new ResultField("Error", result.Error));
        fields.Add(new ResultField("Warning", TrustWarning));
        var view = new ModuleRegistryCheckView(
            result.Directory,
            result.Entries,
            result.Packages,
            verified,
            result.Valid,
            result.Modules
                .Select(module => new ModuleRegistryCheckEntryView(
                    module.Id,
                    module.Version,
                    module.Kind,
                    module.Package,
                    module.Sha256,
                    module.Abi,
                    module.Signature,
                    module.Valid,
                    module.Error))
                .ToArray(),
            result.Error)
        {
            Warnings = [TrustWarning],
        };
        var response = new ProductCommandResult(result.Valid, fields, view);
        return result.Valid
            ? response
            : response with
            {
                Error = new ProductError(
                    "module.registry.check-failed",
                    result.Error ?? "The module registry check reported invalid packages."),
            };
    }
}
