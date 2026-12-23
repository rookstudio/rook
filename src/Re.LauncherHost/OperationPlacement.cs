using System.Reflection;
using System.Runtime.Loader;
using Re.Application.Api;
using Re.Modules;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Api;

namespace Re.LauncherHost;

/// <summary>Stable API error codes owned by the daemon generation placement and module-operation
/// surface. Domain refusals keep their own codes; these cover host placement only.</summary>
internal static class ModuleOperationErrorCodes
{
    internal const string SandboxUnavailable = "sandbox.unavailable";
    internal const string OperationUnavailable = "module.operation.unavailable";
}

/// <summary>Where one module's operations run. A trusted in-process module executes through the
/// generation's typed dispatcher; an isolated module is only reachable through the fail-closed
/// sandbox dispatcher; an unknown module has no placement and is refused.</summary>
internal enum ModuleOperationPlacement
{
    TrustedInProcess,
    Sandboxed,
    Unavailable,
}

internal enum ModuleOwnershipKind
{
    HostTrusted,
    Module,
    Unknown,
}

/// <summary>Fail-closed ownership answer for one contributed type/object. A null module id is never
/// treated as host-trusted unless ownership was positively matched to a host assembly.</summary>
internal readonly record struct ModuleOwnership(ModuleOwnershipKind Kind, string? ModuleId)
{
    internal static ModuleOwnership Host() => new(ModuleOwnershipKind.HostTrusted, null);
    internal static ModuleOwnership Owned(string moduleId) => new(ModuleOwnershipKind.Module, moduleId);
    internal static ModuleOwnership Unknown() => new(ModuleOwnershipKind.Unknown, null);
}

/// <summary>The placement map one generation derives from admitted module execution metadata.
/// It is immutable for the lifetime of that generation and never shared across reloads. Ownership
/// resolves across each module's full entry/plugin assembly set plus secondary assemblies loaded
/// into the generation's collectible load context; a dynamic or ambiguous contribution is unknown
/// and refused rather than being defaulted to host-trusted.</summary>
internal sealed class ModulePlacementMap
{
    private readonly IReadOnlyDictionary<string, ModuleOperationPlacement> _placements;
    private readonly List<(WeakReference<Assembly> Reference, string ModuleId)> _assemblyOwners = [];
    private readonly Dictionary<string, string> _directoryOwners;
    private readonly AssemblyLoadContext? _moduleContext;
    private readonly string[] _moduleIds;

    internal ModulePlacementMap(
        IReadOnlyDictionary<string, ModuleOperationPlacement> placements,
        LauncherModuleSet? modules = null)
    {
        ArgumentNullException.ThrowIfNull(placements);
        _placements = new Dictionary<string, ModuleOperationPlacement>(
            placements, StringComparer.Ordinal);
        _ = modules;
        _directoryOwners = new Dictionary<string, string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _moduleIds = [];
    }

    private ModulePlacementMap(
        Dictionary<string, ModuleOperationPlacement> placements,
        List<(WeakReference<Assembly> Reference, string ModuleId)> assemblyOwners,
        Dictionary<string, string> directoryOwners,
        AssemblyLoadContext? moduleContext,
        string[] moduleIds)
    {
        _placements = placements;
        _assemblyOwners = assemblyOwners;
        _directoryOwners = directoryOwners;
        _moduleContext = moduleContext;
        _moduleIds = moduleIds;
    }

