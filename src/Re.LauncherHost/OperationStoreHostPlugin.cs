using Re.Abi;
using Re.Application.Operations;

namespace Re.LauncherHost;

/// <summary>Registers the process-scoped durable component rows the daemon runtime writes. The
/// typed operation store uses <c>re.application/operation</c> and its idempotency index; the
/// legacy daemon wire still uses the two <c>re.daemon/*</c> kinds until Cut 3 removes it. This is
/// a host-owned plugin (via <c>InternalsVisibleTo</c>), so the daemon path never depends on a CLI
/// product plugin to register its store shapes.</summary>
internal sealed class OperationStoreHostPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.launcher.operations");

    public void Configure(IPluginBuilder builder)
    {
        builder.Component<StoredOperationRecord>();
        builder.Component<StoredOperationIdempotency>();
        builder.Component<ScheduledOperationDedupRecord>();
        builder.Component<DaemonOperationRecord>();
        builder.Component<DaemonCommandHistoryRecord>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Durable scheduled-window dedup key bound to the operation that satisfied it. Kept
/// independently from operation retention eviction so restarting after the ledger row was pruned
/// still refuses to duplicate a game/policy-revision/due-window scheduled update.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record ScheduledOperationDedupRecord
{
    public const string ComponentId = "re.launcher/scheduled-operation-dedup";
    public const int SchemaVersion = 1;

    public string Key { get; init; } = string.Empty;
    public string GameId { get; init; } = string.Empty;
    public string PolicyRevision { get; init; } = string.Empty;
    public string DueWindow { get; init; } = string.Empty;
    public string OperationId { get; init; } = string.Empty;
    public DateTimeOffset RecordedAt { get; init; }
}
