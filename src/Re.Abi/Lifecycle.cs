using Microsoft.Extensions.Logging;

namespace Re.Abi;

/// <summary>A plugin. The unit of registration, activation and deactivation.</summary>
public interface IPlugin
{
    /// <summary>Synchronous registration. Must be side-effect free: called while the graph is
    /// being built, before any activation, possibly for a disabled plugin.</summary>
    void Configure(IPluginBuilder builder);

    /// <summary>Activation. Here a plugin can read the store, subscribe, publish dynamic
    /// contributions.</summary>
    Task ActivateAsync(IActivationContext context, CancellationToken ct);

    /// <summary>Deactivation — a first-class, non-optional operation. Must tear down everything:
    /// subscriptions, workers, dynamic contributions, exports.</summary>
    Task DeactivateAsync(CancellationToken ct);
}

/// <summary>Accumulates what a plugin declares during <see cref="IPlugin.Configure"/>.</summary>
public interface IPluginBuilder
{
    /// <summary>The plugin's identity, seeded by the host from the plugin manifest before
    /// <see cref="IPlugin.Configure"/> runs.</summary>
    PluginId Id { get; }

    /// <summary>Declares a typed extension-point slot with a policy.</summary>
    void DefineExtensionPoint<TContribution>(ExtensionPointId id, ExtensionPointPolicy policy);

    /// <summary>Adds a static contribution value to an extension point.</summary>
    void Contribute<TContribution>(ExtensionPointId id, TContribution contribution,
                                   ContributionMeta? meta = null);

    /// <summary>Adds a lazy static contribution, materialized from the plugin's container.</summary>
    void Contribute<TContribution>(ExtensionPointId id, Func<IServiceProvider, TContribution> factory,
                                   ContributionMeta? meta = null);

    /// <summary>Publishes a service for other plugins to import.</summary>
    void Export<TService>(Func<IServiceProvider, TService> factory) where TService : class;

    /// <summary>Requests a service exported by another plugin (or provided by this plugin's own
    /// container).</summary>
    IImport<TService> Import<TService>(ImportPolicy policy = ImportPolicy.Optional) where TService : class;

    /// <summary>Registers a command type; its id comes from <see cref="CommandAttribute"/>.</summary>
    void AddCommand<TCommand, TIn, TOut>() where TCommand : ICommand<TIn, TOut>;

    /// <summary>Registers a service into this plugin's private container.</summary>
    void AddService<TService, TImplementation>() where TImplementation : class, TService;

    /// <summary>Declares a component (store entity with a version and migrations).</summary>
    IComponentBuilder<TComponent> Component<TComponent>() where TComponent : class;
}

/// <summary>What a plugin sees during activation. No ambient access to the host's DI container.</summary>
public interface IActivationContext
{
    /// <summary>This plugin's identity.</summary>
    PluginId Id { get; }

    /// <summary>This plugin's manifest version.</summary>
    string Version { get; }

    /// <summary>Trust tier this plugin was registered under.</summary>
    TrustLevel Trust { get; }

    /// <summary>Logger bound to this plugin.</summary>
    ILogger Log { get; }

    /// <summary>The platform component store.</summary>
    IStore Store { get; }

    /// <summary>The platform typed-event bus.</summary>
    IEvents Events { get; }

    /// <summary>The platform background-job runner.</summary>
    IJobs Jobs { get; }

    /// <summary>The platform secret vault for this plugin's own secrets.</summary>
    ISecretVault Secrets { get; }

    /// <summary>This plugin's private container.</summary>
    IServiceProvider Services { get; }

    /// <summary>Cancelled when this plugin is being deactivated.</summary>
    CancellationToken Lifetime { get; }

    /// <summary>Resolves a live view of an extension point.</summary>
    IExtensionPoint<TContribution> ExtensionPoint<TContribution>(ExtensionPointId id);

    /// <summary>Dynamic contribution, discovered at runtime. The returned handle revokes it when
    /// disposed.</summary>
    IDisposable Contribute<TContribution>(ExtensionPointId id, TContribution contribution,
                                          ContributionMeta? meta = null);

    /// <summary>Whether this plugin holds <paramref name="permission"/>. Advisory in v1.</summary>
    bool HasPermission(PermissionId permission);

    /// <summary>Verdicts for THIS plugin's contributions. Basis for <c>rl plugins doctor</c> and
    /// graceful self-degradation: a plugin sees what did not get picked up and why.</summary>
    IReadOnlyList<ContributionStatus> Diagnostics { get; }
}

/// <summary>Lifecycle state of a plugin.</summary>
public enum PluginState
{
    /// <summary>Metadata present, not yet resolved.</summary>
    Discovered,

    /// <summary>Resolved: abi/contracts/imports satisfied.</summary>
    Resolved,

    /// <summary><see cref="IPlugin.ActivateAsync"/> in flight.</summary>
    Activating,

    /// <summary>Active and contributing.</summary>
    Active,

    /// <summary>Failed to resolve or activate.</summary>
    Failed,

    /// <summary>Deliberately disabled (and deactivated).</summary>
    Disabled,

    /// <summary>Quarantined (e.g. contract range left behind).</summary>
    Quarantined
}