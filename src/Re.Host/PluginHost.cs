using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Host;

/// <summary>The extension-point broker: registers plugins, resolves contributions against
/// per-point policy and trust, and activates plugins. Re.Host is internal to the platform —
/// plugins never reference it.</summary>
public sealed partial class PluginHost : IExtensionContractRuntime
{
    private readonly ComponentStore _store;
    private readonly IEvents _events;
    private readonly IJobs _jobs;
    private readonly ISecretVault _secrets;
    private readonly IConflictDemand? _conflictDemand;
    private readonly ILogger _logger;
    private readonly IPrompt _prompt;
    private readonly IExtensionContractRuntime? _contractRuntime;
    private readonly List<RegisteredPlugin> _plugins = new();
    private readonly Dictionary<PluginId, RegisteredPlugin> _pluginsById = new();
    private readonly Dictionary<ExtensionPointId, ExtensionPointState> _extensionPoints = new();
    private readonly Dictionary<PluginId, List<ContributionStatus>> _diagnostics = new();

    // User-granted permissions per plugin. Absent means denied — nothing is granted
    // implicitly.
    private readonly Dictionary<PluginId, HashSet<PermissionId>> _granted = new();
    private readonly Dictionary<Type, List<ExportEntry>> _exports = new();
    private readonly Dictionary<IPluginAttachment, AttachmentState> _attachments =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PluginId> _enabled = new();
    private readonly CommandDispatcher _dispatcher;

    // Consecutive activation failures per plugin. Failed stays retryable; Quarantined stops
    // retrying and only a person undoes it.
    private readonly Dictionary<PluginId, int> _activationFailures = new();
    private readonly HashSet<ExtensionPointId> _dirtyPoints = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private bool _configured;
    private int _order;

    private long _contributionSequence;

    internal IStore Store => _store;
    internal bool IsComponentRegistered(string id) => _store.IsRegistered(id);
    internal IEvents Events => _events;
    internal IJobs Jobs => _jobs;
    internal ISecretVault Secrets => _secrets;
    internal IPrompt Prompt => _prompt;

    /// <summary>The shared platform event bus, exposed for host-side publishing and test
    /// observation; plugins use <see cref="IActivationContext.Events"/> so subscriptions die on
    /// deactivation.</summary>
    public IEvents SharedEvents => _events;

    /// <summary>Creates a broker over externally-provided platform services, wrapping the store
    /// in the version-checking <see cref="ComponentStore"/>. A null <c>conflictDemand</c> degrades
    /// <see cref="OnConflict.AskUser"/> to <see cref="OnConflict.Fail"/> so a headless run never
    /// blocks on a question. A null <c>prompt</c> installs the rejecting headless fallback.</summary>
    public PluginHost(
        IStore store, IEvents events, IJobs jobs, ISecretVault secrets,
        IConflictDemand? conflictDemand = null, ILogger? logger = null, IPrompt? prompt = null,
        IExtensionContractRuntime? extensionContracts = null)
    {
        _store = new ComponentStore(store);
        _events = events;
        _jobs = jobs;
        _secrets = secrets;
        _conflictDemand = conflictDemand;
        _logger = logger ?? NullLogger.Instance;
        _prompt = prompt ?? UnavailablePrompt.Instance;
        _contractRuntime = extensionContracts;
        _dispatcher = new CommandDispatcher(this);
    }

