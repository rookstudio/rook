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
public sealed record ModuleDeployment(
    string Root,
    ModuleTrustPolicy TrustPolicy,
    IReadOnlyList<string>? BundledRoots = null)
{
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
/// code, so these commands only prepare the next start; nothing is loaded into a running host.</summary>
public interface IModuleManagement : IProductOperations;
