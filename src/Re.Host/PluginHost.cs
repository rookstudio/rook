using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Host;

/// <summary>The extension-point broker. Registers plugins, resolves contributions against
/// per-point policy and trust, activates plugins, and serves diagnostics. Re.Host is internal to
/// the platform — plugins never reference it.</summary>
public sealed class PluginHost
{
    private readonly ComponentStore _store;
    private readonly IEvents _events;
    private readonly IJobs _jobs;
    private readonly ISecretVault _secrets;
    private readonly IConflictDemand? _conflictDemand;
    private readonly ILogger _logger;
    private readonly List<RegisteredPlugin> _plugins = new();
    private readonly Dictionary<ExtensionPointId, ExtensionPointState> _extensionPoints = new();
    private readonly Dictionary<PluginId, List<ContributionStatus>> _diagnostics = new();

    // Permissions the user granted, per plugin. Absent means denied: nothing is granted by being
    // installed, by being signed, or by asking.
    private readonly Dictionary<PluginId, HashSet<PermissionId>> _granted = new();
    private readonly Dictionary<Type, List<ExportEntry>> _exports = new();
    private readonly HashSet<PluginId> _enabled = new();
    private readonly CommandDispatcher _dispatcher;

    // Consecutive activation failures, per plugin. Failed means one bad attempt and stays
    // retryable; Quarantined means the broker stopped trying, which only a person undoes.
    private readonly Dictionary<PluginId, int> _activationFailures = new();
    private bool _configured;
    private int _order;

    internal IStore Store => _store;
    internal IEvents Events => _events;
    internal IJobs Jobs => _jobs;
    internal ISecretVault Secrets => _secrets;

    /// <summary>The shared platform event bus. Plugins reach it through their per-plugin view
    /// (<see cref="IActivationContext.Events"/>) so their subscriptions die on deactivation; the
    /// raw bus is exposed here for host-side publishing and test observation.</summary>
    public IEvents SharedEvents => _events;

    /// <summary>Creates a broker over externally-provided platform services. Real implementations
    /// arrive in a later plan; the app root supplies in-memory ones. The store is wrapped in
    /// the migration-aware <see cref="ComponentStore"/>.</summary>
    /// <param name="store">Component storage.</param>
    /// <param name="events">The shared event bus.</param>
    /// <param name="jobs">The background-job runner.</param>
    /// <param name="secrets">Secret storage.</param>
    /// <param name="conflictDemand">How to ask a person which candidate wins an
    /// <see cref="OnConflict.AskUser"/> slot. Null (the default) degrades AskUser to
    /// <see cref="OnConflict.Fail"/>: a headless run must never block on a question nobody can
    /// hear.</param>
    /// <param name="logger">Optional logger.</param>
    public PluginHost(
        IStore store, IEvents events, IJobs jobs, ISecretVault secrets,
        IConflictDemand? conflictDemand = null, ILogger? logger = null)
    {
        _store = new ComponentStore(store);
        _events = events;
        _jobs = jobs;
        _secrets = secrets;
        _conflictDemand = conflictDemand;
        _logger = logger ?? NullLogger.Instance;
        _dispatcher = new CommandDispatcher(this);
    }

    /// <summary>Registers a plugin under an explicit identity and trust tier. The id is the source
    /// of store keys, secret scope and permissions — provided by the caller (the manifest in
    /// production, the app root in development), never derived.</summary>
    public void AddPlugin(PluginId id, IPlugin plugin, TrustLevel trust)
    {
        var version = plugin.GetType().Assembly.GetName().Version?.ToString() ?? "0.0.0";
        _plugins.Add(new RegisteredPlugin
        {
            Plugin = plugin,
            Id = id,
            Version = version,
            Trust = trust,
            State = PluginState.Discovered,
            Builder = new PluginBuilder(id),
            Events = new PluginEvents(this, id),
        });
        _diagnostics[id] = new List<ContributionStatus>();
    }

    /// <summary>Build + activate every registered plugin. Delegates to
    /// <see cref="ApplyAsync"/> with the full registered set, hence idempotent.</summary>
    public Task BuildAsync(CancellationToken ct = default) => ApplyAsync(
        _plugins.Select(p => p.Id).ToList(), ct);