    /// <summary>Registers a plugin under an explicit caller-provided identity and trust tier; the
    /// id is the source of store keys, secret scope and permissions, never derived. A loader passes
    /// the module origin so diagnostics and point ownership name the manifest, not the assembly.</summary>
    public void AddPlugin(
        PluginId id, IPlugin plugin, TrustLevel trust, ModuleOrigin? origin = null)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentException.ThrowIfNullOrWhiteSpace(id.Value);
        if (!ExtensionContractValidation.IsValidPluginId(id))
        {
            throw new ArgumentException(
                $"Plugin id '{id.Value}' is not a bounded stable plugin id.", nameof(id));
        }
        var registered = new RegisteredPlugin
        {
            Plugin = plugin,
            Id = id,
            Version = plugin.GetType().Assembly.GetName().Version?.ToString() ?? "0.0.0",
            Trust = trust,
            Origin = origin,
            State = PluginState.Discovered,
            Builder = new PluginBuilder(id),
            Events = new PluginEvents(this, id),
        };
        if (!_pluginsById.TryAdd(id, registered))
        {
            throw new InvalidOperationException(
                $"Plugin '{id.Value}' is already registered; plugin ids are unique.");
        }
        _plugins.Add(registered);
        _diagnostics[id] = new List<ContributionStatus>();
    }

    /// <summary>Build + activate every registered plugin; delegates to <see cref="ApplyAsync"/>,
    /// hence idempotent.</summary>
    public Task BuildAsync(CancellationToken ct = default) => ApplyAsync(
        _plugins.Select(p => p.Id).ToList(), ct);

    /// <summary>Idempotent reconciliation to a desired set of enabled plugin ids — the runtime
    /// enable/disable seam (hot-reload without ALC unloading). Serialized so overlapping callers
    /// cannot activate the same plugin twice.</summary>
    public async Task ApplyAsync(IReadOnlyCollection<PluginId> desired, CancellationToken ct = default)
    {
        await _applyGate.WaitAsync(ct);
        try
        {
            await ApplyCoreAsync(desired, ct);
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private async Task ApplyCoreAsync(
        IReadOnlyCollection<PluginId> desired,
        CancellationToken ct)
    {
        await EnsureResolvedAsync(ct);

        var desiredSet = desired.ToHashSet();

        // Disabling a provider must disable the plugins whose required imports lose their only
        // live source. The registry contributions a module made during Register are not owned by a
        // plugin and remain restart-scoped; this cascade covers the broker surface.
        var toDisable = _enabled
            .Where(id => !desiredSet.Contains(id))
            .ToHashSet();
        var cascaded = new HashSet<PluginId>();
        bool cascadedDependency;
        do
        {
            cascadedDependency = false;
            foreach (var plugin in _plugins.Where(
                plugin => _enabled.Contains(plugin.Id) && !toDisable.Contains(plugin.Id)))
            {
                if (!HasRequiredImportsOutside(plugin, toDisable, desiredSet))
                {
                    toDisable.Add(plugin.Id);
                    cascaded.Add(plugin.Id);
                    cascadedDependency = true;
                }
            }
        }
        while (cascadedDependency);

        var active = _plugins.Where(plugin => _enabled.Contains(plugin.Id)).ToList();
        var (deactivationOrder, deactivationCycles) = RequiredImportOrder(active);
        deactivationOrder.AddRange(deactivationCycles);
        foreach (var plugin in deactivationOrder.AsEnumerable().Reverse()
                     .Where(plugin => toDisable.Contains(plugin.Id)))
            await DeactivatePluginAsync(plugin, ct);

        var toActivate = _plugins.Where(
            plugin => desiredSet.Contains(plugin.Id)
                && !_enabled.Contains(plugin.Id)
                && !cascaded.Contains(plugin.Id)
                && plugin.State != PluginState.Failed
                && plugin.State != PluginState.Quarantined).ToList();
        var liveFailure = false;
        var (activationOrder, activationCycles) = RequiredImportOrder(toActivate);
        foreach (var plugin in activationCycles)
        {
            FailLiveImport(
                plugin,
                $"required import cycle reaches '{plugin.Id.Value}'",
                "import-cycle");
            liveFailure = true;
        }
        foreach (var plugin in activationOrder)
        {
            if (!HasRequiredImportsLive(plugin, out var missing))
            {
                FailLiveImport(
                    plugin,
                    $"required import of {missing!.FullName} is unavailable at activation",
                    "import-unavailable");
                liveFailure = true;
                continue;
            }

            await ActivatePluginAsync(plugin, ct);
        }

        // A provider may have failed activation after an importer was already active. Re-check
        // every enabled plugin against the live exports and retire any importer left without its
        // only required source.
        foreach (var plugin in _plugins.Where(plugin => _enabled.Contains(plugin.Id)).ToList())
        {
            if (HasRequiredImportsLive(plugin, out var missing))
                continue;
            FailLiveImport(
                plugin,
                $"required import of {missing!.FullName} is unavailable after reconciliation",
                "import-unavailable");
            liveFailure = true;
        }

        if (liveFailure)
            await ReconcilePointsAsync(ct, all: true);
    }

    /// <summary>Topological order over required import providers among <paramref name="plugins"/>,
    /// preserving registration order for ties. Nodes left in a cycle are returned separately.</summary>
    private (List<RegisteredPlugin> Ordered, List<RegisteredPlugin> Cycles) RequiredImportOrder(
        IReadOnlyList<RegisteredPlugin> plugins)
    {
        if (plugins.Count == 0)
            return ([], []);
        if (plugins.Count == 1)
            return ([plugins[0]], []);

        var orderIndex = new Dictionary<PluginId, int>(_plugins.Count);
        for (var index = 0; index < _plugins.Count; index++)
            orderIndex[_plugins[index].Id] = index;

        var nodes = new Dictionary<PluginId, RegisteredPlugin>(plugins.Count);
        foreach (var plugin in plugins)
            nodes.TryAdd(plugin.Id, plugin);

        var dependencies = new Dictionary<PluginId, HashSet<PluginId>>(nodes.Count);
        var dependents = new Dictionary<PluginId, List<PluginId>>(nodes.Count);
        foreach (var id in nodes.Keys)
        {
            dependencies[id] = new HashSet<PluginId>();
            dependents[id] = [];
        }

        var providersByType = new Dictionary<Type, List<PluginId>>();
        foreach (var provider in nodes.Values)
        {
            foreach (var export in provider.Builder.Exports)
            {
                if (!providersByType.TryGetValue(export.Type, out var providers))
                    providersByType[export.Type] = providers = [];
                if (!providers.Contains(provider.Id))
                    providers.Add(provider.Id);
            }
        }

        foreach (var plugin in nodes.Values)
        {
            foreach (var import in plugin.Builder.Imports)
            {
                if (import.Policy != ImportPolicy.Required
                    || !providersByType.TryGetValue(import.ServiceType, out var providers))
                {
                    continue;
                }

                foreach (var providerId in providers)
                {
                    if (providerId == plugin.Id)
                        continue;
                    if (dependencies[plugin.Id].Add(providerId))
                        dependents[providerId].Add(plugin.Id);
                }
            }
        }

        var ready = new List<RegisteredPlugin>();
        foreach (var plugin in nodes.Values)
        {
            if (dependencies[plugin.Id].Count == 0)
                ready.Add(plugin);
        }
        ready.Sort((left, right) => orderIndex[left.Id].CompareTo(orderIndex[right.Id]));
        var ordered = new List<RegisteredPlugin>(nodes.Count);
        var orderedIds = new HashSet<PluginId>();
        while (ready.Count > 0)
        {
            var plugin = ready[0];
            ready.RemoveAt(0);
            ordered.Add(plugin);
            orderedIds.Add(plugin.Id);

            foreach (var dependent in dependents[plugin.Id])
            {
                dependencies[dependent].Remove(plugin.Id);
                if (dependencies[dependent].Count == 0)
                {
                    ready.Add(nodes[dependent]);
                    ready.Sort((left, right) => orderIndex[left.Id].CompareTo(orderIndex[right.Id]));
                }
            }
        }

        var cycles = new List<RegisteredPlugin>();
        foreach (var plugin in nodes.Values)
        {
            if (!orderedIds.Contains(plugin.Id))
                cycles.Add(plugin);
        }
        cycles.Sort((left, right) => orderIndex[left.Id].CompareTo(orderIndex[right.Id]));
        return (ordered, cycles);
    }

    private bool HasRequiredImportsLive(RegisteredPlugin plugin, out Type? missing)
    {
        if (plugin.Container is null)
        {
            missing = null;
            return true;
        }

        foreach (var import in plugin.Builder.Imports
                     .Where(import => import.Policy == ImportPolicy.Required))
        {
            if (ResolveService(import.ServiceType, plugin.Container) is null)
            {
                missing = import.ServiceType;
                return false;
            }
        }

        missing = null;
        return true;
    }

    private bool HasRequiredImportsOutside(
        RegisteredPlugin plugin,
        IReadOnlySet<PluginId> disabled,
        IReadOnlySet<PluginId> desired)
    {
        if (plugin.Container is null)
            return true;

        foreach (var import in plugin.Builder.Imports
                     .Where(import => import.Policy == ImportPolicy.Required))
        {
            if (plugin.Container.GetService(import.ServiceType) is not null)
                continue;

            var available = _exports.TryGetValue(import.ServiceType, out var entries)
                && entries.Any(entry =>
                    !disabled.Contains(entry.Source)
                    && (IsActivationLive(RequirePlugin(entry.Source))
                        || desired.Contains(entry.Source)));
            if (!available)
                return false;
        }

        return true;
    }

    private void FailLiveImport(RegisteredPlugin plugin, string reason, string reasonCode)
    {
        plugin.State = PluginState.Failed;
        _enabled.Remove(plugin.Id);
        _diagnostics[plugin.Id].Add(Status(
            plugin.Id,
            new ExtensionPointId("re.import"),
            ContributionVerdict.Misconfigured,
            reason,
            reasonCode));
        WithdrawRuntimeState(plugin);
        _logger.LogError("Plugin {Id} failed activation: {Reason}", plugin.Id.Value, reason);
    }

    /// <summary>Deactivates every enabled plugin and withdraws their contributions.</summary>
    public Task DeactivateAsync(CancellationToken ct = default) => ApplyAsync(Array.Empty<PluginId>(), ct);

    /// <summary>Resolves a live view of a declared extension point.</summary>
    public IExtensionPoint<TContribution> ExtensionPoint<TContribution>(ExtensionPointId id)
    {
        if (!_extensionPoints.TryGetValue(id, out var state))
            throw new KeyNotFoundException($"Extension point '{id.Value}' is not declared.");

        if (state.ContributionType != typeof(TContribution))
            throw new InvalidOperationException(
                $"Extension point '{id.Value}' is declared for {state.ContributionType.Name}, not {typeof(TContribution).Name}.");

        return new LiveExtensionPoint<TContribution>(state);
    }

    /// <summary>Resolves a live view of an extension point, returning false when nothing declared
    /// it; a point declared for a different contribution type still throws.</summary>
    public bool TryExtensionPoint<TContribution>(
        ExtensionPointId id, [NotNullWhen(true)] out IExtensionPoint<TContribution>? point)
    {
        if (!_extensionPoints.ContainsKey(id))
        {
            point = null;
            return false;
        }

        point = ExtensionPoint<TContribution>(id);
        return true;
    }

    /// <summary>A plugin's private container.</summary>
    public IServiceProvider Services(PluginId id) =>
        RequirePlugin(id).Container!;

    /// <summary>Returns the secret view owned by <paramref name="id"/>. The underlying vault is
    /// never exposed, and this view refuses every reference belonging to another plugin.</summary>
    public ISecretVault SecretsFor(PluginId id)
    {
        _ = RequirePlugin(id);
        return new ScopedSecretVault(_secrets, id);
    }

    /// <summary>A plugin's current lifecycle state.</summary>
    public PluginState State(PluginId id) => RequirePlugin(id).State;

    /// <summary>Read-only snapshot of every registered plugin, including deactivated and failed
    /// ones.</summary>
    public IReadOnlyList<PluginDescriptor> InstalledPlugins =>
        _plugins.Select(p => new PluginDescriptor(p.Id, p.State, p.Trust)).ToList();

    /// <summary>Ids of the commands a plugin registered via
    /// <see cref="IPluginBuilder.AddCommand{TCommand,TIn,TOut}"/>.</summary>
    public IReadOnlyList<CommandId> CommandIds(PluginId id)
    {
        var plugin = RequirePlugin(id);
        return plugin.State == PluginState.Active
            ? plugin.Builder.Commands.Keys.ToList()
            : [];
    }

    /// <summary>The derived declaration of every command a plugin registered — the data the
    /// surface parses and renders from.</summary>
    public IReadOnlyList<CommandDeclaration> Declarations(PluginId id)
    {
        var plugin = RequirePlugin(id);
        return plugin.State == PluginState.Active
            ? plugin.Builder.Commands.Values.Select(r => r.Declaration).ToList()
            : [];
    }

    /// <summary>The declaration and strong input/output types of one command; throws
    /// <see cref="CommandResolutionException"/> when the plugin registered no such command.</summary>
    public CommandDescriptor CommandDescriptor(PluginId id, CommandId commandId)
    {
        var plugin = RequirePlugin(id);
        if (plugin.State != PluginState.Active)
            throw new CommandResolutionException(
                commandId,
                plugin.Builder.Commands.Keys,
                $"plugin '{plugin.Id.Value}' is {plugin.State}; a command only routes while active.");
        if (!plugin.Builder.Commands.TryGetValue(commandId, out var registration))
            throw new CommandResolutionException(commandId, plugin.Builder.Commands.Keys);
        return new CommandDescriptor(registration.Declaration, registration.TIn, registration.TOut);
    }

    /// <summary>Dispatches a plugin-registered command whose input is boxed; the command's
    /// <c>TIn</c>/<c>TOut</c> are invoked reflectively.</summary>
    public Task<object?> DispatchObjectAsync(
        PluginId source, CommandId id, object input, CancellationToken ct = default)
        => _dispatcher.DispatchObjectAsync(source, id, input, ct);

    /// <summary>Completes a command parameter against its declared <see cref="ICompletionSource"/>.
    /// Unknown command, missing completer or unresolvable provider yields an empty list.</summary>
    public Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        PluginId source, CommandId id, string paramName, string prefix, CancellationToken ct = default)
        => _dispatcher.CompleteAsync(source, id, paramName, prefix, ct);

    /// <summary>Completes a parameter with values already read off the command line, keyed by
    /// wire name; the source sees only its declared dependencies. Unresolvable requests yield an
    /// empty list.</summary>
    /// <remarks>The token is not optional on purpose: a default would make the four-argument call
    /// ambiguous with the overload above.</remarks>
    public Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        PluginId source, CommandId id, string paramName, string prefix,
        IReadOnlyDictionary<string, object?>? typed, CancellationToken ct)
        => _dispatcher.CompleteAsync(source, id, paramName, prefix, typed, ct);

    /// <summary>Dispatches a plugin-registered command through the source plugin's private
    /// container; command errors propagate — a plugin command owns its failures.</summary>
    public Task<TOut> DispatchAsync<TIn, TOut>(
        PluginId source, CommandId id, TIn input, CancellationToken ct = default)
        => _dispatcher.DispatchAsync<TIn, TOut>(source, id, input, ct);

    /// <summary>Verdicts for a plugin's contributions. Basis for <c>rl plugin list</c> and
    /// <c>rl doctor</c>.</summary>
    public IReadOnlyList<ContributionStatus> Diagnostics(PluginId id) => _diagnostics[id];

    /// <summary>Records a user-granted permission; only a user decision reaches here — a right is
    /// derived from neither package name, signature, nor history.</summary>
    public void Grant(PluginId plugin, PermissionId permission)
    {
        if (!_granted.TryGetValue(plugin, out var set))
            _granted[plugin] = set = new HashSet<PermissionId>();
        set.Add(permission);
    }

    /// <summary>Revokes a previously granted permission.</summary>
    public void Revoke(PluginId plugin, PermissionId permission)
    {
        if (_granted.TryGetValue(plugin, out var set))
            set.Remove(permission);
    }

    /// <summary>Whether the plugin currently holds the permission; denied unless explicitly
    /// granted.</summary>
    public bool IsGranted(PluginId plugin, PermissionId permission) =>
        _granted.TryGetValue(plugin, out var set) && set.Contains(permission);

    /// <summary>Consecutive activation failures before quarantine: enough to rule out a
    /// transient fault, few enough that a broken plugin cannot hammer every reconciliation.</summary>
    public const int QuarantineThreshold = 3;

    /// <summary>Retries a plugin whose activation failed — the only automatic path back from
    /// <see cref="PluginState.Failed"/>; reconciliation never retries on its own.</summary>
    public Task RetryAsync(PluginId id, CancellationToken ct = default)
    {
        var plugin = RequirePlugin(id);

        if (plugin.State == PluginState.Quarantined)
            throw new InvalidOperationException(
                $"plugin {id.Value} is quarantined after {QuarantineThreshold} consecutive " +
                "activation failures; lifting quarantine is a person's decision " +
                "(LiftQuarantine), not a retry");

        return plugin.State == PluginState.Failed
            ? ActivatePluginAsync(plugin, ct)
            : Task.CompletedTask;
    }

    /// <summary>Lifts quarantine: a person's decision returning the plugin to
    /// <see cref="PluginState.Disabled"/> with a cleared failure count; no-op when not
    /// quarantined.</summary>
    public void LiftQuarantine(PluginId id)
    {
        var plugin = RequirePlugin(id);
        if (plugin.State != PluginState.Quarantined)
            return;

        plugin.State = PluginState.Disabled;
        _activationFailures.Remove(id);
    }

    /// <summary>Runtime contribution published from an activation context. The returned handle
    /// revokes it when disposed.</summary>
    internal IDisposable Contribute<TContribution>(
        PluginId source, ExtensionPointId id, TContribution contribution, ContributionMeta? meta)
    {
        if (!_extensionPoints.TryGetValue(id, out var state))
        {
            _diagnostics[source].Add(Status(source, id, ContributionVerdict.UnknownToHost,
                "no extension point is declared for this id", "unknown-point"));
            return NoopDisposable.Instance;
        }

        if (state.ContributionType != typeof(TContribution))
        {
            RefuseRuntime(state, Status(
                source,
                id,
                ContributionVerdict.Misconfigured,
                $"contribution type {typeof(TContribution).Name} != declared {state.ContributionType.Name}",
                "type-mismatch"));
            return NoopDisposable.Instance;
        }

        var sourcePlugin = RequirePlugin(source);
        if (!IsActivationLive(sourcePlugin))
        {
            RefuseRuntime(state, Status(
                source,
                id,
                ContributionVerdict.Misconfigured,
                "the plugin is not active; a contribution after deactivation is ignored",
                "inactive-source"));
            return NoopDisposable.Instance;
        }
        if (state.Policy.MinimumTrust > sourcePlugin.Trust)
        {
            RefuseRuntime(state, Status(
                source,
                id,
                ContributionVerdict.DeniedByTrust,
                $"trust {sourcePlugin.Trust} is below the point's minimum {state.Policy.MinimumTrust}",
                "trust"));
            return NoopDisposable.Instance;
        }
        if (state.Policy.Wire == WireMode.Serializable)
        {
            RefuseRuntime(state, Status(
                source,
                id,
                ContributionVerdict.Misconfigured,
                "runtime contributions are not accepted on a wire-serializable point; "
                + "contribute during Configure",
                "wire-runtime"));
            return NoopDisposable.Instance;
        }

        // A single slot is resolved from static declarations. Accepting a runtime contribution
        // would create a second candidate after activation, when conflict policy can no longer
        // fail the composition; refuse it where the caller can see the verdict instead.
        if (state.Policy.Cardinality == Cardinality.One)
        {
            RefuseRuntime(state, Status(
                source,
                id,
                ContributionVerdict.Conflicted,
                "dynamic contributions are not accepted on a single-slot extension point; "
                + "contribute during Configure",
                "dynamic-single"));
            return NoopDisposable.Instance;
        }

        string? contributionId = null;
        var effectiveMeta = meta ?? new ContributionMeta();
        if (state.IsContract)
        {
            var contractContribution = contribution as ExtensionContractContribution;
            if (!ExtensionContractValidation.TryValidateContribution(
                    contractContribution,
                    effectiveMeta,
                    source,
                    out contributionId,
                    out var reasonCode,
                    out var reason))
            {
                RefuseRuntime(state, Status(
                    source,
                    id,
                    ContributionVerdict.Misconfigured,
                    reason,
                    reasonCode));
                return NoopDisposable.Instance;
            }
            if (state.Pending.Any(existing =>
                    string.Equals(existing.ContributionId, contributionId, StringComparison.Ordinal))
                || state.DynamicEntries.Any(entry =>
                    string.Equals(entry.ContributionId, contributionId, StringComparison.Ordinal)))
            {
                RefuseRuntime(state, Status(
                    source,
                    id,
                    ContributionVerdict.Misconfigured,
                    $"contract contribution '{contributionId}' is declared more than once",
                    "contract-duplicate",
                    contributionId));
                return NoopDisposable.Instance;
            }
            if (state.Pending.Count + state.DynamicEntries.Count
                >= ExtensionContractRules.MaxContributionsPerPoint)
            {
                RefuseRuntime(state, Status(
                    source,
                    id,
                    ContributionVerdict.Misconfigured,
                    $"contract point '{id.Value}' accepts at most "
                    + $"{ExtensionContractRules.MaxContributionsPerPoint} contributions",
                    "contract-limit",
                    contributionId));
                return NoopDisposable.Instance;
            }
        }

        var entry = new ContributionEntry
        {
            Boxed = Box(state.ContributionType, contribution!, source, effectiveMeta),
            Source = source,
            ContributionId = contributionId,
        };
        state.DynamicEntries.Add(entry);
        return new RevokeHandle(state, entry);
    }

    /// <summary>Attaches a provider-style handle to a plugin's activation lifecycle. A handle may
    /// be shared by several plugins: it stays live while at least one attached plugin is active and
    /// is suspended only when the last live owner deactivates or fails. The host never disposes an
    /// attachment; a stale handle ignores suspend/resume, so a generation unload stays the owner's
    /// cleanup path.</summary>
    public void Attach(PluginId source, IPluginAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        var plugin = RequirePlugin(source);
        if (!plugin.Attachments.Any(existing => ReferenceEquals(existing, attachment)))
            plugin.Attachments.Add(attachment);

        if (!_attachments.TryGetValue(attachment, out var state))
            _attachments[attachment] = state = new AttachmentState(attachment);

        if (IsActivationLive(plugin))
        {
            state.LiveOwners.Add(source);
            if (state.Suspended && plugin.State == PluginState.Active)
                ResumeAttachment(state);
        }
        else if (state.LiveOwners.Count == 0 && !state.Suspended)
        {
            SuspendAttachment(state);
        }
    }

    private void SuspendAttachments(RegisteredPlugin plugin)
    {
        foreach (var attachment in plugin.Attachments)
        {
            if (!_attachments.TryGetValue(attachment, out var state)
                || !state.LiveOwners.Remove(plugin.Id))
            {
                continue;
            }

            if (state.LiveOwners.Count == 0 && !state.Suspended)
                SuspendAttachment(state);
        }
    }

    private void ResumeAttachments(RegisteredPlugin plugin)
    {
        foreach (var attachment in plugin.Attachments)
        {
            if (!_attachments.TryGetValue(attachment, out var state))
                _attachments[attachment] = state = new AttachmentState(attachment);

            state.LiveOwners.Add(plugin.Id);
            if (state.Suspended)
                ResumeAttachment(state);
        }
    }

    private void SuspendAttachment(AttachmentState state)
    {
        try
        {
            state.Attachment.Suspend();
            state.Suspended = state.Attachment.IsSuspended;
        }
        catch (Exception ex)
        {
            state.Suspended = false;
            _logger.LogError(ex, "An attached contribution failed to suspend");
        }
    }

    private void ResumeAttachment(AttachmentState state)
    {
        try
        {
            state.Attachment.Resume();
            state.Suspended = state.Attachment.IsSuspended;
        }
        catch (Exception ex)
        {
            state.Suspended = state.Attachment.IsSuspended;
            _logger.LogError(ex, "An attached contribution failed to resume");
        }
    }

    internal Task Publish<TEvent>(PluginId plugin, TEvent evt, CancellationToken ct) where TEvent : class
        => _events.PublishAsync(evt, ct);

    internal IDisposable SubscribeEvents<TEvent>(PluginId plugin, Func<TEvent, CancellationToken, Task> handler)
        where TEvent : class
    {
        var owner = RequirePlugin(plugin);
        if (!IsActivationLive(owner))
            return NoopDisposable.Instance;
        var handle = _events.Subscribe(handler);
        owner.Subscriptions.Add(handle);
        return new UnsubscribeHandle(owner, handle);
    }

    private static bool IsActivationLive(RegisteredPlugin plugin) =>
        !plugin.Lifetime.IsCancellationRequested
        && plugin.State is PluginState.Activating or PluginState.Active;

    private async Task EnsureResolvedAsync(CancellationToken ct)
    {
        if (_configured)
            return;

        // Phase 1 — configure every plugin into a fresh builder. A plugin that throws leaves
        // only its own partial declarations behind; nothing reaches host state until phase 3.
        var staged = new List<(RegisteredPlugin Plugin, List<ExportEntry> Exports)>();
        var stagedExports = new Dictionary<Type, List<ExportEntry>>();
        var failed = new HashSet<PluginId>();

        foreach (var plugin in _plugins)
        {
            var builder = new PluginBuilder(plugin.Id) { Host = this };
            plugin.Builder = builder;
            plugin.Container = null;
            plugin.State = PluginState.Resolved;

            try
            {
                plugin.Plugin.Configure(builder);
                plugin.Container = PluginExportContainer.Create(builder.Exports);
            }
            catch (Exception ex)
            {
                FailResolution(plugin, new ExtensionPointId("re.configure"),
                    $"configure failed: {ex.Message}", ex);
                failed.Add(plugin.Id);
                plugin.Builder = new PluginBuilder(plugin.Id);
                continue;
            }

            var exports = builder.Exports
                .Select(export => new ExportEntry(
                    export.Type, export.Factory, plugin.Id, plugin.Container))
                .ToList();
            staged.Add((plugin, exports));

            foreach (var entry in exports)
            {
                if (!stagedExports.TryGetValue(entry.Type, out var entries))
                    stagedExports[entry.Type] = entries = new List<ExportEntry>();
                entries.Add(entry);
            }
        }

        // Phase 2 — imports see every surviving export regardless of registration order. The
        // failed set is read dynamically so a later failure also invalidates dependants.
        foreach (var (plugin, _) in staged)
            foreach (var import in plugin.Builder.Imports)
                import.SetResolver(() => ResolveStaged(import.ServiceType, plugin.Container!, stagedExports, failed));

        bool changed;
        do
        {
            changed = false;
            foreach (var (plugin, _) in staged)
            {
                if (failed.Contains(plugin.Id))
                    continue;

                var missing = plugin.Builder.Imports.FirstOrDefault(
                    import => import.Policy == ImportPolicy.Required && !import.IsResolvable);
                if (missing is null)
                    continue;

                FailResolution(plugin, new ExtensionPointId("re.import"),
                    $"required import of {missing.ServiceType} is unavailable");
                failed.Add(plugin.Id);
                changed = true;
            }
        }
        while (changed);

        // A component id is a global entity kind. Reject a duplicate before any commit: the
        // first surviving declaration wins, and the conflicting plugin is failed through the
        // normal diagnostics path instead of throwing out of composition.
        var componentOwners = new Dictionary<string, PluginId>(StringComparer.Ordinal);
        foreach (var (plugin, _) in staged)
        {
            if (failed.Contains(plugin.Id))
                continue;
            var conflict = plugin.Builder.Components.FirstOrDefault(component =>
                componentOwners.ContainsKey(component.Id)
                || !componentOwners.TryAdd(component.Id, plugin.Id));
            if (conflict is null)
                continue;
            var owner = componentOwners[conflict.Id];
            FailResolution(
                plugin,
                new ExtensionPointId("re.component"),
                $"component '{conflict.Id}' is already registered by '{owner.Value}'");
            failed.Add(plugin.Id);
        }

        // A point id has one owner. The later declaration is failed instead of silently losing
        // its policy, so a module can tell its point was refused rather than merely unused.
        var pointOwners = new Dictionary<ExtensionPointId, PluginId>();
        foreach (var (plugin, _) in staged)
        {
            if (failed.Contains(plugin.Id))
                continue;
            var pluginFailed = false;
            foreach (var (id, _, contributionType) in plugin.Builder.DeclaredExtensionPoints)
            {
                if (contributionType == typeof(ExtensionContractContribution))
                {
                    FailResolution(
                        plugin,
                        new ExtensionPointId("re.extension-point"),
                        $"extension point '{id.Value}' targets contract contributions but was "
                        + "declared without contract metadata; use the contract extension-point "
                        + "declaration overload");
                    failed.Add(plugin.Id);
                    pluginFailed = true;
                    break;
                }
                if (pointOwners.TryGetValue(id, out var owner))
                {
                    FailResolution(
                        plugin,
                        new ExtensionPointId("re.extension-point"),
                        $"extension point '{id.Value}' is already declared by '{owner.Value}'");
                    failed.Add(plugin.Id);
                    pluginFailed = true;
                    break;
                }
                pointOwners[id] = plugin.Id;
            }
            if (pluginFailed)
                continue;

            if (plugin.Builder.DeclaredContractExtensionPoints.Count
                > ExtensionContractRules.MaxPointsPerPlugin)
            {
                FailResolution(
                    plugin,
                    new ExtensionPointId("re.extension-point"),
                    $"plugin declares more than {ExtensionContractRules.MaxPointsPerPlugin} "
                    + "contract extension points");
                failed.Add(plugin.Id);
                continue;
            }

            foreach (var (declaration, policy) in plugin.Builder.DeclaredContractExtensionPoints)
            {
                if (!ValidateContractDeclaration(declaration, policy, out var reason))
                {
                    FailResolution(
                        plugin,
                        new ExtensionPointId("re.extension-point"),
                        reason);
                    failed.Add(plugin.Id);
                    pluginFailed = true;
                    break;
                }
                var id = declaration.Contract.Point;
                if (pointOwners.TryGetValue(id, out var owner))
                {
                    FailResolution(
                        plugin,
                        new ExtensionPointId("re.extension-point"),
                        $"extension point '{id.Value}' is already declared by '{owner.Value}'");
                    failed.Add(plugin.Id);
                    pluginFailed = true;
                    break;
                }
                pointOwners[id] = plugin.Id;
            }
        }

        // Phase 3 — commit survivors in the same order the host has always applied them:
        // exports first (so imports resolve), then components, then points, then contributions.
        foreach (var (plugin, exports) in staged)
        {
            if (failed.Contains(plugin.Id))
                continue;

            foreach (var entry in exports)
            {
                if (!_exports.TryGetValue(entry.Type, out var entries))
                    _exports[entry.Type] = entries = new List<ExportEntry>();
                entries.Add(entry);
            }
        }

        foreach (var (plugin, _) in staged)
        {
            if (failed.Contains(plugin.Id))
                continue;
            foreach (var component in plugin.Builder.Components)
                _store.Register(component);
        }

        // First declaration of an id wins the policy.
        foreach (var (plugin, _) in staged)
        {
            if (failed.Contains(plugin.Id))
                continue;
            foreach (var (id, policy, contributionType) in plugin.Builder.DeclaredExtensionPoints)
                if (!_extensionPoints.ContainsKey(id))
                    _extensionPoints[id] = new ExtensionPointState
                    {
                        Id = id,
                        ContributionType = contributionType,
                        Policy = policy,
                        DeclaredBy = plugin.Id,
                    };
            foreach (var (declaration, policy) in plugin.Builder.DeclaredContractExtensionPoints)
            {
                var id = declaration.Contract.Point;
                if (_extensionPoints.ContainsKey(id))
                    continue;
                _extensionPoints[id] = new ExtensionPointState
                {
                    Id = id,
                    ContributionType = typeof(ExtensionContractContribution),
                    Policy = policy,
                    DeclaredBy = plugin.Id,
                    Contract = declaration.Contract,
                    Operations = declaration.Operations.ToArray(),
                };
            }
        }

        // An id nobody declared surfaces as UnknownToHost, never an exception; Pending is kept
        // so reconciliation can rebuild static entries on re-enable.
        foreach (var (plugin, _) in staged)
        {
            if (failed.Contains(plugin.Id))
                continue;
            var contractContributions = 0;
            foreach (var (id, contributionType, pending) in plugin.Builder.StaticContributions)
            {
                if (contributionType == typeof(ExtensionContractContribution)
                    && ++contractContributions > ExtensionContractRules.MaxContributionsPerPlugin)
                {
                    var limit = Status(
                        plugin.Id,
                        id,
                        ContributionVerdict.Misconfigured,
                        $"plugin declares more than "
                        + $"{ExtensionContractRules.MaxContributionsPerPlugin} contract contributions",
                        "contract-limit");
                    _diagnostics[plugin.Id].Add(limit);
                    _dirtyPoints.Add(id);
                    continue;
                }
                if (!_extensionPoints.TryGetValue(id, out var state))
                {
                    _diagnostics[plugin.Id].Add(Status(plugin.Id, id,
                        ContributionVerdict.UnknownToHost,
                        "no extension point is declared for this id", "unknown-point"));
                    continue;
                }

                if (contributionType != state.ContributionType)
                {
                    var mismatch = Status(plugin.Id, id,
                        ContributionVerdict.Misconfigured,
                        $"contribution type {contributionType.Name} != declared "
                        + $"{state.ContributionType.Name}",
                        "type-mismatch");
                    state.StaticVerdicts.Add(mismatch);
                    _diagnostics[plugin.Id].Add(mismatch);
                    _dirtyPoints.Add(id);
                    continue;
                }

                if (state.IsContract)
                {
                    if (pending.Factory is not null)
                    {
                        RefuseStaticContract(
                            state,
                            plugin.Id,
                            id,
                            "contract contributions must be static descriptors; a lazy factory "
                            + "cannot be validated before activation",
                            "contract-lazy");
                        continue;
                    }
                    var contribution = pending.Value as ExtensionContractContribution;
                    if (!ExtensionContractValidation.TryValidateContribution(
                            contribution,
                            pending.Meta,
                            pending.Source,
                            out var contributionId,
                            out var reasonCode,
                            out var reason))
                    {
                        RefuseStaticContract(state, plugin.Id, id, reason, reasonCode);
                        continue;
                    }
                    if (state.Pending.Any(existing =>
                            string.Equals(existing.ContributionId, contributionId, StringComparison.Ordinal))
                        || state.DynamicEntries.Any(entry =>
                            string.Equals(entry.ContributionId, contributionId, StringComparison.Ordinal)))
                    {
                        RefuseStaticContract(
                            state,
                            plugin.Id,
                            id,
                            $"contract contribution '{contributionId}' is declared more than once",
                            "contract-duplicate");
                        continue;
                    }
                    if (state.Pending.Count >= ExtensionContractRules.MaxContributionsPerPoint)
                    {
                        RefuseStaticContract(
                            state,
                            plugin.Id,
                            id,
                            $"contract point '{id.Value}' accepts at most "
                            + $"{ExtensionContractRules.MaxContributionsPerPoint} contributions",
                            "contract-limit");
                        continue;
                    }
                    pending.ContributionId = contributionId;
                    pending.Order = ++_order;
                    state.Pending.Add(pending);
                    continue;
                }

                pending.Order = ++_order;
                state.Pending.Add(pending);
            }
        }

        // Rebind imports to committed host state; the staging resolver's lifetime ends here.
        foreach (var (plugin, _) in staged)
        {
            if (failed.Contains(plugin.Id))
                continue;
            foreach (var import in plugin.Builder.Imports)
                import.SetResolver(() => ResolveService(import.ServiceType, plugin.Container!));
        }

        _configured = true;
    }

    private void FailResolution(
        RegisteredPlugin plugin, ExtensionPointId point, string reason, Exception? exception = null)
    {
        plugin.State = PluginState.Failed;
        plugin.Container = null;
        foreach (var import in plugin.Builder.Imports)
            import.SetResolver(() => null);
        _diagnostics[plugin.Id].Add(Status(
            plugin.Id, point, ContributionVerdict.Misconfigured, reason, "resolve-failed"));
        if (exception is not null)
            _logger.LogError(exception, "Plugin {Id} failed to resolve", plugin.Id.Value);
    }

    private static object? ResolveStaged(
        Type serviceType,
        IServiceProvider container,
        IReadOnlyDictionary<Type, List<ExportEntry>> stagedExports,
        IReadOnlySet<PluginId> failed)
    {
        if (container.GetService(serviceType) is { } own)
            return own;

        if (stagedExports.TryGetValue(serviceType, out var entries))
            foreach (var entry in entries)
                if (!failed.Contains(entry.Source) && entry.Factory(entry.Owner) is { } value)
                    return value;

        return null;
    }

    private async Task ActivatePluginAsync(RegisteredPlugin plugin, CancellationToken ct)
    {
        var context = new ActivationContext(this, plugin, _logger);
        plugin.Context = context;
        plugin.State = PluginState.Activating;
        plugin.RenewLifetime();
        AddExports(plugin);
        try
        {
            await plugin.Plugin.ActivateAsync(context, ct);
            plugin.State = PluginState.Active;
            _enabled.Add(plugin.Id);
            _activationFailures.Remove(plugin.Id);
            ResumeAttachments(plugin);
            MarkPluginPointsDirty(plugin);
            await ReconcilePointsAsync(ct);
        }
        catch (Exception ex)
        {
            // Rollback: a failed attempt's subscriptions and contributions live on shared state
            // that deactivation cannot reach (it only sees enabled plugins) — withdraw here or
            // they stay live and duplicate on every retry.
            WithdrawRuntimeState(plugin);

            plugin.State = PluginState.Failed;
            _logger.LogError(ex, "Plugin {Id} failed to activate", plugin.Id.Value);

            // Circuit breaker: Failed stays retryable, but after enough consecutive failures the
            // state becomes Quarantined — ApplyAsync skips it and only LiftQuarantine (a person's
            // decision) lets it back.
            var failures = _activationFailures.GetValueOrDefault(plugin.Id) + 1;
            _activationFailures[plugin.Id] = failures;
            if (failures >= QuarantineThreshold)
            {
                plugin.State = PluginState.Quarantined;
                _logger.LogError(
                    "Plugin {Id} quarantined after {Failures} consecutive activation failures",
                    plugin.Id.Value, failures);
            }
        }
    }

    private async Task DeactivatePluginAsync(RegisteredPlugin plugin, CancellationToken ct)
    {
        try
        {
            await plugin.Plugin.DeactivateAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Plugin {Id} failed to deactivate", plugin.Id.Value);
        }

        WithdrawRuntimeState(plugin);

        _enabled.Remove(plugin.Id);

        plugin.State = PluginState.Disabled;
        MarkPluginPointsDirty(plugin);
        await ReconcilePointsAsync(ct);
    }

    /// <summary>Withdraws a plugin's runtime footprint (lifetime token, bus subscriptions, dynamic
    /// contributions); shared by deactivation and failed-activation rollback.</summary>
    private void WithdrawRuntimeState(RegisteredPlugin plugin)
    {
        plugin.CancelLifetime();

        foreach (var subscription in plugin.Subscriptions.ToList())
            subscription.Dispose();
        plugin.Subscriptions.Clear();
        RemoveExports(plugin.Id);
        SuspendAttachments(plugin);

        // Drop the plugin's runtime contributions and their refusals; static ones are rebuilt by
        // reconciliation. Any point whose runtime state changed is marked dirty so only affected
        // points are reconciled.
        foreach (var state in _extensionPoints.Values)
        {
            var changed = state.DynamicEntries.RemoveAll(e => e.Source == plugin.Id) > 0;
            var removedVerdicts = state.Verdicts.RemoveAll(v => v.Source == plugin.Id
                && state.RuntimeVerdicts.Any(runtime => ReferenceEquals(runtime, v))) > 0;
            changed |= removedVerdicts;
            changed |= state.RuntimeVerdicts.RemoveAll(v => v.Source == plugin.Id) > 0;
            if (changed)
            {
                state.Status = StatusOf(state.Verdicts);
                _dirtyPoints.Add(state.Id);
            }
        }
    }

    private void MarkPluginPointsDirty(RegisteredPlugin plugin)
    {
        foreach (var (id, _, _) in plugin.Builder.StaticContributions)
            _dirtyPoints.Add(id);
    }

    /// <summary>Rebuilds the static contributions of every dirty point from the enabled set,
    /// regenerating verdicts; dynamic entries are untouched. Points with no declaration changes stay
    /// cached, so a command-only plugin pays nothing. Async because an
    /// <see cref="OnConflict.AskUser"/> point may have to ask a person.</summary>
    private async Task ReconcilePointsAsync(CancellationToken ct, bool all = false)
    {
        if (_extensionPoints.Count == 0)
        {
            _dirtyPoints.Clear();
            return;
        }

        if (all)
        {
            _dirtyPoints.Clear();
            foreach (var state in _extensionPoints.Values)
                await ReconcilePointAsync(state, ct);
            return;
        }

        if (_dirtyPoints.Count == 0)
            return;

        // Walk declaration order rather than the HashSet so prompt/conflict order stays stable.
        foreach (var state in _extensionPoints.Values)
        {
            if (_dirtyPoints.Remove(state.Id))
                await ReconcilePointAsync(state, ct);
        }
        _dirtyPoints.Clear();
    }

    private async Task ReconcilePointAsync(ExtensionPointState state, CancellationToken ct)
    {
        foreach (var plug in _plugins)
            _diagnostics[plug.Id].RemoveAll(s => s.Point == state.Id);
        foreach (var verdict in state.StaticVerdicts)
            _diagnostics[verdict.Source].Add(verdict);
        await ResolveExtensionPointAsync(state, ct);
    }

    private async Task ResolveExtensionPointAsync(ExtensionPointState state, CancellationToken ct)
    {
        // Trust gate — checked at activation/resolve, not scan.
        var eligible = new List<PendingContribution>();
        foreach (var pending in state.Pending)
        {
            if (!_enabled.Contains(pending.Source))
                continue;
            var sourcePlugin = RequirePlugin(pending.Source);
            if (state.Policy.MinimumTrust > sourcePlugin.Trust)
            {
                _diagnostics[pending.Source].Add(Status(
                    pending.Source, state.Id, ContributionVerdict.DeniedByTrust,
                    $"trust {sourcePlugin.Trust} is below the point's minimum {state.Policy.MinimumTrust}",
                    "trust",
                    pending.ContributionId));
                continue;
            }

            eligible.Add(pending);
        }

        var sequence = state.Policy.Ordering switch
        {
            Ordering.Priority => eligible.OrderByDescending(p => p.Meta.Priority).ThenBy(p => p.Order).ToList(),
            Ordering.DeclarationOrder => eligible.OrderBy(p => p.Order).ToList(),
            _ => eligible,
        };

        List<PendingContribution> honored;
        if (state.Policy.Cardinality == Cardinality.Many)
        {
            honored = sequence;
            foreach (var pending in honored)
                _diagnostics[pending.Source].Add(Status(
                    pending.Source, state.Id, ContributionVerdict.Honored, null, "honored",
                    pending.ContributionId));
        }
        else
        {
            if (sequence.Count <= 1)
            {
                honored = sequence;
                foreach (var pending in honored)
                    _diagnostics[pending.Source].Add(Status(
                        pending.Source, state.Id, ContributionVerdict.Honored, null, "honored",
                        pending.ContributionId));
            }
            else
            {
                if (state.Policy.Conflict == OnConflict.AllHonored)
                {
                    honored = new List<PendingContribution> { sequence[0] };
                    _diagnostics[sequence[0].Source].Add(Status(
                        sequence[0].Source, state.Id, ContributionVerdict.Honored, null, "honored",
                        sequence[0].ContributionId));
                    foreach (var pending in sequence.Skip(1))
                        _diagnostics[pending.Source].Add(Status(
                            pending.Source, state.Id, ContributionVerdict.Superseded,
                            "superseded by a higher-priority winner on a single slot",
                            "superseded",
                            pending.ContributionId));
                }
                else if (state.Policy.Conflict == OnConflict.AskUser && _conflictDemand is not null)
                {
                    // No answer — or an answer naming nobody in the slot — yields nothing rather
                    // than a default: the broker never chooses on a person's behalf.
                    var candidates = sequence
                        .Select(p => new ConflictCandidate(p.Source, p.Meta.Description))
                        .ToList();
                    var chosen = await _conflictDemand.ChooseAsync(state.Id, candidates, ct);
                    var picked = chosen is { } winner
                        ? sequence.FirstOrDefault(p => p.Source == winner)
                        : null;

                    if (picked is not null)
                    {
                        honored = new List<PendingContribution> { picked };
                        _diagnostics[picked.Source].Add(Status(
                            picked.Source, state.Id, ContributionVerdict.Honored,
                            "the user chose this contribution for the single slot", "user-chosen",
                            picked.ContributionId));
                        foreach (var pending in sequence.Where(p => p != picked))
                            _diagnostics[pending.Source].Add(Status(
                                pending.Source, state.Id, ContributionVerdict.Superseded,
                                $"superseded: the user chose {picked.Source.Value} for this slot",
                                "superseded",
                                pending.ContributionId));
                    }
                    else
                    {
                        honored = new List<PendingContribution>();
                        foreach (var pending in sequence)
                            _diagnostics[pending.Source].Add(Status(
                                pending.Source, state.Id, ContributionVerdict.Conflicted,
                                "the choice question went unanswered, so the slot yields nothing",
                                "unanswered",
                                pending.ContributionId));
                    }
                }
                else
                {
                    // Fail, or AskUser with no channel: a headless run must never block on a
                    // question nobody can hear.
                    honored = new List<PendingContribution>();
                    foreach (var pending in sequence)
                        _diagnostics[pending.Source].Add(Status(
                            pending.Source, state.Id, ContributionVerdict.Conflicted,
                            "several contributions compete for a single slot", "conflict",
                            pending.ContributionId));
                }
            }
        }

        // Rebuild static (honored) entries; dynamic entries are preserved separately.
        state.StaticEntries.Clear();
        foreach (var pending in honored)
        {
            var value = pending.Factory is null
                ? pending.Value
                : pending.Factory(Container(pending.Source));
            state.StaticEntries.Add(new ContributionEntry
            {
                Boxed = Box(state.ContributionType, value!, pending.Source, pending.Meta),
                Source = pending.Source,
                ContributionId = pending.ContributionId,
            });
        }

        foreach (var runtime in state.RuntimeVerdicts)
        {
            if (!_diagnostics[runtime.Source].Any(status => ReferenceEquals(status, runtime)))
                _diagnostics[runtime.Source].Add(runtime);
        }
        state.Verdicts.Clear();
        foreach (var plugin in _plugins)
            state.Verdicts.AddRange(
                _diagnostics[plugin.Id].Where(status => status.Point == state.Id));
        state.Status = StatusOf(state.Verdicts);
    }

    /// <summary>Builds one verdict with loader provenance and a broker-assigned id. The id is for
    /// diagnostics only: it identifies the recorded verdict, not a durable contribution.</summary>
    private ContributionStatus Status(
        PluginId source,
        ExtensionPointId point,
        ContributionVerdict verdict,
        string? reason,
        string reasonCode,
        string? stableContributionId = null)
    {
        var origin = _pluginsById.TryGetValue(source, out var sourcePlugin) ? sourcePlugin.Origin : null;
        return new ContributionStatus(point, source, verdict, reason)
        {
            ModuleId = origin?.ModuleId,
            ModuleVersion = origin?.ManifestVersion,
            ContributionId = stableContributionId ?? string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"c{Interlocked.Increment(ref _contributionSequence):x}"),
            ReasonCode = reasonCode,
        };
    }

    private void RefuseRuntime(ExtensionPointState state, ContributionStatus status)
    {
        _diagnostics[status.Source].Add(status);
        state.RuntimeVerdicts.Add(status);
        state.Verdicts.Add(status);
        state.Status = StatusOf(state.Verdicts);
    }

    private static ExtensionPointStatus StatusOf(
        IReadOnlyList<ContributionStatus> verdicts)
    {
        var status = ExtensionPointStatus.Ready;
        foreach (var verdict in verdicts)
        {
            if (verdict.Verdict == ContributionVerdict.Conflicted)
                return ExtensionPointStatus.Conflicted;
            if (verdict.Verdict == ContributionVerdict.DeniedByTrust)
                status = ExtensionPointStatus.DeniedByTrust;
            else if (verdict.Verdict == ContributionVerdict.Misconfigured
                     && status == ExtensionPointStatus.Ready)
                status = ExtensionPointStatus.Misconfigured;
        }
        return status;
    }

    private RegisteredPlugin RequirePlugin(PluginId id) =>
        _pluginsById.TryGetValue(id, out var plugin)
            ? plugin
            : throw new InvalidOperationException($"Plugin '{id.Value}' is not registered.");

    private IServiceProvider Container(PluginId id) => RequirePlugin(id).Container!;

    internal RegisteredPlugin Plugin(PluginId id) => RequirePlugin(id);

    internal ILogger PluginLogger(PluginId id) => _logger;

    private object? ResolveService(Type serviceType, IServiceProvider container)
    {
        if (container.GetService(serviceType) is { } own)
            return own;

        if (_exports.TryGetValue(serviceType, out var entries))
            foreach (var entry in entries)
                if (IsActivationLive(RequirePlugin(entry.Source))
                    && entry.Factory(entry.Owner) is { } value)
                {
                    return value;
                }

        return null;
    }

    private void AddExports(RegisteredPlugin plugin)
    {
        // Re-adding is idempotent: a retry must not duplicate the same export entry, and a
        // deactivated plugin's entries are removed before its next activation.
        RemoveExports(plugin.Id);
        if (plugin.Container is null)
            return;

        foreach (var export in plugin.Builder.Exports)
        {
            if (!_exports.TryGetValue(export.Type, out var entries))
                _exports[export.Type] = entries = new List<ExportEntry>();
            entries.Add(new ExportEntry(
                export.Type, export.Factory, plugin.Id, plugin.Container));
        }
    }

    private void RemoveExports(PluginId id)
    {
        foreach (var type in _exports.Keys.ToList())
        {
            var entries = _exports[type];
            entries.RemoveAll(entry => entry.Source == id);
            if (entries.Count == 0)
                _exports.Remove(type);
        }
    }

    private static object Box(Type contributionType, object value, PluginId source, ContributionMeta meta)
    {
        var ctor = typeof(Contribution<>).MakeGenericType(contributionType).GetConstructors().Single();
        return ctor.Invoke(new[] { value!, source, meta })!;
    }

    private sealed record ExportEntry(
        Type Type,
        Func<IServiceProvider, object> Factory,
        PluginId Source,
        IServiceProvider Owner);

    /// <summary>Live-owner accounting for one attached handle, so a handle shared by two plugins
    /// is suspended only when every owner has deactivated.</summary>
    private sealed class AttachmentState(IPluginAttachment attachment)
    {
        public IPluginAttachment Attachment { get; } = attachment;

        public HashSet<PluginId> LiveOwners { get; } = new();

        public bool Suspended { get; set; }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();

        public void Dispose()
        {
        }
    }

    private sealed class RevokeHandle : IDisposable
    {
        private readonly ExtensionPointState _state;
        private readonly ContributionEntry _entry;

        public RevokeHandle(ExtensionPointState state, ContributionEntry entry)
        {
            _state = state;
            _entry = entry;
        }

        public void Dispose() => _state.DynamicEntries.Remove(_entry);
    }

    private sealed class UnsubscribeHandle : IDisposable
    {
        private readonly RegisteredPlugin _owner;
        private readonly IDisposable _handle;

        public UnsubscribeHandle(RegisteredPlugin owner, IDisposable handle)
        {
            _owner = owner;
            _handle = handle;
        }

        public void Dispose()
        {
            _owner.Subscriptions.Remove(_handle);
            _handle.Dispose();
        }
    }
}
