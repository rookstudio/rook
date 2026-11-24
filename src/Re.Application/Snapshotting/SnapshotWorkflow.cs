using Re.Abi;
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
    private readonly PluginHost _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>Asks the selected ecosystem what a snapshot of the subject would cover.</summary>
    public async Task<SnapshotDescription> DescribeAsync(SnapshotTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);

        var contributions = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Where(item => item.Value.Aspects.Contains(Aspects.Snapshotable))
            .ToArray();
        if (contributions.Length == 0)
            throw new InvalidOperationException(
                "no installed ecosystem claims the snapshot verb, so there is nothing to describe");

        var candidates = target.Kind is null
            ? contributions
            : contributions.Where(item => string.Equals(
                item.Value.Kind, target.Kind, StringComparison.Ordinal)).ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException(
                $"no installed ecosystem declares the kind '{target.Kind}' snapshotable "
                + "(installed: "
                + string.Join(", ", contributions.Select(item => $"'{item.Value.Kind}'")) + ")");
        if (candidates.Length > 1)
            throw new InvalidOperationException(
                "several installed ecosystems claim the snapshot verb ("
                + string.Join(", ", candidates.Select(item => $"'{item.Value.Kind}' from "
                    + $"'{item.Source.Value}'"))
                + "); name one unambiguous kind with --kind so the snapshot is never chosen by "
                + "registration order");

        var selected = candidates[0];
        var services = _host.Services(selected.Source);
        if (services.GetService(typeof(ISnapshotable)) is not ISnapshotable describer)
            throw new InvalidOperationException(
                $"ecosystem '{selected.Source.Value}' declares '{selected.Value.Kind}' snapshotable "
                + "but exports no snapshot describer");

        var subject = new EntityRef(selected.Value.Kind, target.Subject);
        var plan = await describer.DescribeAsync(subject, ct).ConfigureAwait(false);
        return new SnapshotDescription(subject, selected.Source, plan);
    }
}
