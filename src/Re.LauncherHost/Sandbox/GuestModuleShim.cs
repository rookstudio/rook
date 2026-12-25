using System.Collections.Immutable;
using System.Text.Json;
using Re.Abi;
using Re.Application.Doctor;
using Re.Contracts.Commands;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Modules;
using Re.Host;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.LauncherHost;

/// <summary>Host-side shim for one admitted guest module. It contains no module code: registration
/// contributes only host-owned proxies (game status reads a cached snapshot, plugin metadata and
/// dynamic command sources that dispatch fresh sandboxed workers per invocation).</summary>
internal sealed class GuestModuleShim(
    ModuleManifest manifest,
    GuestModuleSession session,
    GuestRegistrationResult registration) : ILauncherModule
{
    private readonly ModuleManifest _manifest = manifest;
    private readonly GuestModuleSession _session = session;
    private readonly GuestRegistrationResult _registration = registration;

    public string Id => _manifest.Id;

    public IReadOnlyList<ModuleCommandGroup> Groups => _registration.Snapshot.Groups;

    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var snapshot = _registration.Snapshot;
        var pluginIds = snapshot.Plugins
            .Select(plugin => plugin.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var plugin in snapshot.Plugins)
        {
            if (plugin is null || string.IsNullOrWhiteSpace(plugin.Id))
                throw new InvalidOperationException("A guest plugin has an empty identity.");
            if (GuestPluginExportValidation.ValidatePluginSnapshot(plugin) is { } pluginError)
            {
                throw new InvalidOperationException(
                    $"Guest plugin '{plugin.Id}' has invalid vocabulary or export metadata: {pluginError}");
            }
            builder.AddPlugin(new PluginId(plugin.Id), new GuestPluginProxy(_session, plugin));
        }

        foreach (var game in snapshot.Games)
        {
            var proxy = GuestGameStatusProxyFactory.Create(_session, game);
            if (!string.IsNullOrWhiteSpace(game.OwnerPluginId)
                && pluginIds.Contains(game.OwnerPluginId))
            {
                builder.AddGame(proxy, new PluginId(game.OwnerPluginId));
            }
            else
            {
                builder.AddGame(proxy);
            }
        }

        if (snapshot.StatusProviders is { Count: > 0 } statusProviders)
        {
            if (statusProviders.Count > GuestContributionLimits.MaxStatusProviders)
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot declares too many status providers.");
            }
            var registry = builder.Services.Find<IGameStatusRegistry>()
                ?? throw new InvalidOperationException(
                    "The host module service bag has no game status registry for guest status providers.");
            var seenProviderIndexes = new HashSet<int>();
            foreach (var provider in statusProviders)
            {
                if (provider is null
                    || provider.Index < 0
                    || provider.Index >= GuestContributionLimits.MaxStatusProviders
                    || !seenProviderIndexes.Add(provider.Index))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot contains an invalid status provider descriptor.");
                }
                if (provider.TypeName is null
                    || provider.TypeName.Length > 128
                    || provider.TypeName.Any(char.IsControl))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot contains an invalid status provider type name.");
                }
                registry.AddProvider(new GuestGameStatusProviderProxy(_session, provider.Index));
            }
        }

        if (snapshot.DoctorProbes is { Count: > 0 } doctorProbes)
        {
            if (doctorProbes.Count > GuestContributionLimits.MaxDoctorProbes)
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot declares too many doctor probes.");
            }
            var seenProbeIndexes = new HashSet<int>();
            foreach (var probe in doctorProbes)
            {
                if (probe is null
                    || probe.Index < 0
                    || probe.Index >= GuestContributionLimits.MaxDoctorProbes
                    || !seenProbeIndexes.Add(probe.Index))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot contains an invalid doctor probe descriptor.");
                }
                if (string.IsNullOrWhiteSpace(probe.Id)
                    || probe.Id.Length > GuestContributionLimits.MaxIdentityLength
                    || probe.Id.Any(char.IsControl)
                    || !Enum.IsDefined(probe.Area))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot contains an invalid doctor probe identity.");
                }
                builder.AddDoctorProbe(new GuestDoctorProbeProxy(_session, probe));
            }
        }

        var contentSortProviders = snapshot.ContentSortProviders;
        if (contentSortProviders is null)
        {
            throw new InvalidOperationException(
                "The guest registration snapshot has no content-sort provider collection.");
        }
        if (contentSortProviders.Count > GuestContributionLimits.MaxContentSortProviders)
        {
            throw new InvalidOperationException(
                "The guest registration snapshot declares too many content-sort providers.");
        }
        var seenSortIndexes = new HashSet<int>();
        var seenSortGameIds = new HashSet<string>(StringComparer.Ordinal);
        var sortProxies = new List<GuestContentSortProviderProxy>(contentSortProviders.Count);
        for (var index = 0; index < contentSortProviders.Count; index++)
        {
            var provider = contentSortProviders[index];
            if (provider is null
                || provider.Index != index
                || provider.Index < 0
                || provider.Index >= GuestContributionLimits.MaxContentSortProviders
                || !seenSortIndexes.Add(provider.Index))
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid content-sort provider descriptor.");
            }
            if (string.IsNullOrWhiteSpace(provider.GameId)
                || provider.GameId.Length > GuestContributionLimits.MaxIdentityLength
                || provider.GameId.Any(char.IsControl)
                || !seenSortGameIds.Add(provider.GameId))
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid content-sort provider game id.");
            }
            sortProxies.Add(new GuestContentSortProviderProxy(_session, provider));
        }
        foreach (var proxy in sortProxies)
            builder.AddContentSortProvider(proxy);

        var launchExtensions = snapshot.LaunchExtensions
            ?? throw new InvalidOperationException(
                "The guest registration snapshot has no launch extension collection.");
        if (launchExtensions.Count > GuestContributionLimits.MaxLaunchExtensions)
        {
            throw new InvalidOperationException(
                "The guest registration snapshot declares too many launch extensions.");
        }
        var seenLaunchIndexes = new HashSet<int>();
        var seenLaunchIds = new HashSet<string>(StringComparer.Ordinal);
        var launchProxies = new List<GuestLaunchExtensionProxy>(launchExtensions.Count);
        for (var index = 0; index < launchExtensions.Count; index++)
        {
            var extension = launchExtensions[index];
            var descriptorError = extension is null
                ? "launch extension descriptor is missing"
                : GuestPluginExportValidation.ValidateLaunchExtensionSummary(extension);
            if (extension is null
                || extension.Index != index
                || !seenLaunchIndexes.Add(extension.Index)
                || descriptorError is not null
                || !seenLaunchIds.Add(extension.Id))
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid launch extension descriptor"
                    + (descriptorError is null ? "." : $": {descriptorError}"));
            }
            launchProxies.Add(new GuestLaunchExtensionProxy(_session, extension));
        }
        foreach (var proxy in launchProxies)
            builder.AddLaunchExtension(proxy);

        var shareGames = snapshot.ShareGames
            ?? throw new InvalidOperationException(
                "The guest registration snapshot has no share adapter collection.");
        if (shareGames.Count > GuestContributionLimits.MaxShareGames)
        {
            throw new InvalidOperationException(
                "The guest registration snapshot declares too many share adapters.");
        }
        var shareGameIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < shareGames.Count; index++)
        {
            var descriptor = shareGames[index];
            if (descriptor is null || descriptor.Index != index)
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid share adapter descriptor.");
            }
            var descriptorError =
                GuestContributionValidation.ValidateShareGameSummary(descriptor);
            if (descriptorError is not null || !shareGameIds.Add(descriptor.GameId))
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid share adapter descriptor"
                    + (descriptorError is null ? "." : $": {descriptorError}"));
            }
            GuestShareGameProxy proxy = descriptor.PayloadContract is { } payloadContract
                ? new GuestShareGameWithPayloadContractProxy(
                    _session,
                    descriptor,
                    payloadContract)
                : new GuestShareGameProxy(_session, descriptor);
            builder.AddShareGame(proxy);
        }

        var serverBrowsers = snapshot.ServerBrowsers
            ?? throw new InvalidOperationException(
                "The guest registration snapshot has no server browser collection.");
        if (serverBrowsers.Count > GuestContributionLimits.MaxServerBrowsers)
        {
            throw new InvalidOperationException(
                "The guest registration snapshot declares too many server browsers.");
        }
        var browserRegistry = serverBrowsers.Count == 0
            ? null
            : builder.Services.Find<ServerBrowserRegistry>()
                ?? throw new InvalidOperationException(
                    "The host module service bag has no server browser registry for guest browsers.");
        var serverBrowserIds = new HashSet<string>(StringComparer.Ordinal);
        var attachmentHandles =
            new Dictionary<(string Kind, string Id), IPluginAttachment>();
        for (var index = 0; index < serverBrowsers.Count; index++)
        {
            var descriptor = serverBrowsers[index];
            if (descriptor is null || descriptor.Index != index)
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid server browser descriptor.");
            }
            var descriptorError =
                GuestContributionValidation.ValidateServerBrowserSummary(descriptor);
            if (descriptorError is not null || !serverBrowserIds.Add(descriptor.GameId))
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid server browser "
                    + "descriptor"
                    + (descriptorError is null ? "." : $": {descriptorError}"));
            }
            GuestServerBrowserProxy proxy = descriptor.SupportsJoin
                ? new GuestServerBrowserJoinProxy(_session, descriptor)
                : new GuestServerBrowserProxy(_session, descriptor);
            attachmentHandles[(GuestAttachmentKinds.ServerBrowser, descriptor.GameId)] =
                browserRegistry!.AddWithOwner(proxy);
        }

        var netplayGames = snapshot.NetplayGames
            ?? throw new InvalidOperationException(
                "The guest registration snapshot has no netplay adapter collection.");
        if (netplayGames.Count > GuestContributionLimits.MaxNetplayGames)
        {
            throw new InvalidOperationException(
                "The guest registration snapshot declares too many netplay adapters.");
        }
        var netplayRegistry = netplayGames.Count == 0
            ? null
            : builder.Services.Find<NetplayGameRegistry>()
                ?? throw new InvalidOperationException(
                    "The host module service bag has no netplay registry for guest adapters.");
        var netplayGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < netplayGames.Count; index++)
        {
            var descriptor = netplayGames[index];
            if (descriptor is null || descriptor.Index != index)
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid netplay adapter descriptor.");
            }
            var descriptorError =
                GuestContributionValidation.ValidateNetplayGameSummary(descriptor);
            if (descriptorError is not null || !netplayGameIds.Add(descriptor.GameId))
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid netplay adapter "
                    + "descriptor"
                    + (descriptorError is null ? "." : $": {descriptorError}"));
            }
            attachmentHandles[(GuestAttachmentKinds.NetplayGame, descriptor.GameId)] =
                netplayRegistry!.RegisterWithOwner(
                    new GuestNetplayGameProxy(_session, descriptor));
        }

        var attachments = snapshot.Attachments
            ?? throw new InvalidOperationException(
                "The guest registration snapshot has no attachment collection.");
        if (attachments.Count > GuestContributionLimits.MaxAttachments)
        {
            throw new InvalidOperationException(
                "The guest registration snapshot declares too many plugin attachments.");
        }
        var attachmentIndexes = new HashSet<int>();
        for (var index = 0; index < attachments.Count; index++)
        {
            var descriptor = attachments[index];
            if (descriptor is null
                || descriptor.Index != index
                || !attachmentIndexes.Add(descriptor.Index))
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid attachment descriptor.");
            }
            var descriptorError =
                GuestContributionValidation.ValidateAttachmentSummary(descriptor);
            if (descriptorError is not null || !pluginIds.Contains(descriptor.PluginId))
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot contains an invalid attachment descriptor"
                    + (descriptorError is null ? "." : $": {descriptorError}"));
            }
            var targetsExist = descriptor.Kind switch
            {
                GuestAttachmentKinds.ShareGame =>
                    shareGameIds.Contains(descriptor.TargetId!),
                GuestAttachmentKinds.ServerBrowser =>
                    serverBrowserIds.Contains(descriptor.TargetId!),
                GuestAttachmentKinds.NetplayGame =>
                    netplayGameIds.Contains(descriptor.TargetId!),
                GuestAttachmentKinds.Custom => descriptor.TargetId is null,
                _ => false,
            };
            if (!targetsExist)
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot attachment targets an undeclared contribution.");
            }

            IPluginAttachment attachment;
            if (descriptor.Kind is GuestAttachmentKinds.ServerBrowser
                or GuestAttachmentKinds.NetplayGame)
            {
                if (!attachmentHandles.TryGetValue(
                        (descriptor.Kind, descriptor.TargetId!),
                        out attachment!))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot attachment targets an unregistered contribution.");
                }
            }
            else
            {
                attachment = new GuestAttachmentProxy(_session, descriptor);
            }
            builder.Attach(new PluginId(descriptor.PluginId), attachment);
        }

        var dynamicRegistry = builder.Services.Find<DynamicCommandSourceRegistry>()
            ?? throw new InvalidOperationException(
                "The host module service bag has no dynamic command source registry.");
        var declaredRoots = new HashSet<string>(StringComparer.Ordinal);
        if (_manifest.IsGame)
        {
            foreach (var game in _manifest.Contributes?.Games ?? [])
                foreach (var root in game.Roots ?? [])
                    declaredRoots.Add(root);
        }
        foreach (var root in _manifest.Contributes?.CommandRoots ?? [])
            declaredRoots.Add(root);
        var groupNames = snapshot.Groups
            .Select(group => group.Name)
            .ToHashSet(StringComparer.Ordinal);

        var byPrefix = new Dictionary<string, List<(string PluginId, CommandDeclaration Declaration)>>(
            StringComparer.Ordinal);
        var seenCommandIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plugin in snapshot.Plugins)
        {
            foreach (var declaration in plugin.Commands)
            {
                var id = declaration.Id.Value;
                if (!seenCommandIds.Add(id))
                    throw new InvalidOperationException(
                        $"Guest command '{id}' is declared more than once.");
                if (!CommandPath.TryParse(id, out var prefix, out var segments, out var error)
                    || segments.IsDefaultOrEmpty)
                {
                    throw new InvalidOperationException(
                        $"Guest command '{id}' has an invalid id: {error ?? "no route path"}");
                }
                var first = segments[0];
                if (!groupNames.Contains(first))
                {
                    throw new InvalidOperationException(
                        $"Guest command '{id}' is outside its registered command groups.");
                }
                if (!declaredRoots.Contains(first))
                {
                    throw new InvalidOperationException(
                        $"Guest command '{id}' is outside the roots the manifest declares.");
                }
                var key = prefix + "\0" + first;
                if (!byPrefix.TryGetValue(key, out var commands))
                {
                    commands = [];
                    byPrefix[key] = commands;
                }
                commands.Add((plugin.Id, declaration));
            }
        }

        foreach (var (key, commands) in byPrefix.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var separator = key.IndexOf('\0');
            var prefix = separator < 0 ? key : key[..separator];
            var root = separator < 0 ? prefix : key[(separator + 1)..];
            var source = new GuestDynamicCommandSource(
                _session,
                _manifest.Id,
                prefix,
                root,
                commands);
            dynamicRegistry.Add(source);
        }
    }
}