    /// <summary>Idempotent reconciliation to a desired set of enabled plugin ids: deactivates any
    /// active plugin not in <paramref name="desired"/>, activates any desired plugin that is not
    /// yet active, and rebuilds extension-point contributions from the enabled set. Applying the
    /// same set twice is a no-op. This is the runtime enable/disable seam (90% of hot-reload value
    /// without ALC unloading).</summary>
    public async Task ApplyAsync(IReadOnlyCollection<PluginId> desired, CancellationToken ct = default)
    {
        await EnsureResolvedAsync(ct);

        var desiredSet = desired.ToHashSet();

        foreach (var plugin in _plugins.Where(p => _enabled.Contains(p.Id) && !desiredSet.Contains(p.Id)).ToList())
            await DeactivatePluginAsync(plugin, ct);

        foreach (var plugin in _plugins.Where(
            p => desiredSet.Contains(p.Id)
                 && !_enabled.Contains(p.Id)
                 && p.State != PluginState.Failed
                 && p.State != PluginState.Quarantined).ToList())
            await ActivatePluginAsync(plugin, ct);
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

    /// <summary>Resolves a live view of an extension point, or reports that nothing declared
    /// it.</summary>
    /// <remarks>"No plugin defines this point" is an answer to a question, not a fault. A caller
    /// asking whether any game was contributed has to be able to hear "nothing here defines games"
    /// and say so in its own words; through
    /// <see cref="ExtensionPoint{TContribution}(ExtensionPointId)"/> that answer arrives as an
    /// exception, and what the user reads is the name of a .NET type. That call stays the one to use
    /// where the point's absence really is a programming error. A point declared for a different
    /// contribution type still throws here: that is a mistake under either reading.</remarks>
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
        _plugins.First(p => p.Id == id).Container!;

    /// <summary>A plugin's current lifecycle state.</summary>
    public PluginState State(PluginId id) => _plugins.First(p => p.Id == id).State;

    /// <summary>Read-only snapshot of every registered plugin, for CLI/help surfaces.
    /// Deactivated and failed plugins are included with their current state.</summary>
    public IReadOnlyList<PluginDescriptor> InstalledPlugins =>
        _plugins.Select(p => new PluginDescriptor(p.Id, p.State, p.Trust)).ToList();

    /// <summary>Ids of the commands a plugin registered via
    /// <see cref="IPluginBuilder.AddCommand{TCommand,TIn,TOut}"/> — the CLI help surface.</summary>
    public IReadOnlyList<CommandId> CommandIds(PluginId id) =>
        _plugins.First(p => p.Id == id).Builder.Commands.Keys.ToList();

    /// <summary>The derived declaration of every command a plugin registered — the data the
    /// surface parses and renders from.</summary>
    public IReadOnlyList<CommandDeclaration> Declarations(PluginId id) =>
        _plugins.First(p => p.Id == id).Builder.Commands.Values.Select(r => r.Declaration).ToList();

    /// <summary>The declaration and strong input/output types of one command; throws
    /// <see cref="CommandResolutionException"/> when the plugin registered no such command.</summary>
    public CommandDescriptor CommandDescriptor(PluginId id, CommandId commandId)
    {
        var plugin = _plugins.First(p => p.Id == id);
        if (!plugin.Builder.Commands.TryGetValue(commandId, out var registration))
            throw new CommandResolutionException(commandId, plugin.Builder.Commands.Keys);
        return new CommandDescriptor(registration.Declaration, registration.TIn, registration.TOut);
    }

    /// <summary>Dispatches a plugin-registered command whose input is boxed. The surface builds
    /// the input from the declaration; the command's <c>TIn</c>/<c>TOut</c> are invoked
    /// reflectively. Returns the untyped result.</summary>
    public Task<object?> DispatchObjectAsync(
        PluginId source, CommandId id, object input, CancellationToken ct = default)
        => _dispatcher.DispatchObjectAsync(source, id, input, ct);

    /// <summary>Completes a command parameter against its declared <see cref="ICompletionSource"/>.
    /// Unknown command, missing completer or unresolvable provider yields an empty list.</summary>
    public Task<IReadOnlyList<string>> CompleteAsync(
        PluginId source, CommandId id, string paramName, string prefix, CancellationToken ct = default)
        => _dispatcher.CompleteAsync(source, id, paramName, prefix, ct);

    /// <summary>Completes a command parameter with what a caller has already read off the command
    /// line, keyed by wire name. The source sees only the keys its parameter declared as
    /// dependencies, so the caller can hand over the whole line without knowing what any one
    /// completer wants. Unknown command, missing completer or unresolvable provider yields an
    /// empty list.</summary>
    /// <remarks>The token is not optional here on purpose: with a default it would make the
    /// four-argument call ambiguous against the overload above, and the error would land on the
    /// caller rather than here.</remarks>
    public Task<IReadOnlyList<string>> CompleteAsync(
        PluginId source, CommandId id, string paramName, string prefix,
        IReadOnlyDictionary<string, object?>? typed, CancellationToken ct)
        => _dispatcher.CompleteAsync(source, id, paramName, prefix, typed, ct);

    /// <summary>Dispatches a plugin-registered command. <paramref name="source"/> is the plugin
    /// whose command registry is consulted; the command activates through that plugin's private
    /// container and runs with an execution context bound to it. The broker does not swallow
    /// command errors — a plugin command owns its failures.</summary>
    public Task<TOut> DispatchAsync<TIn, TOut>(
        PluginId source, CommandId id, TIn input, CancellationToken ct = default)
        => _dispatcher.DispatchAsync<TIn, TOut>(source, id, input, ct);

    /// <summary>A plugin's private container.</summary>

    /// <summary>Verdicts for a plugin's contributions. Basis for <c>rl plugins doctor</c>.</summary>
    public IReadOnlyList<ContributionStatus> Diagnostics(PluginId id) => _diagnostics[id];

    /// <summary>Records that the user granted <paramref name="permission"/> to
    /// <paramref name="plugin"/>. Only a user decision reaches here: a right is derived from neither
    /// package name, signature, nor history.</summary>
    /// <param name="plugin">Who was granted.</param>
    /// <param name="permission">What was granted.</param>
    public void Grant(PluginId plugin, PermissionId permission)
    {
        if (!_granted.TryGetValue(plugin, out var set))
            _granted[plugin] = set = new HashSet<PermissionId>();
        set.Add(permission);
    }

    /// <summary>Revokes a previously granted permission. A right that cannot be taken back is not a
    /// right, it is a transfer.</summary>
    /// <param name="plugin">Whose grant to revoke.</param>
    /// <param name="permission">Which grant to revoke.</param>
    public void Revoke(PluginId plugin, PermissionId permission)
    {
        if (_granted.TryGetValue(plugin, out var set))
            set.Remove(permission);
    }

    /// <summary>Whether <paramref name="plugin"/> currently holds <paramref name="permission"/>.
    /// Denied unless explicitly granted.</summary>
    /// <param name="plugin">Who is asking.</param>
    /// <param name="permission">What is being asked for.</param>
    /// <returns>True only when the user granted it and has not revoked it.</returns>
    public bool IsGranted(PluginId plugin, PermissionId permission) =>
        _granted.TryGetValue(plugin, out var set) && set.Contains(permission);

    /// <summary>How many consecutive activation failures quarantine a plugin. Three is enough to
    /// rule out a transient fault and few enough that a broken plugin cannot hammer the broker on
    /// every reconciliation.</summary>
    public const int QuarantineThreshold = 3;

    /// <summary>Retries a plugin whose activation failed. This is the only automatic path back from
    /// <see cref="PluginState.Failed"/>: reconciliation deliberately does not retry on its own, so a
    /// failing plugin cannot turn every ApplyAsync into an activation loop.</summary>
    /// <param name="id">The plugin to retry.</param>
    /// <param name="ct">Cancellation.</param>
    public Task RetryAsync(PluginId id, CancellationToken ct = default)
    {
        var plugin = _plugins.First(p => p.Id == id);

        if (plugin.State == PluginState.Quarantined)
            throw new InvalidOperationException(
                $"plugin {id.Value} is quarantined after {QuarantineThreshold} consecutive " +
                "activation failures; lifting quarantine is a person's decision " +
                "(LiftQuarantine), not a retry");

        return plugin.State == PluginState.Failed
            ? ActivatePluginAsync(plugin, ct)
            : Task.CompletedTask;
    }

    /// <summary>Lifts quarantine: the deliberate, person-made decision to let a quarantined plugin
    /// be enabled again. Returns the plugin to <see cref="PluginState.Disabled"/> and clears the
    /// failure count; the next ApplyAsync that names it will activate it. A no-op for a plugin that
    /// is not quarantined, like <see cref="Revoke"/> on a permission never granted.</summary>
    /// <param name="id">The plugin to release.</param>
    public void LiftQuarantine(PluginId id)
    {
        var plugin = _plugins.First(p => p.Id == id);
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
            _diagnostics[source].Add(new(id, source, ContributionVerdict.UnknownToHost,
                "no extension point is declared for this id"));
            return NoopDisposable.Instance;
        }

        if (state.ContributionType != typeof(TContribution))
        {
            _diagnostics[source].Add(new(id, source, ContributionVerdict.Misconfigured,
                $"contribution type {typeof(TContribution).Name} != declared {state.ContributionType.Name}"));
            return NoopDisposable.Instance;
        }

        var sourcePlugin = _plugins.First(p => p.Id == source);
        if (state.Policy.MinimumTrust > sourcePlugin.Trust)
        {
            _diagnostics[source].Add(new(id, source, ContributionVerdict.DeniedByTrust,
                $"trust {sourcePlugin.Trust} is below the point's minimum {state.Policy.MinimumTrust}"));
            return NoopDisposable.Instance;
        }

        var entry = new ContributionEntry
        {
            Boxed = Box(state.ContributionType, contribution!, source, meta ?? new ContributionMeta()),
            Source = source,
        };
        state.DynamicEntries.Add(entry);
        return new RevokeHandle(state, entry);
    }