    internal static ModulePlacementMap FromModules(LauncherModuleSet modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var placements = new Dictionary<string, ModuleOperationPlacement>(StringComparer.Ordinal);
        var assemblyOwners = new List<(WeakReference<Assembly> Reference, string ModuleId)>();
        var seenAssemblies = new HashSet<Assembly>();
        var directoryOwners = new Dictionary<string, string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        AssemblyLoadContext? moduleContext = null;
        var moduleIds = new List<string>();
        foreach (var module in modules.Modules)
        {
            var id = module.Module.Id;
            placements[id] = ModuleOperationPlacement.TrustedInProcess;
            if (!moduleIds.Contains(id, StringComparer.Ordinal))
                moduleIds.Add(id);
            var entryAssembly = module.Module.GetType().Assembly;
            if (seenAssemblies.Add(entryAssembly))
                assemblyOwners.Add((new WeakReference<Assembly>(entryAssembly), id));
            var context = AssemblyLoadContext.GetLoadContext(entryAssembly);
            if (context is not null && !ReferenceEquals(context, AssemblyLoadContext.Default))
                moduleContext ??= context;
            RememberDirectory(directoryOwners, entryAssembly, id);
            foreach (var (_, plugin) in module.Plugins)
            {
                var assembly = plugin.GetType().Assembly;
                if (seenAssemblies.Add(assembly))
                    assemblyOwners.Add((new WeakReference<Assembly>(assembly), id));
                RememberDirectory(directoryOwners, assembly, id);
            }
        }
        return new ModulePlacementMap(
            placements,
            assemblyOwners,
            directoryOwners,
            moduleContext,
            moduleIds.ToArray());
    }

    private bool TryGetAssemblyOwner(Assembly assembly, out string moduleId)
    {
        foreach (var (reference, id) in _assemblyOwners)
        {
            if (reference.TryGetTarget(out var candidate) && ReferenceEquals(candidate, assembly))
            {
                moduleId = id;
                return true;
            }
        }
        moduleId = string.Empty;
        return false;
    }

    private static void RememberDirectory(
        Dictionary<string, string> owners,
        Assembly assembly,
        string moduleId)
    {
        if (assembly.IsDynamic)
            return;
        var directory = AssemblyDirectory(assembly);
        if (directory is not null)
            owners.TryAdd(directory, moduleId);
    }

    private static string? AssemblyDirectory(Assembly assembly)
    {
        try
        {
            var location = assembly.Location;
            if (string.IsNullOrWhiteSpace(location))
                return null;
            var directory = Path.GetDirectoryName(Path.GetFullPath(location));
            return directory is null ? null : NormalizeDirectory(directory);
        }
        catch (Exception exception) when (exception is NotSupportedException
            or ArgumentException
            or IOException)
        {
            return null;
        }
    }

    private static string NormalizeDirectory(string directory) =>
        Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    internal IReadOnlyDictionary<string, ModuleOperationPlacement> Entries => _placements;

    /// <summary>Resolves an explicit module placement. Null/empty names a host platform operation
    /// only when the caller already positively established host ownership; a non-empty unknown id
    /// is unavailable rather than trusted.</summary>
    internal ModuleOperationPlacement Resolve(string? moduleId)
    {
        if (string.IsNullOrWhiteSpace(moduleId))
            return ModuleOperationPlacement.TrustedInProcess;
        return _placements.TryGetValue(moduleId, out var placement)
            ? placement
            : ModuleOperationPlacement.Unavailable;
    }

    /// <summary>Resolves contribution ownership fail-closed. Assemblies admitted as a module entry or
    /// plugin, or secondary assemblies located in that module's directory inside the generation's
    /// collectible load context, belong to that module. Dynamic/ambiguous collectible types are
    /// unknown and refused; only positively non-module default-context assemblies are host-trusted.</summary>
    internal ModuleOwnership ResolveOwner(Type contributionType)
    {
        ArgumentNullException.ThrowIfNull(contributionType);
        var assembly = contributionType.Assembly;
        if (TryGetAssemblyOwner(assembly, out var owner))
            return ModuleOwnership.Owned(owner);
        if (assembly.IsDynamic)
        {
            // A dynamic provider cannot be attributed to one module by directory; it is never
            // silently host-trusted. A single-module collectible generation may attribute it to
            // that module only when the dynamic assembly lives in that module's load context.
            if (_moduleContext is not null
                && _moduleIds.Length == 1
                && ReferenceEquals(AssemblyLoadContext.GetLoadContext(assembly), _moduleContext))
            {
                return ModuleOwnership.Owned(_moduleIds[0]);
            }
            return ModuleOwnership.Unknown();
        }
        var typeContext = AssemblyLoadContext.GetLoadContext(assembly);
        if (_moduleContext is not null)
        {
            if (!ReferenceEquals(typeContext, _moduleContext))
            {
                // Default-context non-module assemblies are host/platform code. Any other collectible
                // context that is not this generation's module context is still not host code.
                return ReferenceEquals(typeContext, AssemblyLoadContext.Default)
                    ? ModuleOwnership.Host()
                    : ModuleOwnership.Unknown();
            }
            var directory = AssemblyDirectory(assembly);
            if (directory is not null && _directoryOwners.TryGetValue(directory, out var byDirectory))
                return ModuleOwnership.Owned(byDirectory);
            return _moduleIds.Length == 1
                ? ModuleOwnership.Owned(_moduleIds[0])
                : ModuleOwnership.Unknown();
        }
        // Synthetic/no-collectible-context maps (tests or platform-only generations): explicit
        // entry/plugin assemblies were matched above; remaining default-context types are host.
        return ModuleOwnership.Host();
    }

