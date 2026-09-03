using Re.Abi;

namespace Re.Host;

/// <summary>A plugin tracked by the broker, with its per-instance state, lifetime token, event
/// view and active subscriptions.</summary>
internal sealed class RegisteredPlugin
{
    public required IPlugin Plugin { get; init; }

    public required PluginId Id { get; init; }

    public required string Version { get; init; }

    public required TrustLevel Trust { get; init; }

    public required PluginBuilder Builder { get; init; }

    public required PluginEvents Events { get; init; }

    public PluginState State { get; set; }

    public IServiceProvider? Container { get; set; }

    public ActivationContext? Context { get; set; }

    /// <summary>Handles returned by the shared bus for this plugin's subscriptions; disposed and
    /// cleared on deactivation.</summary>
    public List<IDisposable> Subscriptions { get; } = new();

    private CancellationTokenSource _lifecycleCts = new();

    public CancellationToken Lifetime => _lifecycleCts.Token;

    public void CancelLifetime() => _lifecycleCts.Cancel();

    /// <summary>Starts a fresh lifetime for a new activation attempt. A plugin re-enabled after a
    /// deactivation must not inherit a token that already fired, and a retried failure must not
    /// inherit the token its own failed attempt burned: the token describes THIS attempt.</summary>
    public void RenewLifetime()
    {
        _lifecycleCts.Cancel();
        _lifecycleCts.Dispose();
        _lifecycleCts = new CancellationTokenSource();
    }
}

/// <summary>Resolved state of a declared extension point.</summary>
internal sealed class ExtensionPointState
{
    public required ExtensionPointId Id { get; init; }

    public required Type ContributionType { get; init; }

    public required ExtensionPointPolicy Policy { get; init; }

    public required PluginId DeclaredBy { get; init; }

    public List<PendingContribution> Pending { get; } = new();

    /// <summary>Contributions resolved from <see cref="Pending"/> for the currently enabled set,
    /// rebuildable on every reconciliation.</summary>
    public List<ContributionEntry> StaticEntries { get; } = new();

    /// <summary>Runtime contributions added via <c>Contribute</c> during activation; kept across
    /// reconciliations and revoked per plugin on deactivation.</summary>
    public List<ContributionEntry> DynamicEntries { get; } = new();
}

/// <summary>A contribution awaiting resolve; either a value or a lazy factory.</summary>
internal sealed class PendingContribution
{
    public required PluginId Source { get; init; }

    public ContributionMeta Meta { get; init; } = new ContributionMeta();

    public int Order { get; set; }

    public object? Value { get; init; }

    public Func<IServiceProvider, object>? Factory { get; init; }
}

/// <summary>A materialized, honored contribution in a live point.</summary>
internal sealed class ContributionEntry
{
    public required object Boxed { get; init; }

    public required PluginId Source { get; init; }
}

/// <summary>Live, resolved view of an extension point for host-side callers and plugins.</summary>
internal sealed class LiveExtensionPoint<TContribution> : IExtensionPoint<TContribution>
{
    private readonly ExtensionPointState _state;

    public LiveExtensionPoint(ExtensionPointState state) => _state = state;

    public ExtensionPointId Id => _state.Id;

    public IReadOnlyList<Contribution<TContribution>> Contributions =>
        _state.StaticEntries.Concat(_state.DynamicEntries)
            .Select(e => (Contribution<TContribution>)e.Boxed).ToList();

    public bool TryGetSingle(out Contribution<TContribution>? only)
    {
        var all = _state.StaticEntries.Concat(_state.DynamicEntries).ToList();
        if (all.Count == 1)
        {
            only = (Contribution<TContribution>)all[0].Boxed;
            return true;
        }

        only = null;
        return false;
    }
}