using Re.Product;

namespace Re.Modules;

/// <summary>The module installation this process owns: the directories startup discovers modules
/// under and the trust policy it scans them with. Deployment operations reuse both, so a package is
/// validated exactly the way the next startup will load it.</summary>
/// <param name="Root">The writable module root (<c>RL_MODULES</c> or the user's
/// <c>user-modules</c> directory). Install, update, rollback and remove write here.</param>
/// <param name="TrustPolicy">The trust policy the loader applies to installed manifests.</param>
/// <param name="BundledRoots">Read-only module roots shipped with the launcher. They load before
/// <paramref name="Root"/> so a user package cannot shadow a bundled module with the same id.</param>
/// <param name="RegistrySource">The registry index a deployment stores in product settings; null
/// keeps the environment/default source chain.</param>
public sealed record ModuleDeployment(
    string Root,
    ModuleTrustPolicy TrustPolicy,
    IReadOnlyList<string>? BundledRoots = null,
    string? RegistrySource = null)
{
    /// <summary>An embedded registry anchor distinct from the module anchor. Null keeps the
    /// legacy behavior of verifying registries with the module trust set.</summary>
    public string? RegistryTrustKeyPem { get; init; }

    /// <summary>The verified official add-on authority for this deployment, when one is loaded.
    /// Install, update, rollback and remove use it to require signed-registry provenance, an
    /// exact inventory entry and the host-owned content-addressed store; it never replaces the
    /// loader's own startup re-verification.</summary>
    internal OfficialAddonAuthority? OfficialAddons { get; init; }

    /// <summary>Ids present in the verified cached official-addon snapshot, even when the
    /// enrollment, revocation or namespace checks prevent building the official authority.
    /// Registry installs refuse to move these ids into a plain guest install without a verified
    /// official authority.</summary>
    internal IReadOnlySet<string>? OfficialInventoryIds { get; init; }

    /// <summary>The data-only package directory. It sits beside the writable module root so a
    /// launcher update never owns a user's theme or locale.</summary>
    public string AssetRoot => Path.Combine(
        Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root))) ?? Root,
        "assets");
    /// <summary>Every root the startup loader scans, bundled first and the writable root last.</summary>
    public IReadOnlyList<string> LoadRoots
    {
        get
        {
            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var candidate in (BundledRoots ?? []).Append(Root))
            {
                if (string.IsNullOrWhiteSpace(candidate))
                    continue;
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
                if (seen.Add(path))
                    roots.Add(path);
            }
            return roots;
        }
    }
}

/// <summary>Module installation use cases exposed to product surfaces. Modules are trusted startup
/// code, so these commands prepare the next process's module set; a successful change also asks a
/// running daemon to hand over to a freshly composed generation.</summary>
public interface IModuleManagement : IProductOperations;

/// <summary>Explicit development-only admission for authority-free module roots. The host
/// provides this only when the operator opted into a source-tree layout without a release
/// inventory; it never authorizes authority-free registry modules in a release composition.</summary>
internal sealed class ModuleDevelopmentAdmission
{
    internal static readonly ModuleDevelopmentAdmission Instance = new();
}