/// <summary>Host proxy for one guest-supplied dynamic status provider. Every
/// <see cref="ListAsync"/> dispatches a fresh worker invocation and returns host proxies for the
/// provider's current games, with capability and status metadata from that same read.</summary>
internal sealed class GuestGameStatusProviderProxy(
    GuestModuleSession session,
    int providerIndex) : IGameStatusProvider
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));

    internal int ProviderIndex { get; } = providerIndex;

    public async Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
    {
        var entries = await _session.ListStatusProviderAsync(ProviderIndex, ct).ConfigureAwait(false);
        var games = new List<IGameStatus>(entries.Count);
        foreach (var entry in entries)
        {
            games.Add(GuestGameStatusProxyFactory.Create(
                _session,
                entry.Game,
                ProviderIndex,
                entry.Status));
        }
        return games;
    }
}

/// <summary>Host proxy for one guest launch extension. Its id comes from the registration
/// snapshot; each extend and prepare phase dispatches a fresh confined worker invocation.</summary>
internal sealed class GuestLaunchExtensionProxy(
    GuestModuleSession session,
    GuestLaunchExtensionSummary descriptor) : ILaunchExtension
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestLaunchExtensionSummary _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public string Id => _descriptor.Id;

    public Task<LaunchDescription> ExtendAsync(
        LaunchExtensionContext context,
        LaunchDescription description,
        CancellationToken ct = default) =>
        _session.ExtendLaunchExtensionAsync(_descriptor.Index, context, description, ct);

    public Task PrepareAsync(
        LaunchExtensionContext context,
        LaunchDescription approved,
        CancellationToken ct = default) =>
        _session.PrepareLaunchExtensionAsync(_descriptor.Index, context, approved, ct);
}

/// <summary>Host proxy for one guest content-sort provider. Metadata comes from the registration
/// snapshot; each <see cref="PlanAsync"/> dispatches a fresh worker invocation.</summary>
internal sealed class GuestContentSortProviderProxy(
    GuestModuleSession session,
    GuestContentSortProviderSummary descriptor) : IContentSortProvider
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestContentSortProviderSummary _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public string GameId => _descriptor.GameId;

    public Task<ContentSortPlan> PlanAsync(
        ContentSortProviderRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _session.PlanContentSortAsync(_descriptor.Index, request, ct);
    }
}

/// <summary>Host proxy for one guest doctor probe. Metadata comes from the registration snapshot;
/// each <see cref="InspectAsync"/> dispatches a fresh worker invocation.</summary>
internal sealed class GuestDoctorProbeProxy(
    GuestModuleSession session,
    GuestDoctorProbeSummary descriptor) : IDoctorProbe
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestDoctorProbeSummary _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public string Id => _descriptor.Id;

    public DoctorArea Area => _descriptor.Area;

    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
        _session.InspectDoctorProbeAsync(_descriptor.Index, ct);
}

