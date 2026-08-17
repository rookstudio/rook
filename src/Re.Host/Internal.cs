using Re.Abi;

namespace Re.Host;

/// <summary>A plugin tracked by the broker, with its per-instance state and lifetime token.</summary>
internal sealed class RegisteredPlugin
{
    public required IPlugin Plugin { get; init; }

    public required PluginId Id { get; init; }

    public required string Version { get; init; }

    public required TrustLevel Trust { get; init; }

    public PluginState State { get; set; }

    public required PluginBuilder Builder { get; init; }

    public IServiceProvider? Container { get; set; }

    public ActivationContext? Context { get; set; }

    private readonly CancellationTokenSource _lifecycleCts = new();

    public CancellationToken Lifetime => _lifecycleCts.Token;

    public void CancelLifetime() => _lifecycleCts.Cancel();
}

/// <summary>Resolved state of a declared extension point.</summary>
internal sealed class ExtensionPointState
{
    public required ExtensionPointId Id { get; init; }

    public required Type ContributionType { get; init; }

    public required ExtensionPointPolicy Policy { get; init; }

    public required PluginId DeclaredBy { get; init; }

    public List<PendingContribution> Pending { get; } = new();

    /// <summary>Honored contributions in final order, boxed as <c>Contribution&lt;T&gt;</c>.</summary>
    public List<ContributionEntry> Entries { get; } = new();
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
        _state.Entries.Select(e => (Contribution<TContribution>)e.Boxed).ToList();

    public bool TryGetSingle(out Contribution<TContribution>? only)
    {
        if (_state.Entries.Count == 1)
        {
            only = (Contribution<TContribution>)_state.Entries[0].Boxed;
            return true;
        }

        only = null;
        return false;
    }
}