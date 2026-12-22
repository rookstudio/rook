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

    /// <summary>Loader-assigned module provenance; null for host-registered plugins.</summary>
    public ModuleOrigin? Origin { get; init; }

    public required PluginBuilder Builder { get; set; }

    public required PluginEvents Events { get; init; }

    public PluginState State { get; set; }

    public IServiceProvider? Container { get; set; }

    public ActivationContext? Context { get; set; }

    /// <summary>Handles returned by the shared bus for this plugin's subscriptions; disposed and
    /// cleared on deactivation.</summary>
    public List<IDisposable> Subscriptions { get; } = new();

    /// <summary>Provider-style handles attached to this plugin's lifecycle. The host suspends
    /// them on deactivation or failed activation and resumes them on the next success; it never
    /// disposes them, so an unloaded generation keeps its own cleanup path.</summary>
    public List<IPluginAttachment> Attachments { get; } = new();

    private CancellationTokenSource _lifecycleCts = new();

    public CancellationToken Lifetime => _lifecycleCts.Token;

    public void CancelLifetime() => _lifecycleCts.Cancel();

    /// <summary>Starts a fresh lifetime for a new activation attempt: a re-enabled or retried
    /// plugin must not inherit a token that already fired.</summary>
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

    /// <summary>The declared contract reference; null for a legacy CLR extension point.</summary>
    public ExtensionPointContract? Contract { get; init; }

    /// <summary>The declared bounded operation list for a contract point; empty for legacy points.</summary>
    public IReadOnlyList<string> Operations { get; init; } = [];

    /// <summary>True when this point uses the bounded JSON contract lane.</summary>
    public bool IsContract => Contract is not null;

    public List<PendingContribution> Pending { get; } = new();

    /// <summary>Contributions resolved from <see cref="Pending"/> for the currently enabled set,
    /// rebuildable on every reconciliation.</summary>
    public List<ContributionEntry> StaticEntries { get; } = new();

    /// <summary>Runtime contributions added via <c>Contribute</c> during activation; kept across
    /// reconciliations and revoked per plugin on deactivation.</summary>
    public List<ContributionEntry> DynamicEntries { get; } = new();

    /// <summary>The point-level outcome from the latest resolution.</summary>
    public ExtensionPointStatus Status { get; set; } = ExtensionPointStatus.Ready;

    /// <summary>Verdicts recorded for this point in the latest resolution.</summary>
    public List<ContributionStatus> Verdicts { get; } = new();

    /// <summary>Refusals produced by runtime contributions. They survive static reconciliation
    /// until the source plugin is deactivated, so a refused dynamic contribution is not erased by
    /// the next activation pass.</summary>
    public List<ContributionStatus> RuntimeVerdicts { get; } = new();

    /// <summary>Verdicts for static declarations that never entered <see cref="Pending"/> (for
    /// example a wrong contribution type). They are re-added on every reconciliation because the
    /// diagnostics list is rebuilt per point.</summary>
    public List<ContributionStatus> StaticVerdicts { get; } = new();
}

/// <summary>A contribution awaiting resolve; either a value or a lazy factory.</summary>
internal sealed class PendingContribution
{
    public required PluginId Source { get; init; }

    public ContributionMeta Meta { get; init; } = new ContributionMeta();

    public int Order { get; set; }

    public object? Value { get; init; }

    public Func<IServiceProvider, object>? Factory { get; init; }

    /// <summary>Stable broker-assigned contribution id for contract contributions; null for
    /// legacy CLR contributions.</summary>
    public string? ContributionId { get; set; }
}

/// <summary>A materialized, honored contribution in a live point.</summary>
internal sealed class ContributionEntry
{
    public required object Boxed { get; init; }

    public required PluginId Source { get; init; }

    /// <summary>Stable broker-assigned contribution id for contract contributions.</summary>
    public string? ContributionId { get; init; }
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

    public ExtensionPointStatus Status => _state.Status;

    public IReadOnlyList<ContributionStatus> Verdicts => _state.Verdicts;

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