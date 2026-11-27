using Re.Abi;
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
    private readonly PluginHost _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>Enumerates one unambiguous kind, or the only kind claiming the verb.</summary>
    public async Task<EnumerationResult> EnumerateAsync(
        string? kind,
        EnumerationRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var contributions = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Where(item => item.Value.Aspects.Contains(Aspects.Enumerable))
            .ToArray();
        if (contributions.Length == 0)
            throw new InvalidOperationException(
                "no installed ecosystem claims the enumerable verb");

        var candidates = kind is null
            ? contributions
            : contributions.Where(item => string.Equals(
                item.Value.Kind, kind, StringComparison.Ordinal)).ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException(
                $"no installed ecosystem declares the kind '{kind}' enumerable (installed: "
                + string.Join(", ", contributions.Select(item => $"'{item.Value.Kind}'")) + ")");
        if (candidates.Length > 1)
            throw new InvalidOperationException(
                "several installed ecosystems claim the enumerable verb; name one unambiguous "
                + "kind with --kind");

        var selected = candidates[0];
        var services = _host.Services(selected.Source);
        if (services.GetService(typeof(IEnumerableSubject)) is not IEnumerableSubject provider)
            throw new InvalidOperationException(
                $"ecosystem '{selected.Source.Value}' declares '{selected.Value.Kind}' enumerable "
                + "but exports no enumerable provider");

        var page = await provider.EnumerateAsync(request, ct).ConfigureAwait(false);
        return new EnumerationResult(selected.Value.Kind, selected.Source, page);
    }
}