/// <summary>Host proxy for one guest plugin's activation metadata. Commands are served by the
/// guest dynamic command source; this proxy replays the guest's vocabulary contributions onto the
/// host extension points and exports host-brokered capability proxies for the guest's declared
/// exports, so workflows and the subject router see guest ecosystems without loading guest code.</summary>
internal sealed class GuestPluginProxy(
    GuestModuleSession session,
    GuestPluginSnapshot descriptor) : IPlugin
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestPluginSnapshot _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (GuestPluginExportValidation.ValidatePluginSnapshot(_descriptor) is { } error)
            throw new InvalidOperationException(
                $"Guest plugin '{_descriptor.Id}' has invalid vocabulary, contract or export metadata: {error}");

        if (builder is PluginBuilder pluginBuilder && pluginBuilder.Host is { } host)
            _session.BindHost(host);

        foreach (var point in _descriptor.ContractPoints)
        {
            var contract = new ExtensionPointContract(
                new ExtensionPointId(point.Point),
                point.ContractId,
                point.Version,
                point.Digest);
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(contract, point.Operations),
                point.Policy);
        }
        foreach (var contribution in _descriptor.ContractContributions)
        {
            var pointId = new ExtensionPointId(contribution.Point);
            var sourcePlugin = _descriptor.Id;
            var contributionKey = contribution.Key;
            ExtensionOperationHandler handler = (operation, request, ct) =>
                _session.InvokeExtensionOperationAsync(
                    sourcePlugin,
                    pointId,
                    contributionKey,
                    operation,
                    request,
                    ct);
            builder.Contribute(
                pointId,
                new ExtensionContractContribution(contribution.Descriptor, handler),
                new ContributionMeta(contribution.Priority, contribution.Description)
                {
                    Id = contributionKey,
                });
        }

        foreach (var contribution in _descriptor.SubjectKinds)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                GuestPluginExportValidation.ToSubjectKind(contribution));
        }
        foreach (var contribution in _descriptor.Sources)
        {
            // Source consent also authorizes redirects; a planner cannot widen signed grants.
            if (_descriptor.Exports.Contains(GuestPluginExportNames.Reconcilable)
                && !_session.IsGrantedSource(contribution))
                continue;
            builder.Contribute(
                VocabularyPoints.Sources,
                GuestPluginExportValidation.ToSource(contribution));
        }

        foreach (var export in _descriptor.Exports)
        {
            switch (export)
            {
                case GuestPluginExportNames.StorageBoundary:
                    builder.Export<IStorageBoundaryProvider>(
                        _ => new GuestStorageBoundaryProviderProxy(_session, _descriptor.Id));
                    break;
                case GuestPluginExportNames.Reconcilable:
                    builder.Export<IReconcilable>(
                        _ => new GuestReconciliationProxy(_session, _descriptor.Id));
                    break;
                case GuestPluginExportNames.Launchable:
                    builder.Export<ILaunchable>(
                        _ => new GuestLaunchableProxy(_session, _descriptor.Id));
                    break;
                case GuestPluginExportNames.Snapshotable:
                    builder.Export<ISnapshotable>(
                        _ => new GuestSnapshotableProxy(_session, _descriptor.Id));
                    break;
                case GuestPluginExportNames.Presentable:
                    builder.Export<IPresentable>(
                        _ => new GuestPresentableProxy(_session, _descriptor.Id));
                    break;
                default:
                    throw new InvalidOperationException(
                        $"Guest plugin '{_descriptor.Id}' declares an unknown export token.");
            }
        }
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Host proxy for a guest plugin's exported storage-boundary provider.</summary>
internal sealed class GuestStorageBoundaryProviderProxy(
    GuestModuleSession session,
    string pluginId) : IStorageBoundaryProvider
{
    public Task<StorageBoundaryDeclaration> DescribeAsync(EntityRef subject, CancellationToken ct) =>
        session.DescribeStorageBoundaryAsync(pluginId, subject, ct);
}

internal sealed class GuestReconciliationProxy(
    GuestModuleSession session,
    string pluginId) : IReconcilable
{
    public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct) =>
        session.PlanAsync(pluginId, subject, ct);
}

/// <summary>Host proxy for a guest plugin's exported launchable capability. Every call starts a
/// fresh confined worker; a start hands the guest only a one-shot opaque starter token.</summary>
internal sealed class GuestLaunchableProxy(
    GuestModuleSession session,
    string pluginId) : ILaunchable
{
    public Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct) =>
        session.DescribeLaunchableAsync(pluginId, subject, request, ct);

    public Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct) =>
        session.StartLaunchableAsync(pluginId, subject, request, approved, starter, ct);
}

/// <summary>Host proxy for a guest plugin's exported snapshot describer.</summary>
internal sealed class GuestSnapshotableProxy(
    GuestModuleSession session,
    string pluginId) : ISnapshotable
{
    public Task<SnapshotPlan> DescribeAsync(EntityRef subject, CancellationToken ct) =>
        session.DescribeSnapshotableAsync(pluginId, subject, ct);
}

/// <summary>Host proxy for a guest plugin's exported presentable settings describer.</summary>
internal sealed class GuestPresentableProxy(
    GuestModuleSession session,
    string pluginId) : IPresentable
{
    public Task<IReadOnlyList<SettingField>> DescribeAsync(
        EntityRef subject,
        CancellationToken ct) =>
        session.DescribePresentableAsync(pluginId, subject, ct);
}

/// <summary>Host game-status proxy backed by the latest host-owned snapshot from the guest
/// registration worker. Passive status reads never launch a worker; optional capability members
/// dispatch fresh confined workers per call.</summary>
internal class GuestGameStatusProxy(GuestGameCapabilityCore core) : IGameStatus, IGuestCapabilityProxy
{
    public string Id => Core.GameId;

    public string DisplayName => Core.DisplayName;

    public GuestGameCapabilityCore Core { get; } = core;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Core.InspectAsync(ct);
    }
}

/// <summary>Metadata and worker-call core shared by every capability proxy shape. Properties
/// come from the registration snapshot; interface methods start one fresh worker each.</summary>
internal sealed class GuestGameCapabilityCore
{
    private readonly GuestModuleSession _session;
    private readonly string _gameId;
    private readonly int? _providerIndex;
    private readonly GameStatus? _initialStatus;
    private ContentConflictKindMap? _conflictKindMap;
    private readonly SemaphoreSlim _inspection = new(1, 1);
    private int _targetRevision;
    private int _cachedRevision;

    internal GuestGameCapabilityCore(
        GuestModuleSession session,
        GuestGameSummary summary,
        int? providerIndex = null,
        GameStatus? initialStatus = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(summary);
        _gameId = summary.Id;
        _providerIndex = providerIndex;
        _initialStatus = initialStatus;
        DisplayName = summary.DisplayName;
        RequiresCurrentVersion = summary.RequiresCurrentVersion;
        ExternalStores = summary.ExternalStores is { Count: > 0 } stores
            ? [.. stores]
            : [];
        ContentEdit = summary.ContentEdit;
        ConflictKinds = summary.ConflictKinds;
    }

    internal string GameId => _gameId;

    internal string DisplayName { get; }

    internal bool RequiresCurrentVersion { get; }

    internal IReadOnlyList<string> ExternalStores { get; }

    internal ContentEditView? ContentEdit { get; }

    internal IReadOnlyList<ContentConflictAlias>? ConflictKinds { get; }

    internal ContentConflictKindMap ConflictKindMap
    {
        get
        {
            if (_conflictKindMap is not null)
                return _conflictKindMap;
            var aliases = ConflictKinds ?? throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest game summary has no conflict-kind metadata.");
            var pairs = new KeyValuePair<string, string>[aliases.Count];
            for (var index = 0; index < aliases.Count; index++)
            {
                pairs[index] = new KeyValuePair<string, string>(
                    aliases[index].GameCode,
                    aliases[index].Kind);
            }

            _conflictKindMap = new ContentConflictKindMap(pairs);
            return _conflictKindMap;
        }
    }

    // Provider entries are snapshots from ListAsync. Direct registrations instead live for
    // an entire generation; refresh their target list once after a successful mutation.
    internal Task<GameStatus> InspectAsync(CancellationToken ct)
    {
        if (_initialStatus is not null) return Task.FromResult(_initialStatus);
        return Volatile.Read(ref _cachedRevision) == Volatile.Read(ref _targetRevision)
            && _session.CachedStatus(_gameId) is { } cached
            ? Task.FromResult(cached)
            : RefreshAsync(ct);
    }