    internal Task Publish<TEvent>(PluginId plugin, TEvent evt, CancellationToken ct) where TEvent : class
        => _events.PublishAsync(evt, ct);

    internal IDisposable SubscribeEvents<TEvent>(PluginId plugin, Func<TEvent, CancellationToken, Task> handler)
        where TEvent : class
    {
        var owner = _plugins.First(p => p.Id == plugin);
        var handle = _events.Subscribe(handler);
        owner.Subscriptions.Add(handle);
        return new UnsubscribeHandle(owner, handle);
    }

    private async Task EnsureResolvedAsync(CancellationToken ct)
    {
        if (_configured)
            return;

        // Phase 1 — synchronous registration, no side effects.
        foreach (var plugin in _plugins)
        {
            plugin.Plugin.Configure(plugin.Builder);
            plugin.State = PluginState.Resolved;
        }

        // Build per-plugin containers and populate the shared export registry.
        foreach (var plugin in _plugins)
        {
            foreach (var (type, factory) in plugin.Builder.Exports)
            {
                if (!_exports.TryGetValue(type, out var entries))
                {
                    entries = new List<ExportEntry>();
                    _exports[type] = entries;
                }

                entries.Add(new ExportEntry(factory, plugin.Id));
                plugin.Builder.Services.AddTransient(type, sp => factory(sp));
            }

            plugin.Container = plugin.Builder.Services.BuildServiceProvider();
        }

        // Register component definitions into the migration-aware store.
        foreach (var plugin in _plugins)
            foreach (var component in plugin.Builder.Components)
                _store.Register(component);

        // Declare points (first declaration of an id wins the policy).
        foreach (var plugin in _plugins)
            foreach (var (id, policy, contributionType) in plugin.Builder.DeclaredExtensionPoints)
                if (!_extensionPoints.ContainsKey(id))
                    _extensionPoints[id] = new ExtensionPointState
                    {
                        Id = id,
                        ContributionType = contributionType,
                        Policy = policy,
                        DeclaredBy = plugin.Id,
                    };

        // Collect contributions; an id nobody declared surfaces as UnknownToHost, never an exception.
        // Pending is retained so reconciliation can rebuild static entries on re-enable.
        foreach (var plugin in _plugins)
            foreach (var (id, pending) in plugin.Builder.StaticContributions)
            {
                if (_extensionPoints.TryGetValue(id, out var state))
                {
                    pending.Order = ++_order;
                    state.Pending.Add(pending);
                }
                else
                {
                    _diagnostics[plugin.Id].Add(new(id, plugin.Id, ContributionVerdict.UnknownToHost,
                        "no extension point is declared for this id"));
                }
            }

        // Wire imports and fail Required ones before activation.
        foreach (var plugin in _plugins)
        {
            foreach (var import in plugin.Builder.Imports)
            {
                import.SetResolver(() => ResolveService(import.ServiceType, plugin.Container!));
                if (import.Policy == ImportPolicy.Required && !import.IsResolvable)
                {
                    plugin.State = PluginState.Failed;
                    _diagnostics[plugin.Id].Add(new(
                        new ExtensionPointId("re.import"), plugin.Id, ContributionVerdict.Misconfigured,
                        $"required import of {import.ServiceType} is unavailable"));
                }
            }
        }

        _configured = true;
    }