    /// <summary>Finds the admitted module that owns a contribution type, or null for host-trusted
    /// contributions. Unknown/dynamic ownership also returns null; callers that dispatch must use
    /// <see cref="ResolveOwner"/> so null is never treated as an in-process fallback.</summary>
    internal string? FindModuleId(Type contributionType)
    {
        var ownership = ResolveOwner(contributionType);
        return ownership.Kind == ModuleOwnershipKind.Module ? ownership.ModuleId : null;
    }
}

/// <summary>Typed sandbox request handed to the host placement dispatcher. It carries only the
/// module id and operation token; the platform seam owns authority and worker admission.</summary>
internal sealed record SandboxedModuleRequest(string ModuleId, string Operation);

/// <summary>Host-side placement dispatcher for module operations. Trusted modules execute
/// in-process in the generation; sandboxed modules go only through the fail-closed sandbox seam;
/// an unavailable placement or sandbox refusal is surfaced as a typed <see cref="ApiException"/>
/// and never falls back to in-process execution.</summary>
internal sealed class ModuleOperationDispatcher
{
    private readonly ModulePlacementMap _placements;
    private readonly ISandboxModuleDispatcher _sandbox;

    internal ModuleOperationDispatcher(
        ModulePlacementMap placements,
        ISandboxModuleDispatcher sandbox)
    {
        _placements = placements ?? throw new ArgumentNullException(nameof(placements));
        _sandbox = sandbox ?? throw new ArgumentNullException(nameof(sandbox));
    }

    internal ModulePlacementMap Placements => _placements;

    internal async Task<T> DispatchAsync<T>(
        string? moduleId,
        string operation,
        Func<CancellationToken, Task<T>> inProcess,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(inProcess);
        ct.ThrowIfCancellationRequested();
        var placement = _placements.Resolve(moduleId);
        switch (placement)
        {
            case ModuleOperationPlacement.TrustedInProcess:
                return await inProcess(ct).ConfigureAwait(false);
            case ModuleOperationPlacement.Sandboxed:
            {
                var outcome = await _sandbox.DispatchAsync(
                    new SandboxModuleDispatchRequest(moduleId!, operation), ct).ConfigureAwait(false);
                if (!outcome.Succeeded)
                {
                    throw Refusal(
                        outcome.Code ?? ModuleOperationErrorCodes.SandboxUnavailable,
                        outcome.Message ?? "The sandboxed module operation was refused.",
                        moduleId!,
                        operation);
                }
                throw Refusal(
                    ModuleOperationErrorCodes.OperationUnavailable,
                    "This host has no typed decoder for the sandboxed module operation result; "
                    + "arbitrary guest-module assembly execution is not defined.",
                    moduleId!,
                    operation);
            }
            default:
                throw Refusal(
                    ModuleOperationErrorCodes.OperationUnavailable,
                    $"No admitted module '{moduleId}' owns operation '{operation}' in this generation.",
                    moduleId ?? string.Empty,
                    operation);
        }
    }

