using Re.Abi;
using Re.Host;
using Re.Vocab.Core;

namespace Re.Application.Inspection;

/// <summary>One subject whose storage boundary is requested; the kind is required only when several
/// installed ecosystems describe one.</summary>
public sealed record ContainmentTarget(string Subject, string? Kind = null);

/// <summary>The ecosystem that was selected and the storage it declared.</summary>
public sealed record ContainmentDescription(
    EntityRef Subject,
    PluginId Source,
    StorageBoundaryDeclaration Boundaries);

/// <summary>Routes a containment request by the storage-boundary port. Unlike the adjective verbs,
/// containment has no aspect claim to filter on; the provider's presence is the capability, so a
/// kind whose ecosystem exports none is never auto-selected.</summary>
public sealed class ContainmentWorkflow(PluginHost host)
{
    private readonly PluginHost _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>Asks the selected ecosystem for the subject's writable roots and sealed subtrees.</summary>
    public async Task<ContainmentDescription> DescribeAsync(
        ContainmentTarget target,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);

        var contributions = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Where(item => Provider(item.Source) is not null)
            .ToArray();
        if (contributions.Length == 0)
            throw new InvalidOperationException(
                "no installed ecosystem describes storage boundaries, so there is nothing to inspect");

        var candidates = target.Kind is null
            ? contributions
            : contributions.Where(item => string.Equals(
                item.Value.Kind, target.Kind, StringComparison.Ordinal)).ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException(
                $"no installed ecosystem declares the kind '{target.Kind}' with storage boundaries "
                + "(installed: "
                + string.Join(", ", contributions.Select(item => $"'{item.Value.Kind}'")) + ")");
        if (candidates.Length > 1)
            throw new InvalidOperationException(
                "several installed ecosystems describe storage boundaries ("
                + string.Join(", ", candidates.Select(item => $"'{item.Value.Kind}' from "
                    + $"'{item.Source.Value}'"))
                + "); name one unambiguous kind with --kind so containment is never chosen by "
                + "registration order");

        var selected = candidates[0];
        var provider = Provider(selected.Source)
            ?? throw new InvalidOperationException(
                $"ecosystem '{selected.Source.Value}' declares '{selected.Value.Kind}' but exports "
                + "no storage-boundary provider");
        var subject = new EntityRef(selected.Value.Kind, target.Subject);
        var boundaries = await provider.DescribeAsync(subject, ct).ConfigureAwait(false);
        return new ContainmentDescription(subject, selected.Source, boundaries);
    }

    private IStorageBoundaryProvider? Provider(PluginId source) =>
        _host.Services(source).GetService(typeof(IStorageBoundaryProvider))
            as IStorageBoundaryProvider;
}