    private async Task<GameStatus> RefreshAsync(CancellationToken ct)
    {
        await _inspection.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var revision = Volatile.Read(ref _targetRevision);
            if (_cachedRevision == revision && _session.CachedStatus(_gameId) is { } cached) return cached;
            var status = await _session.InspectGameAsync(_gameId, ct).ConfigureAwait(false);
            Volatile.Write(ref _cachedRevision, revision);
            return status;
        }
        finally
        {
            _inspection.Release();
        }
    }

    internal Task<GameUpdateCheck> UpdateCheckAsync(string? instanceId, CancellationToken ct) =>
        InvokeAsync<GameUpdateCheck>(GuestCapabilityNames.Update, "check", ct, instanceId);

    internal Task<GameUpdateResult> UpdateApplyAsync(GameUpdateRequest request, CancellationToken ct) =>
        InvokeAsync<GameUpdateResult>(GuestCapabilityNames.Update, "apply", ct, request);

    internal Task<GameVerifyResult> VerifyAsync(string? instanceId, CancellationToken ct) =>
        InvokeAsync<GameVerifyResult>(GuestCapabilityNames.Verify, "verify", ct, instanceId);

    internal Task<GameVerifyResult> RepairAsync(GameRepairRequest request, CancellationToken ct) =>
        InvokeAsync<GameVerifyResult>(GuestCapabilityNames.Verify, "repair", ct, request);

    internal async Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct)
    {
        var sources = await InvokeAsync<IReadOnlyList<DiagnosticSource>>(
                GuestCapabilityNames.Diagnostics, "listSources", ct, instanceId)
            .ConfigureAwait(false);
        foreach (var source in sources ?? [])
        {
            if (source is null)
                throw new GuestModuleFailure("guest.invalid-result", "The guest diagnostic source is null.");
            _session.EnsureGrantedReadablePath(source.Path, directory: false, "diagnostic source");
            if (!string.IsNullOrWhiteSpace(source.Root))
            {
                _session.EnsureGrantedReadablePath(source.Root, directory: true, "diagnostic root");
                var fullRoot = Path.GetFullPath(source.Root);
                var fullPath = Path.GetFullPath(source.Path);
                if (!GuestModuleSession.IsContainedUnder(fullRoot, fullPath))
                {
                    throw new GuestModuleFailure(
                        "guest.invalid-result",
                        "The guest diagnostic source path is outside its declared root.");
                }
            }
        }
        return sources ?? [];
    }

    internal Task<DiagnosticReport> DiagnoseAsync(DiagnosticRequest request, CancellationToken ct) =>
        InvokeAsync<DiagnosticReport>(GuestCapabilityNames.Diagnostics, "diagnose", ct, request);

    internal async Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct)
    {
        var roots = await InvokeAsync<IReadOnlyList<CaptureRoot>>(
                GuestCapabilityNames.Capture, "listRoots", ct, request)
            .ConfigureAwait(false);
        foreach (var root in roots ?? [])
        {
            if (root is null)
                throw new GuestModuleFailure("guest.invalid-result", "The guest capture root is null.");
            _session.EnsureGrantedReadablePath(root.Path, directory: true, "capture root");
        }
        return roots ?? [];
    }

    internal Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct) =>
        InvokeAsync<IReadOnlyList<BackupSet>>(GuestCapabilityNames.Backup, "describe", ct);

    internal Task<BackupRestoreResult> RestoreBackupAsync(
        BackupRestoreContext context,
        CancellationToken ct) =>
        InvokeAsync<BackupRestoreResult>(GuestCapabilityNames.Backup, "restore", ct, context);

    internal Task<IReadOnlyList<SaveSet>> ListSavesAsync(CancellationToken ct) =>
        InvokeAsync<IReadOnlyList<SaveSet>>(GuestCapabilityNames.Save, "list", ct);

    internal Task<SaveSet?> GetSaveAsync(string instanceId, CancellationToken ct) =>
        InvokeOptionalAsync<SaveSet>(GuestCapabilityNames.Save, "get", ct, instanceId);

    internal Task<IReadOnlyList<ContentProfile>> ListContentProfilesAsync(CancellationToken ct) =>
        InvokeAsync<IReadOnlyList<ContentProfile>>(GuestCapabilityNames.Content, "listProfiles", ct);

    internal Task<IReadOnlyList<ContentPackage>> SearchContentAsync(
        ContentQuery query,
        CancellationToken ct) =>
        InvokeAsync<IReadOnlyList<ContentPackage>>(GuestCapabilityNames.Content, "search", ct, query);

    internal Task<ContentResolution> ResolveContentAsync(
        ContentPlanRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentResolution>(GuestCapabilityNames.Content, "resolve", ct, request);

    internal Task<ContentApplyResult> ApplyContentAsync(
        ContentApplyRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentApplyResult>(GuestCapabilityNames.ContentApply, "apply", ct, request);

    internal Task<ContentProfile> ContentSetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentProfile>(GuestCapabilityNames.ContentEdit, "setEnabled", ct, request);

    internal Task<ContentProfile> ContentReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentProfile>(GuestCapabilityNames.ContentEdit, "reorder", ct, request);

    internal Task<ContentProfile> ContentSortAsync(
        ContentSortRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentProfile>(GuestCapabilityNames.ContentEdit, "sort", ct, request);

    internal Task<ContentUpdateCheck> ContentUpdateCheckAsync(
        string? instanceId,
        CancellationToken ct) =>
        InvokeAsync<ContentUpdateCheck>(GuestCapabilityNames.ContentUpdate, "check", ct, instanceId);

    internal Task<ContentUpdateResult> ContentUpdateApplyAsync(
        ContentUpdateApplyRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentUpdateResult>(GuestCapabilityNames.ContentUpdate, "apply", ct, request);

    internal Task<ContentDeploymentState> DeploymentInspectAsync(
        string instanceId,
        bool deep,
        CancellationToken ct) =>
        InvokeAsync<ContentDeploymentState>(
            GuestCapabilityNames.ContentDeployment, "inspect", ct, instanceId, deep);

    internal Task<ContentDeploymentPlan> DeploymentPlanAsync(
        string instanceId,
        string method,
        CancellationToken ct) =>
        InvokeAsync<ContentDeploymentPlan>(
            GuestCapabilityNames.ContentDeployment, "plan", ct, instanceId, method);

    internal Task<ContentDeploymentResult> DeploymentApplyAsync(
        ContentDeploymentRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentDeploymentResult>(
            GuestCapabilityNames.ContentDeployment, "apply", ct, request);

    internal Task<ContentDeploymentRecovery> DeploymentRecoverAsync(
        string instanceId,
        CancellationToken ct) =>
        InvokeAsync<ContentDeploymentRecovery>(
            GuestCapabilityNames.ContentDeployment, "recover", ct, instanceId);

    internal Task<ContentDeploymentResult> DeploymentPurgeAsync(
        ContentDeploymentPurgeRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentDeploymentResult>(
            GuestCapabilityNames.ContentDeployment, "purge", ct, request);

    internal Task<ContentDeploymentIngestResult> DeploymentIngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentDeploymentIngestResult>(
            GuestCapabilityNames.ContentDeploymentIngest, "ingest", ct, request);

    internal Task<ContentArchiveInstallPlan> InstallerPlanAsync(
        string instanceId,
        string archivePath,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct) =>
        InvokeAsync<ContentArchiveInstallPlan>(
            GuestCapabilityNames.ContentInstaller,
            "plan",
            ct,
            instanceId,
            archivePath,
            mappings,
            choices);

    internal Task<ContentArchiveInstallResult> InstallerApplyAsync(
        ContentArchiveInstallRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentArchiveInstallResult>(
            GuestCapabilityNames.ContentInstaller, "apply", ct, request);

    internal Task<IReadOnlyList<ContentPackGeneration>> PackListGenerationsAsync(
        string? instanceId,
        CancellationToken ct) =>
        InvokeAsync<IReadOnlyList<ContentPackGeneration>>(
            GuestCapabilityNames.ContentPack, "listGenerations", ct, instanceId);

    internal Task<ContentPackCheck> PackCheckAsync(
        string? instanceId,
        string packId,
        CancellationToken ct) =>
        InvokeAsync<ContentPackCheck>(
            GuestCapabilityNames.ContentPack, "check", ct, instanceId, packId);

    internal Task<ContentPackResult> PackPinAsync(
        ContentPackPinRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentPackResult>(GuestCapabilityNames.ContentPack, "pin", ct, request);

    internal Task<ContentPackResult> PackApplyAsync(
        ContentPackApplyRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentPackResult>(GuestCapabilityNames.ContentPack, "apply", ct, request);

    internal Task<ContentPackResult> PackRollbackAsync(
        ContentPackRollbackRequest request,
        CancellationToken ct) =>
        InvokeAsync<ContentPackResult>(GuestCapabilityNames.ContentPack, "rollback", ct, request);

    internal Task<GameTarget> TargetSelectAsync(string targetId, CancellationToken ct) =>
        InvokeAsync<GameTarget>(GuestCapabilityNames.TargetSwitch, "select", ct, targetId);

    internal Task<GameTarget> TargetCreateAsync(
        GameTargetCreateRequest request,
        CancellationToken ct) =>
        InvokeAsync<GameTarget>(GuestCapabilityNames.TargetLifecycle, "create", ct, request);

    internal Task TargetDeleteAsync(string targetId, CancellationToken ct) =>
        InvokeVoidAsync(GuestCapabilityNames.TargetLifecycle, "delete", ct, targetId);

    internal Task<IReadOnlyList<GameVersionInfo>> ListGameVersionsAsync(
        string? instanceId,
        CancellationToken ct) =>
        InvokeAsync<IReadOnlyList<GameVersionInfo>>(
            GuestCapabilityNames.GameVersions, "list", ct, instanceId);

    private async Task<T> InvokeAsync<T>(
        string capability,
        string method,
        CancellationToken ct,
        params object?[] arguments)
        where T : class
    {
        var value = await InvokeRawAsync(capability, method, ct, arguments).ConfigureAwait(false);
        if (value is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest game capability '{capability}.{method}' returned no result.");
        }

        return DeserializeResult<T>(capability, method, value.Value);
    }

    private async Task<T?> InvokeOptionalAsync<T>(
        string capability,
        string method,
        CancellationToken ct,
        params object?[] arguments)
        where T : class
    {
        var value = await InvokeRawAsync(capability, method, ct, arguments).ConfigureAwait(false);
        if (value is null)
            return null;
        return DeserializeResult<T>(capability, method, value.Value);
    }

    private async Task InvokeVoidAsync(
        string capability,
        string method,
        CancellationToken ct,
        params object?[] arguments)
    {
        _ = await InvokeRawAsync(capability, method, ct, arguments).ConfigureAwait(false);
    }

    private async Task<JsonElement?> InvokeRawAsync(
        string capability,
        string method,
        CancellationToken ct,
        params object?[] arguments)
    {
        var elements = new JsonElement[arguments.Length];
        for (var index = 0; index < arguments.Length; index++)
        {
            elements[index] = JsonSerializer.SerializeToElement(
                arguments[index],
                arguments[index]?.GetType() ?? typeof(object),
                GuestModuleSession.JsonOptions);
        }

        var reply = await _session.InvokeGameCapabilityAsync(
                _gameId,
                capability,
                method,
                elements,
                ct,
                _providerIndex)
            .ConfigureAwait(false);
        if (!reply.Ok)
            throw MapFailure(reply, capability);
        if (_providerIndex is null && (capability is GuestCapabilityNames.TargetLifecycle or GuestCapabilityNames.TargetSwitch
            || capability == GuestCapabilityNames.ContentDeployment && method is "apply" or "purge" or "recover"
            || capability == GuestCapabilityNames.ContentDeploymentIngest
            || capability is GuestCapabilityNames.ContentEdit or GuestCapabilityNames.ContentApply))
            Interlocked.Increment(ref _targetRevision);
        if (reply.Value is not { } value || value.ValueKind == JsonValueKind.Null)
            return null;
        return value;
    }

    private static T DeserializeResult<T>(
        string capability,
        string method,
        JsonElement value)
        where T : class
    {
        try
        {
            return value.Deserialize<T>(GuestModuleSession.JsonOptions)
                ?? throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest game capability '{capability}.{method}' returned an empty result.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest game capability '{capability}.{method}' result is invalid: {exception.Message}");
        }
    }

    private static Exception MapFailure(GuestHostCallReply reply, string capability)
    {
        var code = string.IsNullOrWhiteSpace(reply.ErrorCode)
            ? "game.capability-failed"
            : reply.ErrorCode;
        var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
            ? "The guest game capability failed."
            : reply.ErrorMessage;
        if (code.StartsWith("game-update.", StringComparison.Ordinal)
            && capability is GuestCapabilityNames.Update
                or GuestCapabilityNames.Verify
                or GuestCapabilityNames.GameVersions)
        {
            return new GameUpdateException(code, message);
        }
        if (string.Equals(capability, GuestCapabilityNames.Diagnostics, StringComparison.Ordinal)
            && code.StartsWith("diagnostics.", StringComparison.Ordinal))
        {
            return new DiagnosticException(code, message);
        }
        if (string.Equals(capability, GuestCapabilityNames.Capture, StringComparison.Ordinal)
            && code.StartsWith("captures.", StringComparison.Ordinal))
        {
            return new CaptureException(code, message);
        }
        if (code.StartsWith("content.", StringComparison.Ordinal))
            return new ContentCapabilityException(code, message);
        if (code.StartsWith("updates.", StringComparison.Ordinal))
            return new ContentUpdateException(code, message);
        if (code.StartsWith("pack.", StringComparison.Ordinal))
            return new ContentPackException(code, message);
        if (code.StartsWith("save.", StringComparison.Ordinal))
            return new SaveException(code, message);
        if (code.StartsWith("target.", StringComparison.Ordinal))
            return new GameTargetException(code, message);
        return new GuestModuleFailure(code, message);
    }
}

/// <summary>Shared accessor used by the host-only default capability implementations.</summary>
internal interface IGuestCapabilityProxy
{
    GuestGameCapabilityCore Core { get; }
}

internal interface IGuestUpdateProxy : IGameUpdate, IGuestCapabilityProxy
{
    string IGameUpdate.GameId => Core.GameId;

    bool IGameUpdate.RequiresCurrentVersion => Core.RequiresCurrentVersion;

    Task<GameUpdateCheck> IGameUpdate.CheckAsync(string? instanceId, CancellationToken ct) =>
        Core.UpdateCheckAsync(instanceId, ct);

    Task<GameUpdateResult> IGameUpdate.ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.UpdateApplyAsync(request, ct);
    }
}

internal interface IGuestVerifyProxy : IGameVerify, IGuestCapabilityProxy
{
    string IGameVerify.GameId => Core.GameId;

    Task<GameVerifyResult> IGameVerify.VerifyAsync(string? instanceId, CancellationToken ct) =>
        Core.VerifyAsync(instanceId, ct);

    Task<GameVerifyResult> IGameVerify.RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.RepairAsync(request, ct);
    }
}

internal interface IGuestDiagnosticsProxy : IDiagnostics, IGuestCapabilityProxy
{
    string IDiagnostics.GameId => Core.GameId;

    Task<IReadOnlyList<DiagnosticSource>> IDiagnostics.ListSourcesAsync(
        string instanceId,
        CancellationToken ct) =>
        Core.ListSourcesAsync(instanceId, ct);

    Task<DiagnosticReport> IDiagnostics.DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct) =>
        Core.DiagnoseAsync(request, ct);
}

internal interface IGuestCaptureProxy : ICaptureSource, IGuestCapabilityProxy
{
    string ICaptureSource.GameId => Core.GameId;

    Task<IReadOnlyList<CaptureRoot>> ICaptureSource.ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct) =>
        Core.ListRootsAsync(request, ct);
}

internal interface IGuestExternalStoreProxy : IExternalStoreGame, IGuestCapabilityProxy
{
    IReadOnlyList<string> IExternalStoreGame.ExternalStores => Core.ExternalStores;
}

internal interface IGuestBackupProxy : IBackupGame, IGuestCapabilityProxy
{
    string IBackupGame.GameId => Core.GameId;

    Task<IReadOnlyList<BackupSet>> IBackupGame.DescribeBackupAsync(CancellationToken ct) =>
        Core.DescribeBackupAsync(ct);

    Task<BackupRestoreResult> IBackupGame.RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct) =>
        Core.RestoreBackupAsync(context, ct);
}

internal interface IGuestSaveProxy : ISaveGame, IGuestCapabilityProxy
{
    string ISaveGame.GameId => Core.GameId;

    Task<IReadOnlyList<SaveSet>> ISaveGame.ListAsync(CancellationToken ct) =>
        Core.ListSavesAsync(ct);

    Task<SaveSet?> ISaveGame.GetAsync(string instanceId, CancellationToken ct) =>
        Core.GetSaveAsync(instanceId, ct);
}

internal interface IGuestContentProxy : IContentGame, IGuestCapabilityProxy
{
    string IContentGame.GameId => Core.GameId;

    Task<IReadOnlyList<ContentProfile>> IContentGame.ListProfilesAsync(CancellationToken ct) =>
        Core.ListContentProfilesAsync(ct);

    Task<IReadOnlyList<ContentPackage>> IContentGame.SearchAsync(
        ContentQuery query,
        CancellationToken ct) =>
        Core.SearchContentAsync(query, ct);

    Task<ContentResolution> IContentGame.ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct) =>
        Core.ResolveContentAsync(request, ct);
}

internal interface IGuestContentApplyProxy : IContentApply, IGuestCapabilityProxy
{
    string IContentApply.GameId => Core.GameId;

    Task<ContentApplyResult> IContentApply.ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.ApplyContentAsync(request, ct);
    }
}

internal interface IGuestContentEditProxy : IContentEdit, IGuestCapabilityProxy
{
    string IContentEdit.GameId => Core.GameId;

    ContentEditView IContentEdit.Edits =>
        Core.ContentEdit ?? throw new GuestModuleFailure(
            "guest.invalid-result",
            "The guest game summary has no content edit metadata.");

    Task<ContentProfile> IContentEdit.SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct) =>
        Core.ContentSetEnabledAsync(request, ct);

    Task<ContentProfile> IContentEdit.ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct) =>
        Core.ContentReorderAsync(request, ct);

    Task<ContentProfile> IContentEdit.SortAsync(
        ContentSortRequest request,
        CancellationToken ct) =>
        Core.ContentSortAsync(request, ct);
}

