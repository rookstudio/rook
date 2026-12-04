using Re.Abi;
using Re.Application.SubjectRouting;
using Re.Host;
using Re.Vocab.Core;

namespace Re.Application.Snapshotting;

/// <summary>One subject whose snapshot coverage is requested; the kind is required only when
/// several installed ecosystems claim the verb.</summary>
public sealed record SnapshotTarget(string Subject, string? Kind = null);

/// <summary>The ecosystem that was selected and the plan it described.</summary>
public sealed record SnapshotDescription(EntityRef Subject, PluginId Source, SnapshotPlan Plan);

/// <summary>Routes a snapshot description request by the snapshotable verb, so a surface never
/// chooses an ecosystem by registration order and a kind that does not claim the verb is never
/// offered.</summary>
public sealed class SnapshotWorkflow(PluginHost host)
{
    private static readonly SubjectRouteNaming Naming = new(
        CodePrefix: "snapshot",
        NoProvider: "no installed ecosystem claims the snapshot verb, so there is nothing to describe",
        UnknownKindLead: "no installed ecosystem declares the kind",
        UnknownKindSuffix: " snapshotable",
        AmbiguousLead: "several installed ecosystems claim the snapshot verb",
        AmbiguousTail: "name one unambiguous kind with --kind so the snapshot is never chosen by registration order",
        MissingExportNoun: "snapshot describer",
        DeclaredAs: "snapshotable");

    private readonly SubjectRouter _router = new(host ?? throw new ArgumentNullException(nameof(host)));

    /// <summary>Asks the selected ecosystem what a snapshot of the subject would cover.</summary>
    public async Task<SnapshotDescription> DescribeAsync(SnapshotTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);

        var route = _router.Resolve<ISnapshotable>(
            target.Subject, target.Kind, Aspects.Snapshotable, Naming);
        if (route.Refusal is { } refusal)
            throw refusal.AsException();

        var resolved = route.Route!;
        var plan = await resolved.Service.DescribeAsync(resolved.Subject, ct).ConfigureAwait(false);
        return new SnapshotDescription(resolved.Subject, resolved.Source, plan);
    }
}
