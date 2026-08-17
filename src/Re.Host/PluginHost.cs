using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.Host;

/// <summary>The extension-point broker. Registers plugins, resolves contributions against
/// per-point policy and trust, activates plugins, and serves diagnostics. Re.Host is internal to
/// the platform — plugins never reference it.</summary>
public sealed class PluginHost
{
    private readonly IStore _store;
    private readonly IEvents _events;
    private readonly IJobs _jobs;
    private readonly ISecretVault _secrets;
    private readonly ILogger _logger;
    private readonly List<RegisteredPlugin> _plugins = new();
    private readonly Dictionary<ExtensionPointId, ExtensionPointState> _extensionPoints = new();
    private readonly Dictionary<PluginId, List<ContributionStatus>> _diagnostics = new();
    private readonly Dictionary<Type, List<ExportEntry>> _exports = new();
    private int _order;

    internal IStore Store => _store;
    internal IEvents Events => _events;
    internal IJobs Jobs => _jobs;
    internal ISecretVault Secrets => _secrets;

    /// <summary>Creates a broker over externally-provided platform services. Real implementations
    /// arrive in a later plan; <c>Re.Testing</c> supplies in-memory ones.</summary>
    public PluginHost(
        IStore store, IEvents events, IJobs jobs, ISecretVault secrets, ILogger? logger = null)
    {
        _store = store;
        _events = events;
        _jobs = jobs;
        _secrets = secrets;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>Registers a plugin with a trust tier. In v0 the plugin id is derived from its CLR
    /// type; the production manifest (§6 of the design doc) will supply id and version.</summary>
    public void AddPlugin(IPlugin plugin, TrustLevel trust)
    {
        var id = new PluginId(plugin.GetType().FullName ?? plugin.GetType().Name);
        var version = plugin.GetType().Assembly.GetName().Version?.ToString() ?? "0.0.0";
        var builder = new PluginBuilder(id);
        _plugins.Add(new RegisteredPlugin
        {
            Plugin = plugin,
            Id = id,
            Version = version,
            Trust = trust,
            State = PluginState.Discovered,
            Builder = builder,
        });
        _diagnostics[id] = new List<ContributionStatus>();
    }

    /// <summary>Runs the three build phases: Configure for every plugin, resolve of all extension
    /// points (policy + trust + conflicts) and required imports, then activate each resolved
    /// plugin.</summary>
    public async Task BuildAsync(CancellationToken ct)
    {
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

        // Phase 2 — resolve. Declare points (first declaration of an id wins the policy).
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

        foreach (var state in _extensionPoints.Values)
            ResolveExtensionPoint(state);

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

        // Phase 3 — activate every plugin that survived resolve.
        foreach (var plugin in _plugins)
        {
            if (plugin.State == PluginState.Failed)
                continue;

            var context = new ActivationContext(this, plugin, _logger);
            plugin.Context = context;
            plugin.State = PluginState.Activating;
            try
            {
                await plugin.Plugin.ActivateAsync(context, ct);
                plugin.State = PluginState.Active;
            }
            catch (Exception ex)
            {
                plugin.State = PluginState.Failed;
                _logger.LogError(ex, "Plugin {Id} failed to activate", plugin.Id.Value);
            }
        }
    }

    /// <summary>Deactivates every active plugin and withdraws all of their contributions (static
    /// and dynamic), so points they populated go empty.</summary>
    public async Task DeactivateAsync(CancellationToken ct)
    {
        var active = _plugins.Where(p => p.State == PluginState.Active).ToList();
        var deactivatedIds = new HashSet<PluginId>(active.Select(p => p.Id));

        foreach (var plugin in active)
        {
            try
            {
                await plugin.Plugin.DeactivateAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Plugin {Id} failed to deactivate", plugin.Id.Value);
            }

            plugin.CancelLifetime();
            plugin.State = PluginState.Disabled;
        }

        foreach (var state in _extensionPoints.Values)
            state.Entries.RemoveAll(e => deactivatedIds.Contains(e.Source));
    }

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

    /// <summary>A plugin's private container.</summary>
    public IServiceProvider Services(PluginId id) =>
        _plugins.First(p => p.Id == id).Container!;

    /// <summary>Verdicts for a plugin's contributions. Basis for <c>rl plugins doctor</c>.</summary>
    public IReadOnlyList<ContributionStatus> Diagnostics(PluginId id) => _diagnostics[id];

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
        state.Entries.Add(entry);
        return new RevokeHandle(state, entry);
    }

    private void ResolveExtensionPoint(ExtensionPointState state)
    {
        // Trust gate — checked at activation/resolve, not scan.
        var eligible = new List<PendingContribution>();
        foreach (var pending in state.Pending)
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
                // Cardinality.One with several candidates. AskUser has no UI in v0 -> behaves as Fail.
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
                else
                {
                    honored = new List<PendingContribution>();
                    foreach (var pending in sequence)
                        _diagnostics[pending.Source].Add(new(state.Id, pending.Source,
                            ContributionVerdict.Conflicted,
                            "several contributions compete for a single slot"));
                }
            }
        }

        // Materialize honored contributions into the live entries.
        foreach (var pending in honored)
        {
            var value = pending.Factory is null
                ? pending.Value
                : pending.Factory(Container(pending.Source));
            var entry = new ContributionEntry
            {
                Boxed = Box(state.ContributionType, value!, pending.Source, pending.Meta),
                Source = pending.Source,
            };
            state.Entries.Add(entry);
        }

        state.Pending.Clear();
    }

    private IServiceProvider Container(PluginId id) => _plugins.First(p => p.Id == id).Container!;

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

        public void Dispose() => _state.Entries.Remove(_entry);
    }
}