internal interface IGuestContentConflictProxy : IContentConflictKindSource, IGuestCapabilityProxy
{
    ContentConflictKindMap IContentConflictKindSource.ConflictKindMap => Core.ConflictKindMap;
}

internal interface IGuestContentUpdateProxy : IContentUpdate, IGuestCapabilityProxy
{
    string IContentUpdate.GameId => Core.GameId;

    Task<ContentUpdateCheck> IContentUpdate.CheckAsync(
        string? instanceId,
        CancellationToken ct) =>
        Core.ContentUpdateCheckAsync(instanceId, ct);

    Task<ContentUpdateResult> IContentUpdate.ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.ContentUpdateApplyAsync(request, ct);
    }
}

internal interface IGuestContentDeploymentProxy : IContentDeployment, IGuestCapabilityProxy
{
    string IContentDeployment.GameId => Core.GameId;

    Task<ContentDeploymentState> IContentDeployment.InspectAsync(
        string instanceId,
        bool deep,
        CancellationToken ct) =>
        Core.DeploymentInspectAsync(instanceId, deep, ct);

    Task<ContentDeploymentPlan> IContentDeployment.PlanAsync(
        string instanceId,
        string method,
        CancellationToken ct) =>
        Core.DeploymentPlanAsync(instanceId, method, ct);

    Task<ContentDeploymentResult> IContentDeployment.ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.DeploymentApplyAsync(request, ct);
    }

    Task<ContentDeploymentRecovery> IContentDeployment.RecoverAsync(
        string instanceId,
        CancellationToken ct) =>
        Core.DeploymentRecoverAsync(instanceId, ct);

    Task<ContentDeploymentResult> IContentDeployment.PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.DeploymentPurgeAsync(request, ct);
    }
}

internal interface IGuestContentDeploymentIngestProxy : IContentDeploymentIngest, IGuestCapabilityProxy
{
    string IContentDeploymentIngest.GameId => Core.GameId;

    Task<ContentDeploymentIngestResult> IContentDeploymentIngest.IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct) =>
        Core.DeploymentIngestAsync(request, ct);
}

internal interface IGuestContentInstallerProxy : IContentInstaller, IGuestCapabilityProxy
{
    string IContentInstaller.GameId => Core.GameId;

    Task<ContentArchiveInstallPlan> IContentInstaller.PlanAsync(
        string instanceId,
        string archivePath,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct) =>
        Core.InstallerPlanAsync(instanceId, archivePath, mappings, choices, ct);

    Task<ContentArchiveInstallResult> IContentInstaller.ApplyAsync(
        ContentArchiveInstallRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.InstallerApplyAsync(request, ct);
    }
}

internal interface IGuestContentPackProxy : IContentPackLifecycle, IGuestCapabilityProxy
{
    string IContentPackLifecycle.GameId => Core.GameId;

    Task<IReadOnlyList<ContentPackGeneration>> IContentPackLifecycle.ListGenerationsAsync(
        string? instanceId,
        CancellationToken ct) =>
        Core.PackListGenerationsAsync(instanceId, ct);

    Task<ContentPackCheck> IContentPackLifecycle.CheckAsync(
        string? instanceId,
        string packId,
        CancellationToken ct) =>
        Core.PackCheckAsync(instanceId, packId, ct);

    Task<ContentPackResult> IContentPackLifecycle.PinAsync(
        ContentPackPinRequest request,
        CancellationToken ct) =>
        Core.PackPinAsync(request, ct);

    Task<ContentPackResult> IContentPackLifecycle.ApplyAsync(
        ContentPackApplyRequest request,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.PackApplyAsync(request, ct);
    }

