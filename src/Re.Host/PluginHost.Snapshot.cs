using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Host;

/// <summary>The host's own record of the static registration graph as observed after resolution:
/// the exact builder declarations each plugin made and the extension points the host resolved.
/// Internal to the host and its test host; it is not a plugin-facing surface and carries no
/// serialization contract.</summary>
internal sealed record HostRegistrationSnapshot(
    IReadOnlyList<HostPluginRegistration> Plugins,
    IReadOnlyList<HostExtensionPointRegistration> ExtensionPoints);

internal sealed record HostPluginRegistration(
    PluginId Id,
    Type PluginType,
    TrustLevel Trust,
    PluginState State,
    IReadOnlyList<HostCommandRegistration> Commands,
    IReadOnlyList<Type> Exports,
    IReadOnlyList<HostImportRegistration> Imports,
    IReadOnlyList<HostComponentRegistration> Components,
    IReadOnlyList<HostExtensionPointDeclaration> DeclaredExtensionPoints,
    IReadOnlyList<HostStaticContribution> StaticContributions,
    IReadOnlyList<PermissionId> GrantedPermissions,
    IReadOnlyList<ContributionStatus> Diagnostics);

internal sealed record HostCommandRegistration(
    CommandDeclaration Declaration,
    Type CommandType,
    Type InputType,
    Type OutputType,
    Type? PayloadType,
    Type? CompleterConfigType);

internal sealed record HostImportRegistration(
    Type ServiceType,
    ImportPolicy Policy,
    bool Available);

internal sealed record HostComponentRegistration(
    string Id,
    Type ComponentType,
    int CurrentVersion,
    bool Repair,
    bool SilentRepair,
    bool HasMigration);

internal sealed record HostExtensionPointDeclaration(
    ExtensionPointId Id,
    Type ContributionType,
    ExtensionPointPolicy Policy,
    ExtensionPointContract? Contract = null,
    IReadOnlyList<string>? Operations = null);

internal sealed record HostStaticContribution(
    ExtensionPointId Point,
    Type ContributionType,
    PluginId Source,
    int DeclarationIndex,
    ContributionMeta Meta,
    bool IsLazy,
    object? Value);

internal sealed record HostExtensionPointRegistration(
    ExtensionPointId Id,
    Type ContributionType,
    ExtensionPointPolicy Policy,
    PluginId DeclaredBy,
    ExtensionPointStatus Status,
    IReadOnlyList<ContributionStatus> Verdicts,
    ExtensionPointContract? Contract = null,
    IReadOnlyList<string>? Operations = null);

public sealed partial class PluginHost
{
    /// <summary>Snapshots every registered plugin's builder declarations and every resolved
    /// extension point. Read-only and side-effect free; the returned values never include service
    /// containers or activation contexts.</summary>
    internal HostRegistrationSnapshot SnapshotRegistration()
    {
        var plugins = new List<HostPluginRegistration>(_plugins.Count);
        var declarationIndex = 0;
        foreach (var plugin in _plugins)
        {
            var commands = new List<HostCommandRegistration>(plugin.Builder.Commands.Count);
            foreach (var registration in plugin.Builder.Commands.Values)
            {
                commands.Add(new HostCommandRegistration(
                    registration.Declaration,
                    registration.CommandType,
                    registration.TIn,
                    registration.TOut,
                    registration.CommandType.GetCustomAttribute<PayloadAttribute>()?.PayloadType,
                    registration.CompleterConfig?.GetType()));
            }

            var imports = new List<HostImportRegistration>(plugin.Builder.Imports.Count);
            foreach (var import in plugin.Builder.Imports)
            {
                imports.Add(new HostImportRegistration(
                    import.ServiceType,
                    import.Policy,
                    IsStructurallyAvailable(plugin, import.ServiceType)));
            }

            var components = new List<HostComponentRegistration>(plugin.Builder.Components.Count);
            foreach (var component in plugin.Builder.Components)
            {
                components.Add(new HostComponentRegistration(
                    component.Id,
                    component.ComponentType,
                    component.CurrentVersion,
                    component.Repair,
                    component.SilentRepair,
                    component.Migrate is not null));
            }

            var declaredPoints =
                new List<HostExtensionPointDeclaration>(plugin.Builder.DeclaredExtensionPoints.Count
                    + plugin.Builder.DeclaredContractExtensionPoints.Count);
            foreach (var (id, policy, contributionType) in plugin.Builder.DeclaredExtensionPoints)
                declaredPoints.Add(new HostExtensionPointDeclaration(id, contributionType, policy));
            foreach (var (declaration, policy) in plugin.Builder.DeclaredContractExtensionPoints)
                declaredPoints.Add(new HostExtensionPointDeclaration(
                    declaration.Contract.Point,
                    typeof(ExtensionContractContribution),
                    policy,
                    declaration.Contract,
                    declaration.Operations));

            var contributions =
                new List<HostStaticContribution>(plugin.Builder.StaticContributions.Count);
            for (var contributionIndex = 0;
                 contributionIndex < plugin.Builder.StaticContributions.Count;
                 contributionIndex++)
            {
                var (point, contributionType, pending) =
                    plugin.Builder.StaticContributions[contributionIndex];
                contributions.Add(new HostStaticContribution(
                    point,
                    contributionType,
                    pending.Source,
                    declarationIndex++,
                    pending.Meta,
                    pending.Factory is not null,
                    pending.Value));
            }

            var granted = _granted.TryGetValue(plugin.Id, out var permissions)
                ? permissions.ToList()
                : new List<PermissionId>();
            var diagnostics = _diagnostics.TryGetValue(plugin.Id, out var recorded)
                ? recorded.ToList()
                : new List<ContributionStatus>();

            plugins.Add(new HostPluginRegistration(
                plugin.Id,
                plugin.Plugin.GetType(),
                plugin.Trust,
                plugin.State,
                commands,
                plugin.Builder.Exports.Select(export => export.Type).ToList(),
                imports,
                components,
                declaredPoints,
                contributions,
                granted,
                diagnostics));
        }

        var extensionPoints = new List<HostExtensionPointRegistration>(_extensionPoints.Count);
        foreach (var point in _extensionPoints.Values)
        {
            extensionPoints.Add(new HostExtensionPointRegistration(
                point.Id,
                point.ContributionType,
                point.Policy,
                point.DeclaredBy,
                point.Status,
                point.Verdicts.ToList(),
                point.Contract,
                point.IsContract ? point.Operations : null));
        }

        return new HostRegistrationSnapshot(plugins, extensionPoints);
    }

    /// <summary>Whether an import resolves by structure, without invoking any export factory.
    /// The own plugin container is queried through <see cref="IServiceProviderIsService"/>; other
    /// plugins count only when they are activation-live and publish the service type.</summary>
    private bool IsStructurallyAvailable(RegisteredPlugin plugin, Type serviceType)
    {
        if (IsActivationLive(plugin)
            && plugin.Container is IServiceProviderIsService services
            && services.IsService(serviceType))
        {
            return true;
        }
        if (_exports.TryGetValue(serviceType, out var entries))
        {
            foreach (var entry in entries)
            {
                if (IsActivationLive(RequirePlugin(entry.Source)))
                    return true;
            }
        }
        return false;
    }
}
