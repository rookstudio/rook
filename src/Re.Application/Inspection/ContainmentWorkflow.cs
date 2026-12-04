using Re.Abi;
using Re.Application.SubjectRouting;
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
    private static readonly SubjectRouteNaming Naming = new(
        CodePrefix: "containment",
        NoProvider: "no installed ecosystem describes storage boundaries, so there is nothing to inspect",
        UnknownKindLead: "no installed ecosystem declares the kind",
        UnknownKindSuffix: " with storage boundaries",
        AmbiguousLead: "several installed ecosystems describe storage boundaries",
        AmbiguousTail: "name one unambiguous kind with --kind so containment is never chosen by registration order",
        MissingExportNoun: "storage-boundary provider",
        MissingExportCode: "missing-storage");

    private readonly SubjectRouter _router = new(host ?? throw new ArgumentNullException(nameof(host)));

    /// <summary>Asks the selected ecosystem for the subject's writable roots and sealed subtrees.</summary>
    public async Task<ContainmentDescription> DescribeAsync(
        ContainmentTarget target,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);

        var route = _router.Resolve<IStorageBoundaryProvider>(
            target.Subject, target.Kind, aspect: null, naming: Naming);
        if (route.Refusal is { } refusal)
            throw refusal.AsException();

        var resolved = route.Route!;
        var boundaries = await resolved.Service.DescribeAsync(resolved.Subject, ct)
            .ConfigureAwait(false);
        return new ContainmentDescription(resolved.Subject, resolved.Source, boundaries);
    }
}