    /// <summary>Resolves contribution ownership fail-closed, then executes trusted in-process work
    /// or refuses sandboxed/unknown modules with a typed error. Unknown ownership never falls back to
    /// in-process execution.</summary>
    internal async Task<T> DispatchContributionAsync<T>(
        Type contributionType,
        string operation,
        Func<CancellationToken, Task<T>> inProcess,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(contributionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(inProcess);
        ct.ThrowIfCancellationRequested();
        var ownership = _placements.ResolveOwner(contributionType);
        return ownership.Kind switch
        {
            ModuleOwnershipKind.HostTrusted => await inProcess(ct).ConfigureAwait(false),
            ModuleOwnershipKind.Module => await DispatchAsync(
                ownership.ModuleId!, operation, inProcess, ct).ConfigureAwait(false),
            _ => throw Refusal(
                ModuleOperationErrorCodes.OperationUnavailable,
                $"No admitted module owns contribution '{contributionType.FullName}' for operation '{operation}' in this generation.",
                contributionType.FullName ?? contributionType.Name,
                operation),
        };
    }

    internal Task AuthorizeContributionAsync(
        Type contributionType,
        string operation,
        CancellationToken ct = default) =>
        DispatchContributionAsync(
            contributionType,
            operation,
            _ => Task.FromResult(true),
            ct);

    /// <summary>Authorizes one concrete contribution or service instance synchronously before
    /// any typed API code invokes it. Host-trusted and trusted in-process modules pass; sandboxed
    /// isolated and unknown/dynamic contributions refuse with the same typed codes as dispatch
    /// without executing any contribution code.</summary>
    internal void AuthorizeContribution(
        object contribution,
        string operation,
        string? declaredModuleId = null)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        var contributionType = contribution as Type ?? contribution.GetType();
        var ownership = string.IsNullOrWhiteSpace(declaredModuleId)
            ? _placements.ResolveOwner(contributionType)
            : ModuleOwnership.Owned(declaredModuleId);
        switch (ownership.Kind)
        {
            case ModuleOwnershipKind.HostTrusted:
                return;
            case ModuleOwnershipKind.Module:
            {
                var placement = _placements.Resolve(ownership.ModuleId);
                if (placement == ModuleOperationPlacement.TrustedInProcess)
                    return;
                if (placement == ModuleOperationPlacement.Sandboxed)
                {
                    throw Refusal(
                        ModuleOperationErrorCodes.SandboxUnavailable,
                        $"Module '{ownership.ModuleId}' contribution '{contributionType.FullName}' "
                        + $"requires the sandbox for operation '{operation}'; in-process "
                        + "contribution execution is refused and no typed sandboxed contribution "
                        + "path is admitted in this build.",
                        ownership.ModuleId!,
                        operation);
                }
                throw Refusal(
                    ModuleOperationErrorCodes.OperationUnavailable,
                    $"No admitted module '{ownership.ModuleId}' owns contribution "
                    + $"'{contributionType.FullName}' in this generation.",
                    ownership.ModuleId!,
                    operation);
            }
            default:
                throw Refusal(
                    ModuleOperationErrorCodes.OperationUnavailable,
                    $"No admitted module owns contribution '{contributionType.FullName}' for "
                    + $"operation '{operation}' in this generation.",
                    contributionType.FullName ?? contributionType.Name,
                    operation);
        }
    }

    private static ApiException Refusal(
        string code, string message, string moduleId, string operation) =>
        new(new ApiError(
            code,
            message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["moduleId"] = moduleId,
                ["operation"] = operation,
            }));
}

/// <summary>Adapts the host placement dispatcher to the internal seam the typed API consumes.</summary>
internal sealed class ApplicationModuleDispatcher(ModuleOperationDispatcher inner)
    : IApplicationModuleDispatcher
{
    private readonly ModuleOperationDispatcher _inner =
        inner ?? throw new ArgumentNullException(nameof(inner));

    public void Authorize(object contribution, string operation) =>
        _inner.AuthorizeContribution(contribution, operation);

    public string? ModuleIdOf(object contribution)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        var type = contribution as Type ?? contribution.GetType();
        return _inner.Placements.FindModuleId(type);
    }

    public Task<T> DispatchAsync<T>(
        object contribution,
        string operation,
        Func<CancellationToken, Task<T>> inProcess,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        var type = contribution as Type ?? contribution.GetType();
        return _inner.DispatchContributionAsync(type, operation, inProcess, ct);
    }
}
