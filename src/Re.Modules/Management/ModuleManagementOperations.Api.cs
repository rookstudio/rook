using Re.Modules;
using Re.Product;

namespace Re.Modules.Management;

/// <summary>Narrow host-facing hooks used by the typed application API module install seam. They
/// reuse the same registry loader, revocation feed, resolution, staged validation, transaction and
/// official-addon store promotion as the CLI management surface instead of deriving a second
/// install path.</summary>
internal sealed partial class ModuleManagementOperations
{
    /// <summary>Returns the installed module versions observed across every deployment load root.</summary>
    internal Dictionary<string, string> InstalledVersionsForApi() => InstalledVersions();

    /// <summary>Loads and verifies the revocation feed for an install decision.</summary>
    internal Task<ModuleRevocationFeedResult> LoadRevocationFeedForApiAsync(CancellationToken ct) =>
        RevocationFeedAsync(deployment.TrustPolicy, ct);

    /// <summary>Installs one registry offer through the existing management path after binding
    /// the requested version and archive digest to the signed offer resolved before consent. The
    /// typed seam requires signed registry provenance and, for non-official packages, a signed
    /// package manifest; official add-ons still pass the exact verified inventory authority and
    /// content-addressed store promotion in <c>ApplyOfficialAddonRegistryResolutionAsync</c>.</summary>
    internal async Task<ProductCommandResult> InstallRegistryOfferForApiAsync(
        string id,
        string? range,
        string? expectedVersion,
        string? expectedSha256,
        bool requireSignedProvenance,
        bool requireSignedPackages,
        CancellationToken ct,
        IReadOnlyDictionary<string, (string Version, string PackageSha256)>? expectedResolution = null)
    {
        var input = new ModuleRegistryInstallInput(
            id,
            Registry: null,
            Range: range,
            With: null,
            Replace: false,
            Refresh: false);
        var loader = new ModuleRegistryLoader(deployment, services);
        var load = await loader.LoadAsync(null, false, ct).ConfigureAwait(false);
        if (load.Registry is null)
            return ProductCommandResult.Failure(load.Error ?? "The module registry could not be loaded.");
        if (requireSignedProvenance && !load.Registry.Signed)
        {
            return ProductCommandResult.Failure(
                "The configured module registry is unsigned; a signed registry is required.");
        }
        var feed = await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
        if (feed.Error is not null)
            return ProductCommandResult.Failure(feed.Error);
        return await ApplyRegistryInstallAsync(
                loader,
                load,
                feed,
                input,
                ct,
                includeRequested: true,
                validateResolution: resolution =>
                {
                    var selected = resolution.Packages.FirstOrDefault(candidate =>
                        string.Equals(candidate.Id, id, StringComparison.Ordinal));
                    if (selected is null)
                    {
                        return $"The signed registry resolution for '{id}' did not select the "
                            + "requested module.";
                    }
                    if (!string.IsNullOrWhiteSpace(expectedVersion)
                        && !string.Equals(selected.Version, expectedVersion, StringComparison.Ordinal))
                    {
                        return $"The signed registry offer for '{id}' changed from "
                            + $"'{expectedVersion}' to '{selected.Version}' while the install was "
                            + "planned; re-plan and re-consent.";
                    }
                    if (!string.IsNullOrWhiteSpace(expectedSha256)
                        && !string.Equals(
                            selected.Entry.Package.Sha256,
                            expectedSha256,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return $"The signed registry package digest for '{id}' "
                            + $"{selected.Version} changed while the install was planned; "
                            + "re-plan and re-consent.";
                    }
                    if (expectedResolution is not null)
                    {
                        if (resolution.Packages.Count != expectedResolution.Count)
                        {
                            return $"The signed registry dependency resolution for '{id}' "
                                + "changed while the install was planned; re-plan and re-consent.";
                        }
                        foreach (var pair in expectedResolution
                                     .OrderBy(entry => entry.Key, StringComparer.Ordinal))
                        {
                            var actual = resolution.Packages.FirstOrDefault(candidate =>
                                string.Equals(candidate.Id, pair.Key, StringComparison.Ordinal));
                            if (actual is null
                                || !string.Equals(
                                    actual.Version,
                                    pair.Value.Version,
                                    StringComparison.Ordinal)
                                || !string.Equals(
                                    actual.Entry.Package.Sha256,
                                    pair.Value.PackageSha256,
                                    StringComparison.OrdinalIgnoreCase))
                            {
                                return $"The signed registry resolution for '{pair.Key}' "
                                    + "changed while the install was planned; re-plan and re-consent.";
                            }
                        }
                    }
                    return null;
                },
                requireSignedProvenance: requireSignedProvenance,
                requireSignedPackages: requireSignedPackages)
            .ConfigureAwait(false);
    }
}
