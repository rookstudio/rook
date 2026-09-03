using Microsoft.Extensions.Logging;
using Re.Abi;

namespace Re.Host;

/// <summary>What a plugin sees during activation, closing over the broker and its own
/// registered plugin record.</summary>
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

    public string Version => _plugin.Version;

    public TrustLevel Trust => _plugin.Trust;

    public ILogger Log => _logger;

    // The migration-aware store, so component entities are upgraded before the plugin reads them.
    public IStore Store => _host.Store;

    // Per-plugin event bus: subscriptions die with the plugin.
    public IEvents Events => _plugin.Events;

    public IJobs Jobs => _host.Jobs;

    // Scoped to this plugin: the vault view refuses a reference any other plugin stored, so
    // ownership is enforced by the platform rather than promised by the plugin.
    public ISecretVault Secrets => new ScopedSecretVault(_host.Secrets, _plugin.Id);

    public IServiceProvider Services => _host.Services(_plugin.Id);

    public CancellationToken Lifetime => _plugin.Lifetime;

    public IExtensionPoint<TContribution> ExtensionPoint<TContribution>(ExtensionPointId id)
        => _host.ExtensionPoint<TContribution>(id);

    public IDisposable Contribute<TContribution>(ExtensionPointId id, TContribution contribution, ContributionMeta? meta = null)
        => _host.Contribute(_plugin.Id, id, contribution, meta);

    // Deny by default, and consult only what the user actually granted. The old `=> true` made every
    // permission check a formality: a plugin asking politely was told yes, which taught authors that
    // the question is decoration. A capability system whose default is "yes" has no default at all.
    public bool HasPermission(PermissionId permission) => _host.IsGranted(_plugin.Id, permission);

    public IReadOnlyList<ContributionStatus> Diagnostics => _host.Diagnostics(_plugin.Id);
}