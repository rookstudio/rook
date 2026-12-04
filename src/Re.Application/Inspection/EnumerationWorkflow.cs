using Re.Abi;
using Re.Application.SubjectRouting;
using Re.Host;
using Re.Vocab.Core;

namespace Re.Application.Inspection;

/// <summary>The selected ecosystem and one page of its subjects.</summary>
public sealed record EnumerationResult(
    string Kind,
    PluginId Source,
    EnumerationPage Page);

/// <summary>Routes a generic list request through the enumerable aspect, so a new ecosystem needs
/// only its own provider and no new core command.</summary>
public sealed class EnumerationWorkflow(PluginHost host)
{
    private static readonly SubjectRouteNaming Naming = new(
        CodePrefix: "enumeration",
        NoProvider: "no installed ecosystem claims the enumerable verb",
        UnknownKindLead: "no installed ecosystem declares the kind",
        UnknownKindSuffix: " enumerable",
        AmbiguousLead: "several installed ecosystems claim the enumerable verb",
        AmbiguousTail: "name one unambiguous kind with --kind",
        AmbiguousDetails: false,
        MissingExportNoun: "enumerable provider",
        DeclaredAs: "enumerable");

    private readonly SubjectRouter _router = new(host ?? throw new ArgumentNullException(nameof(host)));

    /// <summary>Enumerates one unambiguous kind, or the only kind claiming the verb.</summary>
    public async Task<EnumerationResult> EnumerateAsync(
        string? kind,
        EnumerationRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var route = _router.Resolve<IEnumerableSubject>(
            null, kind, Aspects.Enumerable, Naming);
        if (route.Refusal is { } refusal)
            throw refusal.AsException();

        var resolved = route.Route!;
        var page = await resolved.Service.EnumerateAsync(request, ct).ConfigureAwait(false);
        return new EnumerationResult(resolved.Subject.Kind, resolved.Source, page);
    }
}
