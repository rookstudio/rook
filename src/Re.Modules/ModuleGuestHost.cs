using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>Host-owned seam that lets the module loader place an admitted registry module in a
/// confined worker without loading its assembly into the launcher process. The loader still
/// verifies the package, snapshot and ABI first; the returned shim then goes through the normal
/// registration, group, game, plugin and dynamic-source validation.</summary>
internal interface IModuleGuestHost
{
    /// <summary>Whether this admitted module must be executed by the guest runtime instead of
    /// in-process code loading. The verified snapshot directory lets the host require an explicit
    /// module sandbox declaration before changing placement.</summary>
    bool ShouldRunAsGuest(
        ModuleManifest manifest,
        ModuleTrustCheck trust,
        string snapshotDirectory);

    /// <summary>Runs guest registration for one verified snapshot and returns the host-side shim
    /// module that registers the validated proxies and dynamic command sources.</summary>
    ILauncherModule CreateGuestModule(
        ModuleManifest manifest,
        string snapshotDirectory,
        string snapshotAssemblyPath,
        ModuleTrustCheck trust,
        string generationId);
}

/// <summary>Marker for a host-owned dynamic command source backed by a sandboxed guest module.
/// The host issues its command root without requiring it to name a help group: guest command ids
/// keep their plugin namespace prefix while their routes are validated by the CLI surface.</summary>
internal interface IGuestDynamicCommandSource : Re.Contracts.Commands.IDynamicCommandSource
{
    string ModuleId { get; }

    /// <summary>The module help-group root the loader checks against the manifest and owns for
    /// this generation. The public <see cref="Re.Contracts.Commands.IDynamicCommandSource.CommandRoot"/>
    /// remains the command-id namespace prefix the CLI surface validates declarations against.</summary>
    string ModuleCommandRoot { get; }
}

/// <summary>Resolves the ownership root the loader uses for a dynamic command source.</summary>
internal static class ModuleDynamicSourceRoots
{
    internal static string Of(Re.Contracts.Commands.IDynamicCommandSource source) =>
        source is IGuestDynamicCommandSource guest ? guest.ModuleCommandRoot : source.CommandRoot;
}