    Task<ContentPackResult> IContentPackLifecycle.RollbackAsync(
        ContentPackRollbackRequest request,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.PackRollbackAsync(request, ct);
    }
}

internal interface IGuestTargetSwitchProxy : IGameTargetSwitch, IGuestCapabilityProxy
{
    Task<GameTarget> IGameTargetSwitch.SelectTargetAsync(string targetId, CancellationToken ct) =>
        Core.TargetSelectAsync(targetId, ct);
}

internal interface IGuestTargetLifecycleProxy : IGameTargetLifecycle, IGuestCapabilityProxy
{
    Task<GameTarget> IGameTargetLifecycle.CreateTargetAsync(
        GameTargetCreateRequest request,
        CancellationToken ct) =>
        Core.TargetCreateAsync(request, ct);

    Task IGameTargetLifecycle.DeleteTargetAsync(string targetId, CancellationToken ct) =>
        Core.TargetDeleteAsync(targetId, ct);
}

internal interface IGuestGameVersionsProxy : IGameVersions, IGuestCapabilityProxy
{
    string IGameVersions.GameId => Core.GameId;

    Task<IReadOnlyList<GameVersionInfo>> IGameVersions.ListAsync(
        string? instanceId,
        CancellationToken ct) =>
        Core.ListGameVersionsAsync(instanceId, ct);
}