    private async Task ActivatePluginAsync(RegisteredPlugin plugin, CancellationToken ct)
    {
        var context = new ActivationContext(this, plugin, _logger);
        plugin.Context = context;
        plugin.State = PluginState.Activating;
        plugin.RenewLifetime();
        try
        {
            await plugin.Plugin.ActivateAsync(context, ct);
            plugin.State = PluginState.Active;
            _enabled.Add(plugin.Id);
            _activationFailures.Remove(plugin.Id);
            await ReconcilePointsAsync(ct);
        }
        catch (Exception ex)
        {
            // Rollback: an activation may subscribe and contribute before it fails, and those live on
            // shared state the plugin no longer controls — the bus serves its handler and the points
            // serve its entries long after the attempt died. Deactivation cannot clean this up (it
            // only reaches enabled plugins), so the failed attempt would stay live and duplicate on
            // every retry. What a failed attempt registered, the failed attempt loses.
            WithdrawRuntimeState(plugin);

            plugin.State = PluginState.Failed;
            _logger.LogError(ex, "Plugin {Id} failed to activate", plugin.Id.Value);

            // The circuit breaker. Failed means one bad attempt and stays retryable — a failure can
            // be transient, and one bad attempt must not exile a plugin. After enough consecutive
            // failures the broker stops trying on its own: the state becomes Quarantined, ApplyAsync
            // no longer reaches it, and only LiftQuarantine (a person's decision) lets it back.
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
        await ReconcilePointsAsync(ct);
    }

    /// <summary>Withdraws a plugin's runtime footprint: its lifetime token fires, its event
    /// subscriptions come off the shared bus, its dynamic contributions leave their points.
    /// Shared by deactivation and the rollback of a failed activation — afterwards the plugin is
    /// not live, whatever state it lands in.</summary>
    private void WithdrawRuntimeState(RegisteredPlugin plugin)
    {
        plugin.CancelLifetime();

        foreach (var subscription in plugin.Subscriptions.ToList())
            subscription.Dispose();
        plugin.Subscriptions.Clear();

        // Drop the plugin's runtime contributions; static ones are rebuilt by reconciliation.
        foreach (var state in _extensionPoints.Values)
            state.DynamicEntries.RemoveAll(e => e.Source == plugin.Id);
    }

    /// <summary>Rebuilds every extension point's static contributions from the currently enabled
    /// set, regenerating diagnostic verdicts in the process. Dynamic (runtime) contributions are
    /// untouched. Async because an <see cref="OnConflict.AskUser"/> point may have to ask a person
    /// before it knows who wins.</summary>
    private async Task ReconcilePointsAsync(CancellationToken ct)
    {
        foreach (var state in _extensionPoints.Values)
        {
            foreach (var plug in _plugins)
                _diagnostics[plug.Id].RemoveAll(s => s.Point == state.Id);
            await ResolveExtensionPointAsync(state, ct);
        }
    }

    private async Task ResolveExtensionPointAsync(ExtensionPointState state, CancellationToken ct)
    {
        // Trust gate — checked at activation/resolve, not scan.
        var eligible = new List<PendingContribution>();
        foreach (var pending in state.Pending.Where(p => _enabled.Contains(p.Source)))
        {
            var sourcePlugin = _plugins.First(p => p.Id == pending.Source);
            if (state.Policy.MinimumTrust > sourcePlugin.Trust)
            {
                _diagnostics[pending.Source].Add(new(state.Id, pending.Source,
                    ContributionVerdict.DeniedByTrust,
                    $"trust {sourcePlugin.Trust} is below the point's minimum {state.Policy.MinimumTrust}"));
                continue;
            }

            eligible.Add(pending);
        }

        var ordered = state.Policy.Ordering switch
        {
            Ordering.Priority => eligible.OrderByDescending(p => p.Meta.Priority).ThenBy(p => p.Order),
            Ordering.DeclarationOrder => eligible.OrderBy(p => p.Order),
            _ => (IEnumerable<PendingContribution>)eligible,
        };
        var sequence = ordered.ToList();

        List<PendingContribution> honored;
        if (state.Policy.Cardinality == Cardinality.Many)
        {
            honored = sequence;
            foreach (var pending in honored)
                _diagnostics[pending.Source].Add(new(state.Id, pending.Source, ContributionVerdict.Honored, null));
        }
        else
        {
            if (sequence.Count <= 1)
            {
                honored = sequence;
                foreach (var pending in honored)
                    _diagnostics[pending.Source].Add(new(state.Id, pending.Source, ContributionVerdict.Honored, null));
            }
            else
            {
                // Cardinality.One with several candidates.
                if (state.Policy.Conflict == OnConflict.AllHonored)
                {
                    honored = new List<PendingContribution> { sequence[0] };
                    _diagnostics[sequence[0].Source].Add(
                        new(state.Id, sequence[0].Source, ContributionVerdict.Honored, null));
                    foreach (var pending in sequence.Skip(1))
                        _diagnostics[pending.Source].Add(
                            new(state.Id, pending.Source, ContributionVerdict.Superseded,
                                "superseded by a higher-priority winner on a single slot"));
                }
                else if (state.Policy.Conflict == OnConflict.AskUser && _conflictDemand is not null)
                {
                    // The broker authors the question — point and candidates, nothing else — and the
                    // channel answers. No answer, or an answer naming nobody in the slot, is treated
                    // as no answer rather than as a default: choosing on a person's behalf is not a
                    // degradation of asking, it is its opposite.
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
                        _diagnostics[picked.Source].Add(
                            new(state.Id, picked.Source, ContributionVerdict.Honored,
                                "the user chose this contribution for the single slot"));
                        foreach (var pending in sequence.Where(p => p != picked))
                            _diagnostics[pending.Source].Add(
                                new(state.Id, pending.Source, ContributionVerdict.Superseded,
                                    $"superseded: the user chose {picked.Source.Value} for this slot"));
                    }
                    else
                    {
                        honored = new List<PendingContribution>();
                        foreach (var pending in sequence)
                            _diagnostics[pending.Source].Add(new(state.Id, pending.Source,
                                ContributionVerdict.Conflicted,
                                "the choice question went unanswered, so the slot yields nothing"));
                    }
                }
                else
                {
                    // Fail, or AskUser with no channel: a headless run must never block on a
                    // question nobody can hear.
                    honored = new List<PendingContribution>();
                    foreach (var pending in sequence)
                        _diagnostics[pending.Source].Add(new(state.Id, pending.Source,
                            ContributionVerdict.Conflicted,
                            "several contributions compete for a single slot"));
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
            });
        }
    }

    private IServiceProvider Container(PluginId id) => _plugins.First(p => p.Id == id).Container!;

    internal RegisteredPlugin Plugin(PluginId id) => _plugins.First(p => p.Id == id);

    internal ILogger PluginLogger(PluginId id) => _logger;

    private object? ResolveService(Type serviceType, IServiceProvider container)
    {
        if (container.GetService(serviceType) is { } own)
            return own;

        if (_exports.TryGetValue(serviceType, out var entries))
            foreach (var entry in entries)
                if (entry.Factory(container) is { } value)
                    return value;

        return null;
    }

    private static object Box(Type contributionType, object value, PluginId source, ContributionMeta meta)
    {
        var ctor = typeof(Contribution<>).MakeGenericType(contributionType).GetConstructors().Single();
        return ctor.Invoke(new[] { value!, source, meta })!;
    }

    private sealed record ExportEntry(Func<IServiceProvider, object> Factory, PluginId Source);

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