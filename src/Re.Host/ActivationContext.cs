using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Re.Abi;

namespace Re.Host;

/// <summary>The plugin-facing view during activation, closing over the broker and its registered record.</summary>
internal sealed class ActivationContext : IActivationContext
{
    private readonly PluginHost _host;
    private readonly RegisteredPlugin _plugin;
    private readonly ILogger _logger;

    public ActivationContext(PluginHost host, RegisteredPlugin plugin, ILogger logger)
    {
        _host = host;
        _plugin = plugin;
        _logger = logger;
    }

    public PluginId Id => _plugin.Id;

    public ModuleOrigin? Origin => _plugin.Origin;

    public string Version => _plugin.Version;

    public TrustLevel Trust => _plugin.Trust;

    public ILogger Log => _logger;

    // The version-checking store, so a plugin never reads a component from another version.
    public IStore Store => _host.Store;

    // Per-plugin event bus: subscriptions die with the plugin.
    public IEvents Events => _plugin.Events;

    public IJobs Jobs => _host.Jobs;

    // Vault view scoped to this plugin: foreign references are refused, so ownership is platform-enforced.
    public ISecretVault Secrets => new ScopedSecretVault(_host.Secrets, _plugin.Id);

    public IServiceProvider Services => _host.Services(_plugin.Id);

    public CancellationToken Lifetime => _plugin.Lifetime;

    public IExtensionPoint<TContribution> ExtensionPoint<TContribution>(ExtensionPointId id)
        => _host.ExtensionPoint<TContribution>(id);

    public IExtensionContractRuntime ExtensionContracts => _host.ExtensionContracts;

    public bool TryExtensionPoint<TContribution>(
        ExtensionPointId id, [NotNullWhen(true)] out IExtensionPoint<TContribution>? point)
        => _host.TryExtensionPoint(id, out point);

    public IDisposable Contribute<TContribution>(ExtensionPointId id, TContribution contribution, ContributionMeta? meta = null)
        => _host.Contribute(_plugin.Id, id, contribution, meta);

    public void Attach(IPluginAttachment attachment) => _host.Attach(_plugin.Id, attachment);

    // Deny by default: only permissions the user actually granted pass.
    public bool HasPermission(PermissionId permission) => _host.IsGranted(_plugin.Id, permission);

    public IReadOnlyList<ContributionStatus> Diagnostics => _host.Diagnostics(_plugin.Id);
}