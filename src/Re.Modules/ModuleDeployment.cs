using Re.Product;

namespace Re.Modules;

/// <summary>The module installation this process owns: the directory startup discovers modules
/// under and the trust policy it scans them with. Deployment operations reuse both, so a package is
/// validated exactly the way the next startup will load it.</summary>
/// <param name="Root">The resolved module root (<c>RL_MODULES</c> or the app's <c>modules</c>).</param>
/// <param name="TrustPolicy">The trust policy the loader applies to installed manifests.</param>
public sealed record ModuleDeployment(string Root, ModuleTrustPolicy TrustPolicy);

/// <summary>Module installation use cases exposed to product surfaces. Modules are trusted startup
/// code, so these commands only prepare the next start; nothing is loaded into a running host.</summary>
public interface IModuleManagement : IProductOperations;