internal sealed class GuestGameStatusProxyU(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy
{
}

internal sealed class GuestGameStatusProxyV(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy
{
}

internal sealed class GuestGameStatusProxyUV(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy
{
}

internal sealed class GuestGameStatusProxyD(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy
{
}

internal sealed class GuestGameStatusProxyUD(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestDiagnosticsProxy
{
}

internal sealed class GuestGameStatusProxyVD(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy
{
}

internal sealed class GuestGameStatusProxyUVD(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy, IGuestDiagnosticsProxy
{
}

internal sealed class GuestGameStatusProxyC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyUC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyVC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyUVC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyDC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyUDC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestDiagnosticsProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyVDC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyUVDC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestDiagnosticsProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyVE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUVE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyDE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUDE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestDiagnosticsProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyVDE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUVDE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestDiagnosticsProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyVCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUVCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyDCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestCaptureProxy,
      IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUDCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestDiagnosticsProxy,
      IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyVDCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy,
      IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUVDCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestDiagnosticsProxy, IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

/// <summary>Combination shape: verify, diagnostics, backup.</summary>
internal sealed class GuestGameStatusProxyVDB(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy, IGuestBackupProxy
{
}

/// <summary>Combination shape: diagnostics, capture, externalStore, backup, save, content,
/// contentApply, contentEdit, contentConflict, contentUpdate.</summary>
internal sealed class GuestGameStatusProxyDCEBSGAIKW(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestCaptureProxy,
      IGuestExternalStoreProxy, IGuestBackupProxy, IGuestSaveProxy, IGuestContentProxy,
      IGuestContentApplyProxy, IGuestContentEditProxy, IGuestContentConflictProxy,
      IGuestContentUpdateProxy
{
}

/// <summary>Combination shape: diagnostics, capture, backup, save, content, contentEdit,
/// contentConflict, targetSwitch, targetLifecycle.</summary>
internal sealed class GuestGameStatusProxyDCBSGIKXY(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestCaptureProxy,
      IGuestBackupProxy, IGuestSaveProxy, IGuestContentProxy, IGuestContentEditProxy,
      IGuestContentConflictProxy, IGuestTargetSwitchProxy, IGuestTargetLifecycleProxy
{
}

/// <summary>Combination shape: diagnostics, capture, externalStore, backup, save, content,
/// contentApply, contentEdit, contentConflict, contentUpdate, targetSwitch, targetLifecycle.</summary>
internal sealed class GuestGameStatusProxyDCEBSGAIKWXY(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestCaptureProxy,
      IGuestExternalStoreProxy, IGuestBackupProxy, IGuestSaveProxy, IGuestContentProxy,
      IGuestContentApplyProxy, IGuestContentEditProxy, IGuestContentConflictProxy,
      IGuestContentUpdateProxy, IGuestTargetSwitchProxy, IGuestTargetLifecycleProxy
{
}

/// <summary>Combination shape: diagnostics, capture, backup, save, content, contentApply,
/// contentEdit, contentConflict, contentUpdate, contentDeployment,
/// contentDeploymentIngest, contentInstaller, contentPack, targetSwitch, targetLifecycle,
/// gameVersions.</summary>
internal sealed class GuestGameStatusProxyDCBSGAIKWPQNLXYZ(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestCaptureProxy,
      IGuestBackupProxy, IGuestSaveProxy, IGuestContentProxy, IGuestContentApplyProxy,
      IGuestContentEditProxy, IGuestContentConflictProxy, IGuestContentUpdateProxy,
      IGuestContentDeploymentProxy, IGuestContentDeploymentIngestProxy,
      IGuestContentInstallerProxy, IGuestContentPackProxy, IGuestTargetSwitchProxy,
      IGuestTargetLifecycleProxy, IGuestGameVersionsProxy
{
}

/// <summary>Combination shape: update, verify, diagnostics, capture, externalStore, backup,
/// save, content, contentApply, contentEdit, contentConflict, contentUpdate,
/// contentDeployment, contentDeploymentIngest, targetSwitch, targetLifecycle, gameVersions.</summary>
internal sealed class GuestGameStatusProxyUVDCEBSGAIKWPQXYZ(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestDiagnosticsProxy, IGuestCaptureProxy, IGuestExternalStoreProxy,
      IGuestBackupProxy, IGuestSaveProxy, IGuestContentProxy, IGuestContentApplyProxy,
      IGuestContentEditProxy, IGuestContentConflictProxy, IGuestContentUpdateProxy,
      IGuestContentDeploymentProxy, IGuestContentDeploymentIngestProxy,
      IGuestTargetSwitchProxy, IGuestTargetLifecycleProxy, IGuestGameVersionsProxy
{
}

/// <summary>Combination shape: externalStore, backup, content, contentApply, contentConflict,
/// contentUpdate, contentDeployment, contentDeploymentIngest, targetSwitch, targetLifecycle.</summary>
internal sealed class GuestGameStatusProxyEBGAKWPQXY(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestExternalStoreProxy, IGuestBackupProxy,
      IGuestContentProxy, IGuestContentApplyProxy, IGuestContentConflictProxy,
      IGuestContentUpdateProxy, IGuestContentDeploymentProxy,
      IGuestContentDeploymentIngestProxy, IGuestTargetSwitchProxy, IGuestTargetLifecycleProxy
{
}

/// <summary>Combination shape: externalStore, backup, content, contentApply, contentEdit,
/// contentConflict, contentUpdate, contentDeployment, contentDeploymentIngest, targetSwitch,
/// targetLifecycle.</summary>
internal sealed class GuestGameStatusProxyEBGAIKWPQXY(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestExternalStoreProxy, IGuestBackupProxy,
      IGuestContentProxy, IGuestContentApplyProxy, IGuestContentEditProxy,
      IGuestContentConflictProxy, IGuestContentUpdateProxy, IGuestContentDeploymentProxy,
      IGuestContentDeploymentIngestProxy, IGuestTargetSwitchProxy, IGuestTargetLifecycleProxy
{
}

/// <summary>Combination shape: verify, diagnostics, capture, backup, content, contentApply,
/// contentEdit, contentConflict, contentUpdate.</summary>
internal sealed class GuestGameStatusProxyVDCBGAIKW(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy,
      IGuestCaptureProxy, IGuestBackupProxy, IGuestContentProxy, IGuestContentApplyProxy,
      IGuestContentEditProxy, IGuestContentConflictProxy, IGuestContentUpdateProxy
{
}

/// <summary>Combination shape: every capability token in canonical interface order.</summary>
internal sealed class GuestGameStatusProxyAll(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestDiagnosticsProxy, IGuestCaptureProxy, IGuestExternalStoreProxy,
      IGuestBackupProxy, IGuestSaveProxy, IGuestContentProxy, IGuestContentApplyProxy,
      IGuestContentEditProxy, IGuestContentConflictProxy, IGuestContentUpdateProxy,
      IGuestContentDeploymentProxy, IGuestContentDeploymentIngestProxy,
      IGuestContentInstallerProxy, IGuestContentPackProxy, IGuestTargetSwitchProxy,
      IGuestTargetLifecycleProxy, IGuestGameVersionsProxy
{
}

/// <summary>Creates the one host proxy shape that implements exactly the guest game's
/// registration-snapshot capabilities. Capability sets are matched by a canonical sorted-token
/// key; an undeclared or unrepresentable combination fails closed instead of advertising a
/// broader shape.</summary>
internal static class GuestGameStatusProxyFactory
{
    private static readonly string[] LegacyTokens =
    [
        GuestCapabilityNames.Update,
        GuestCapabilityNames.Verify,
        GuestCapabilityNames.Diagnostics,
        GuestCapabilityNames.Capture,
        GuestCapabilityNames.ExternalStore,
    ];

    private static readonly IReadOnlyDictionary<string, Func<GuestGameCapabilityCore, IGameStatus>> Shapes =
        BuildShapes();

    internal static IGameStatus Create(
        GuestModuleSession session,
        GuestGameSummary summary,
        int? providerIndex = null,
        GameStatus? initialStatus = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(summary);
        GuestModuleSession.ValidateSummary(summary);
        var capabilities = summary.Capabilities!;
        var key = CanonicalKey(capabilities);
        if (!Shapes.TryGetValue(key, out var create))
        {
            var ordered = capabilities.OrderBy(token => token, StringComparer.Ordinal);
            throw new GuestModuleFailure(
                "guest.capability-combination",
                $"Game '{summary.Id}' declares an unsupported capability combination "
                + $"({string.Join(", ", ordered)}); the host has no proxy shape for it.");
        }

        var core = new GuestGameCapabilityCore(session, summary, providerIndex, initialStatus);
        return create(core);
    }

    private static Dictionary<string, Func<GuestGameCapabilityCore, IGameStatus>> BuildShapes()
    {
        var shapes = new Dictionary<string, Func<GuestGameCapabilityCore, IGameStatus>>(
            StringComparer.Ordinal);

        // Every combination of the five original capability tokens keeps its exact shape.
        for (var mask = 0; mask < (1 << 5); mask++)
        {
            var captured = mask;
            var tokens = new List<string>(LegacyTokens.Length);
            for (var bit = 0; bit < LegacyTokens.Length; bit++)
            {
                if ((captured & (1 << bit)) != 0)
                    tokens.Add(LegacyTokens[bit]);
            }

            AddShape(shapes, tokens, core => CreateLegacyProxy(captured, core));
        }

        AddShape(
            shapes,
            [
                GuestCapabilityNames.Verify,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Backup,
            ],
            core => new GuestGameStatusProxyVDB(core));

        AddShape(
            shapes,
            [
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.ExternalStore,
                GuestCapabilityNames.Backup,
                GuestCapabilityNames.Save,
                GuestCapabilityNames.Content,
                GuestCapabilityNames.ContentApply,
                GuestCapabilityNames.ContentEdit,
                GuestCapabilityNames.ContentConflict,
                GuestCapabilityNames.ContentUpdate,
            ],
            core => new GuestGameStatusProxyDCEBSGAIKW(core));

        AddShape(
            shapes,
            [
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.Backup,
                GuestCapabilityNames.Save,
                GuestCapabilityNames.Content,
                GuestCapabilityNames.ContentEdit,
                GuestCapabilityNames.ContentConflict,
                GuestCapabilityNames.TargetSwitch,
                GuestCapabilityNames.TargetLifecycle,
            ],
            core => new GuestGameStatusProxyDCBSGIKXY(core));

        AddShape(
            shapes,
            [
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.ExternalStore,
                GuestCapabilityNames.Backup,
                GuestCapabilityNames.Save,
                GuestCapabilityNames.Content,
                GuestCapabilityNames.ContentApply,
                GuestCapabilityNames.ContentEdit,
                GuestCapabilityNames.ContentConflict,
                GuestCapabilityNames.ContentUpdate,
                GuestCapabilityNames.TargetSwitch,
                GuestCapabilityNames.TargetLifecycle,
            ],
            core => new GuestGameStatusProxyDCEBSGAIKWXY(core));

        AddShape(
            shapes,
            [
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.Backup,
                GuestCapabilityNames.Save,
                GuestCapabilityNames.Content,
                GuestCapabilityNames.ContentApply,
                GuestCapabilityNames.ContentEdit,
                GuestCapabilityNames.ContentConflict,
                GuestCapabilityNames.ContentUpdate,
                GuestCapabilityNames.ContentDeployment,
                GuestCapabilityNames.ContentDeploymentIngest,
                GuestCapabilityNames.ContentInstaller,
                GuestCapabilityNames.ContentPack,
                GuestCapabilityNames.TargetSwitch,
                GuestCapabilityNames.TargetLifecycle,
                GuestCapabilityNames.GameVersions,
            ],
            core => new GuestGameStatusProxyDCBSGAIKWPQNLXYZ(core));

        AddShape(
            shapes,
            [
                GuestCapabilityNames.Update,
                GuestCapabilityNames.Verify,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.ExternalStore,
                GuestCapabilityNames.Backup,
                GuestCapabilityNames.Save,
                GuestCapabilityNames.Content,
                GuestCapabilityNames.ContentApply,
                GuestCapabilityNames.ContentEdit,
                GuestCapabilityNames.ContentConflict,
                GuestCapabilityNames.ContentUpdate,
                GuestCapabilityNames.ContentDeployment,
                GuestCapabilityNames.ContentDeploymentIngest,
                GuestCapabilityNames.TargetSwitch,
                GuestCapabilityNames.TargetLifecycle,
                GuestCapabilityNames.GameVersions,
            ],
            core => new GuestGameStatusProxyUVDCEBSGAIKWPQXYZ(core));

        AddShape(
            shapes,
            [
                GuestCapabilityNames.ExternalStore,
                GuestCapabilityNames.Backup,
                GuestCapabilityNames.Content,
                GuestCapabilityNames.ContentApply,
                GuestCapabilityNames.ContentConflict,
                GuestCapabilityNames.ContentUpdate,
                GuestCapabilityNames.ContentDeployment,
                GuestCapabilityNames.ContentDeploymentIngest,
                GuestCapabilityNames.TargetSwitch,
                GuestCapabilityNames.TargetLifecycle,
            ],
            core => new GuestGameStatusProxyEBGAKWPQXY(core));

        AddShape(
            shapes,
            [
                GuestCapabilityNames.ExternalStore,
                GuestCapabilityNames.Backup,
                GuestCapabilityNames.Content,
                GuestCapabilityNames.ContentApply,
                GuestCapabilityNames.ContentEdit,
                GuestCapabilityNames.ContentConflict,
                GuestCapabilityNames.ContentUpdate,
                GuestCapabilityNames.ContentDeployment,
                GuestCapabilityNames.ContentDeploymentIngest,
                GuestCapabilityNames.TargetSwitch,
                GuestCapabilityNames.TargetLifecycle,
            ],
            core => new GuestGameStatusProxyEBGAIKWPQXY(core));

        AddShape(
            shapes,
            [
                GuestCapabilityNames.Verify,
                GuestCapabilityNames.Diagnostics,
                GuestCapabilityNames.Capture,
                GuestCapabilityNames.Backup,
                GuestCapabilityNames.Content,
                GuestCapabilityNames.ContentApply,
                GuestCapabilityNames.ContentEdit,
                GuestCapabilityNames.ContentConflict,
                GuestCapabilityNames.ContentUpdate,
            ],
            core => new GuestGameStatusProxyVDCBGAIKW(core));

        AddShape(
            shapes,
            GuestCapabilityNames.All,
            core => new GuestGameStatusProxyAll(core));

        return shapes;
    }

    private static void AddShape(
        Dictionary<string, Func<GuestGameCapabilityCore, IGameStatus>> shapes,
        IEnumerable<string> capabilities,
        Func<GuestGameCapabilityCore, IGameStatus> create)
    {
        var key = CanonicalKey(capabilities);
        if (!shapes.TryAdd(key, create))
        {
            throw new InvalidOperationException(
                $"Duplicate guest game capability combination shape '{key}'.");
        }
    }

    private static string CanonicalKey(IEnumerable<string> capabilities)
    {
        var tokens = capabilities.ToArray();
        Array.Sort(tokens, StringComparer.Ordinal);
        return string.Join(",", tokens);
    }

    private static IGameStatus CreateLegacyProxy(int mask, GuestGameCapabilityCore core) =>
        mask switch
        {
            0 => new GuestGameStatusProxy(core),
            1 => new GuestGameStatusProxyU(core),
            2 => new GuestGameStatusProxyV(core),
            3 => new GuestGameStatusProxyUV(core),
            4 => new GuestGameStatusProxyD(core),
            5 => new GuestGameStatusProxyUD(core),
            6 => new GuestGameStatusProxyVD(core),
            7 => new GuestGameStatusProxyUVD(core),
            8 => new GuestGameStatusProxyC(core),
            9 => new GuestGameStatusProxyUC(core),
            10 => new GuestGameStatusProxyVC(core),
            11 => new GuestGameStatusProxyUVC(core),
            12 => new GuestGameStatusProxyDC(core),
            13 => new GuestGameStatusProxyUDC(core),
            14 => new GuestGameStatusProxyVDC(core),
            15 => new GuestGameStatusProxyUVDC(core),
            16 => new GuestGameStatusProxyE(core),
            17 => new GuestGameStatusProxyUE(core),
            18 => new GuestGameStatusProxyVE(core),
            19 => new GuestGameStatusProxyUVE(core),
            20 => new GuestGameStatusProxyDE(core),
            21 => new GuestGameStatusProxyUDE(core),
            22 => new GuestGameStatusProxyVDE(core),
            23 => new GuestGameStatusProxyUVDE(core),
            24 => new GuestGameStatusProxyCE(core),
            25 => new GuestGameStatusProxyUCE(core),
            26 => new GuestGameStatusProxyVCE(core),
            27 => new GuestGameStatusProxyUVCE(core),
            28 => new GuestGameStatusProxyDCE(core),
            29 => new GuestGameStatusProxyUDCE(core),
            30 => new GuestGameStatusProxyVDCE(core),
            31 => new GuestGameStatusProxyUVDCE(core),
            _ => throw new GuestModuleFailure(
                "guest.capability-combination",
                $"The legacy capability mask '{mask}' has no proxy shape."),
        };
}

/// <summary>Dynamic command source for one guest module command-prefix group. It keeps the
/// guest's original declaration ids and routes so the CLI path and next-action references stay
/// the same as an in-process module, while every execution starts a fresh confined worker.</summary>
internal sealed class GuestDynamicCommandSource : IGuestDynamicCommandSource
{
    private readonly GuestModuleSession _session;
    private readonly string _moduleId;
    private readonly string _prefix;
    private readonly string _commandRoot;
    private readonly IReadOnlyList<CommandDeclaration> _declarations;
    private readonly Dictionary<string, (string PluginId, CommandDeclaration Declaration)> _byId;

    internal GuestDynamicCommandSource(
        GuestModuleSession session,
        string moduleId,
        string prefix,
        string commandRoot,
        IReadOnlyList<(string PluginId, CommandDeclaration Declaration)> commands)
    {
        _session = session;
        _moduleId = moduleId;
        _prefix = prefix;
        _commandRoot = commandRoot;
        _declarations = [.. commands.Select(command => command.Declaration)];
        _byId = new Dictionary<string, (string, CommandDeclaration)>(StringComparer.Ordinal);
        foreach (var command in commands)
            _byId[command.Declaration.Id.Value] = command;
        Id = $"{moduleId}.guest.{prefix}.{commandRoot}";
    }

    public string Id { get; }

    public string CommandRoot => _prefix;

    public string ModuleId => _moduleId;

    public string ModuleCommandRoot => _commandRoot;

    public ValueTask<IReadOnlyList<CommandDeclaration>> GetCommandsAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_declarations);
    }

    public async ValueTask<object?> ExecuteAsync(
        DynamicCommandInvocation invocation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        if (!_byId.TryGetValue(invocation.CommandId, out var command))
        {
            return ProductCommandResult.Refusal(
                "command.not-found",
                $"Guest command '{invocation.CommandId}' is not available in this generation.");
        }

        try
        {
            var values = JsonSerializer.SerializeToElement(
                invocation.Values,
                GuestModuleSession.JsonOptions);
            var consent = GuestDispatchConsent.Derive(command.Declaration, invocation.Values);
            var terminal = await _session.InvokeCommandAsync(
                    command.Declaration.Id.Value,
                    command.PluginId,
                    values,
                    invocation.RawTokens,
                    ct,
                    consent)
                .ConfigureAwait(false);
            return GuestCommandProjection.Project(terminal);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestModuleFailure exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ProductCommandResult.Refusal(
                "guest.failed",
                $"The sandboxed guest command failed: {exception.Message}");
        }
    }

    public ValueTask<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        DynamicCompletionRequest request,
        CancellationToken ct = default) =>
        ValueTask.FromResult<IReadOnlyList<CompletionCandidate>>([]);
}

/// <summary>Projects the guest command output JSON into the existing host result family so the
/// CLI terminal, machine envelope and next-action resolver consume it without knowing it came
/// from a worker.</summary>
internal static class GuestCommandProjection
{
    internal static object Project(string terminalEnvelope)
    {
        GuestHostCallReply reply;
        try
        {
            reply = GuestHostReplyCodec.Parse(terminalEnvelope);
        }
        catch (GuestHostProtocolException exception)
        {
            return ProductCommandResult.Refusal(
                "guest.invalid-result",
                $"The guest command result is invalid: {exception.Message}");
        }

        if (!reply.Ok)
        {
            return ProductCommandResult.Refusal(
                reply.ErrorCode ?? "guest.failed",
                reply.ErrorMessage ?? "The guest command failed.");
        }
        if (reply.Value is not { } value || value.ValueKind != JsonValueKind.Object)
        {
            return ProductCommandResult.Refusal(
                "guest.invalid-result",
                "The guest command returned no result object.");
        }

        GuestCommandOutputDto? output;
        try
        {
            output = value.Deserialize<GuestCommandOutputDto>(GuestModuleSession.JsonOptions);
        }
        catch (JsonException exception)
        {
            return ProductCommandResult.Refusal(
                "guest.invalid-result",
                $"The guest command output is invalid: {exception.Message}");
        }
        if (output is null)
        {
            return ProductCommandResult.Refusal(
                "guest.invalid-result",
                "The guest command output is empty.");
        }

        var fields = output.Fields ?? [];
        object? payload = null;
        if (output.Payload is { } payloadElement
            && payloadElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            payload = payloadElement.Clone();
        }
        var succeeded = output.Succeeded ?? true;
        return output.Kind switch
        {
            "none" => new ProductCommandResult(succeeded, fields, payload)
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            "richProductResult" => new RichProductResult(
                succeeded,
                fields,
                ParsePresentationView(output.Presentation),
                payload)
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            "fetchProductResult" => new FetchProductResult(
                succeeded,
                fields,
                ParseFetchView(output.Presentation),
                payload)
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            "productCommandResult" => new ProductCommandResult(succeeded, fields, payload)
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            "value" => new ProductCommandResult(succeeded, fields, payload ?? output.Value?.Clone())
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            _ => ProductCommandResult.Refusal(
                "guest.invalid-result",
                $"The guest command returned unknown result kind '{output.Kind}'."),
        };
    }

    private static PresentationView ParsePresentationView(JsonElement? presentation)
    {
        if (presentation is not { ValueKind: JsonValueKind.Object } envelope
            || !envelope.TryGetProperty("kind", out var kind)
            || kind.ValueKind != JsonValueKind.String
            || !string.Equals(kind.GetString(), "view", StringComparison.Ordinal)
            || !envelope.TryGetProperty("view", out var view)
            || view.ValueKind != JsonValueKind.Object
            || !view.TryGetProperty("sections", out var sections)
            || sections.ValueKind != JsonValueKind.Array)
        {
            return new PresentationView([]);
        }

        var parsed = new List<PresentationSection>();
        foreach (var section in sections.EnumerateArray())
        {
            if (section.ValueKind != JsonValueKind.Object)
                continue;
            var sectionKind = section.TryGetProperty("kind", out var kindElement)
                && kindElement.ValueKind == JsonValueKind.String
                ? kindElement.GetString()
                : null;
            var title = section.TryGetProperty("title", out var titleElement)
                && titleElement.ValueKind == JsonValueKind.String
                ? titleElement.GetString()
                : null;
            PresentationSection? built = sectionKind switch
            {
                "fields" => new FieldsSection(ReadFields(section, "fields")) { Title = title },
                "table" => new TableSection(
                    ReadStrings(section, "tableColumns"),
                    ReadRows(section, "tableRows")) { Title = title },
                "cards" => new CardsSection(ReadCards(section)) { Title = title },
                _ => null,
            };
            if (built is not null)
                parsed.Add(built);
        }
        return new PresentationView(parsed);
    }

    private static FetchView ParseFetchView(JsonElement? presentation)
    {
        if (presentation is not { ValueKind: JsonValueKind.Object } envelope
            || !envelope.TryGetProperty("kind", out var kind)
            || kind.ValueKind != JsonValueKind.String
            || !string.Equals(kind.GetString(), "fetch", StringComparison.Ordinal)
            || !envelope.TryGetProperty("view", out var view))
        {
            throw new JsonException("The guest fetch presentation is malformed.");
        }
        return view.Deserialize<FetchView>(GuestModuleSession.JsonOptions)
            ?? throw new JsonException("The guest fetch presentation is empty.");
    }

    private static IReadOnlyList<PresentedField> ReadFields(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var fields) || fields.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<PresentedField>();
        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object)
                continue;
            var label = field.TryGetProperty("label", out var labelElement)
                && labelElement.ValueKind == JsonValueKind.String
                ? labelElement.GetString() ?? string.Empty
                : string.Empty;
            var value = field.TryGetProperty("value", out var valueElement)
                ? ReadPresentedValue(valueElement)
                : new PresentedValue(null);
            result.Add(new PresentedField(label, value));
        }
        return result;
    }

    private static IReadOnlyList<PresentedCard> ReadCards(JsonElement parent)
    {
        if (!parent.TryGetProperty("cards", out var cards) || cards.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<PresentedCard>();
        foreach (var card in cards.EnumerateArray())
        {
            if (card.ValueKind != JsonValueKind.Object)
                continue;
            var title = card.TryGetProperty("title", out var titleElement)
                && titleElement.ValueKind == JsonValueKind.String
                ? titleElement.GetString() ?? string.Empty
                : string.Empty;
            var titleEmphasis = card.TryGetProperty("titleEmphasis", out var emphasisElement)
                ? ReadEmphasis(emphasisElement)
                : Emphasis.Neutral;
            var image = card.TryGetProperty("image", out var imageElement)
                ? ReadImage(imageElement)
                : null;
            result.Add(new PresentedCard(title, image, ReadFields(card, "fields"))
            {
                TitleEmphasis = titleEmphasis,
            });
        }
        return result;
    }

    private static IReadOnlyList<IReadOnlyList<PresentedValue>> ReadRows(
        JsonElement parent,
        string name)
    {
        if (!parent.TryGetProperty(name, out var rows) || rows.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<IReadOnlyList<PresentedValue>>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array)
                continue;
            result.Add([.. row.EnumerateArray().Select(ReadPresentedValue)]);
        }
        return result;
    }

    private static PresentedValue ReadPresentedValue(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return new PresentedValue(null);
        var text = element.TryGetProperty("text", out var textElement)
            && textElement.ValueKind == JsonValueKind.String
            ? textElement.GetString()
            : null;
        var emphasis = element.TryGetProperty("emphasis", out var emphasisElement)
            ? ReadEmphasis(emphasisElement)
            : Emphasis.Neutral;
        var image = element.TryGetProperty("image", out var imageElement)
            ? ReadImage(imageElement)
            : null;
        return new PresentedValue(text, emphasis) { Image = image };
    }

    private static Emphasis ReadEmphasis(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String
            && Enum.TryParse<Emphasis>(element.GetString(), ignoreCase: true, out var emphasis))
        {
            return emphasis;
        }
        return Emphasis.Neutral;
    }

    private static ImageRef? ReadImage(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        try
        {
            return element.Deserialize<ImageRef>(GuestModuleSession.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> ReadStrings(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var values) || values.ValueKind != JsonValueKind.Array)
            return [];
        return
        [
            .. values.EnumerateArray()
                .Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString() ?? string.Empty),
        ];
    }

    private sealed record GuestCommandOutputDto(
        string CommandId,
        string PluginId,
        string Kind,
        bool? Succeeded,
        int? SchemaVersion,
        IReadOnlyList<ResultField>? Fields,
        ProductError? Error,
        JsonElement? Payload,
        JsonElement? Presentation,
        JsonElement? Value);
}
