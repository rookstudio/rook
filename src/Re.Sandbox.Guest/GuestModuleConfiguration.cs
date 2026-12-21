using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Sandbox.Guest;

/// <summary>One module contribution recorded by the guest registration seam.</summary>
public sealed record GuestContributionSummary(string Kind, string Id);

/// <summary>Captures a module's <see cref="IModuleConfiguration"/> calls. Supported registry
/// contributions are retained and recorded as diagnostics, while contributions the guest cannot
/// replay safely across the fresh-worker boundary are also listed in
/// <see cref="Unsupported"/> with a stable kind and id. Content-sort providers and doctor probes
/// remain supported and recorded-only; attachments, account providers, share games, launch
/// extensions, store integrations and daemon handlers are recorded as unsupported instead of
/// failing registration.</summary>
internal sealed class GuestModuleConfiguration(ModuleServices services) : IModuleConfiguration
{
    private readonly HashSet<string> _gameIds = new(StringComparer.Ordinal);

    public ModuleServices Services { get; } = services;

    public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];

    public List<(IGameStatus Game, PluginId? OwnerPluginId)> Games { get; } = [];

    public List<IDoctorProbe> DoctorProbes { get; } = [];

    public List<(PluginId Plugin, IPluginAttachment Attachment)> Attachments { get; } = [];

    public List<IAccountProvider> AccountProviders { get; } = [];

    public List<IShareGame> ShareGames { get; } = [];

    public List<IContentSortProvider> ContentSortProviders { get; } = [];

    public List<ILaunchExtension> LaunchExtensions { get; } = [];

    public List<IStoreIntegration> StoreIntegrations { get; } = [];

    public List<(string Kind, Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> Handler)>
        DaemonHandlers { get; } = [];

    public List<GuestContributionSummary> Recorded { get; } = [];

    public List<GuestContributionSummary> Unsupported { get; } = [];

    public void AddPlugin(PluginId id, IPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        if (string.IsNullOrWhiteSpace(id.Value))
            throw new ArgumentException("Plugin id must be non-empty.", nameof(id));
        if (Plugins.Any(existing => existing.Id == id))
            throw new InvalidOperationException($"Plugin '{id.Value}' is added twice by the module.");
        Plugins.Add((id, plugin));
    }

    public void AddGame(IGameStatus game) => AddGameCore(game, owner: null);

    public void AddGame(IGameStatus game, PluginId owner)
    {
        if (string.IsNullOrWhiteSpace(owner.Value))
            throw new ArgumentException("Game owner plugin id must be non-empty.", nameof(owner));
        AddGameCore(game, owner);
    }

    private void AddGameCore(IGameStatus game, PluginId? owner)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.Id);
        if (!_gameIds.Add(game.Id))
            throw new InvalidOperationException($"Game status '{game.Id}' is added twice by the module.");
        Games.Add((game, owner));
    }

    public void Attach(PluginId plugin, IPluginAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (string.IsNullOrWhiteSpace(plugin.Value))
            throw new ArgumentException("Plugin id must be non-empty.", nameof(plugin));
        Attachments.Add((plugin, attachment));
        Recorded.Add(new GuestContributionSummary("attachment", plugin.Value));
        RecordUnsupported("attachment", plugin.Value);
    }

    public void AddAccountProvider(IAccountProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.Id);
        AccountProviders.Add(provider);
        Recorded.Add(new GuestContributionSummary("accountProvider", provider.Id));
        RecordUnsupported("accountProvider", provider.Id);
    }

    public void AddShareGame(IShareGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.GameId);
        ShareGames.Add(game);
        Recorded.Add(new GuestContributionSummary("shareGame", game.GameId));
        RecordUnsupported("shareGame", game.GameId);
    }

    public void AddContentSortProvider(IContentSortProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.GameId);
        ContentSortProviders.Add(provider);
        Recorded.Add(new GuestContributionSummary("contentSortProvider", provider.GameId));
    }

    public void AddLaunchExtension(ILaunchExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension.Id);
        LaunchExtensions.Add(extension);
        Recorded.Add(new GuestContributionSummary("launchExtension", extension.Id));
        RecordUnsupported("launchExtension", extension.Id);
    }

    public void AddStoreIntegration(IStoreIntegration integration)
    {
        ArgumentNullException.ThrowIfNull(integration);
        ArgumentException.ThrowIfNullOrWhiteSpace(integration.Kind);
        StoreIntegrations.Add(integration);
        Recorded.Add(new GuestContributionSummary("storeIntegration", integration.Kind));
        RecordUnsupported("storeIntegration", integration.Kind);
    }

    public void AddDoctorProbe(IDoctorProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentException.ThrowIfNullOrWhiteSpace(probe.Id);
        if (probe.Id.Length > GuestContributionLimits.MaxIdentityLength
            || GuestJson.HasControl(probe.Id))
        {
            throw new ArgumentException(
                "Doctor probe id is too long or contains control characters.",
                nameof(probe));
        }

        DoctorProbes.Add(probe);
        Recorded.Add(new GuestContributionSummary("doctorProbe", probe.Id));
    }

    public void AddDaemonHandler(
        string kind,
        Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(handler);
        if (DaemonHandlers.Any(existing => string.Equals(existing.Kind, kind, StringComparison.Ordinal)))
            throw new InvalidOperationException($"Daemon operation kind '{kind}' is claimed twice.");
        DaemonHandlers.Add((kind, handler));
        RecordUnsupported("daemonHandler", kind);
    }

    private void RecordUnsupported(string kind, string id)
    {
        var summary = new GuestContributionSummary(kind, id);
        if (!Unsupported.Contains(summary))
            Unsupported.Add(summary);
    }
}
