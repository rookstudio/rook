using Re.Abi;
using Re.Host;
using Re.Kernel;
using Re.Vocab.Core;

namespace Re.Application.SubjectRouting;

/// <summary>A typed routing refusal: a surface reads <see cref="Code"/> rather than matching an
/// exception message. <see cref="Next"/> names the command that resolves the refusal when one
/// exists.</summary>
internal sealed record SubjectRouteRefusal(string Code, string Message, string? Next = null)
{
    /// <summary>The existing exception shape for verbs whose public surface stays exception-based.</summary>
    public InvalidOperationException AsException() => new(Message);
}

/// <summary>The unique plugin that answers a verb for one subject, and the service it exports.</summary>
internal sealed record SubjectRoute<TService>(PluginId Source, EntityRef Subject, TService Service)
    where TService : class;

/// <summary>Either the unique route or the typed reason there is none.</summary>
internal sealed record SubjectRouteResult<TService>(
    SubjectRoute<TService>? Route,
    SubjectRouteRefusal? Refusal)
    where TService : class
{
    public static SubjectRouteResult<TService> Resolved(SubjectRoute<TService> route) => new(route, null);
    public static SubjectRouteResult<TService> Refused(SubjectRouteRefusal refusal) => new(null, refusal);
}

/// <summary>The verb-specific wording a route refusal carries. Selection and diagnostics are
/// shared; only the vocabulary a person reads differs between verbs.</summary>
internal sealed record SubjectRouteNaming(
    string CodePrefix,
    string NoProvider,
    string UnknownKindLead,
    string AmbiguousLead,
    string AmbiguousTail,
    string MissingExportNoun,
    string? UnknownKindSuffix = null,
    bool AmbiguousDetails = true,
    string? DeclaredAs = null,
    string? MissingExportHint = null,
    string MissingExportCode = "missing-export",
    string? NoProviderNext = null)
{
    public string DescribeUnknownKind(
        string kind,
        IReadOnlyList<Contribution<SubjectKindDeclaration>> installed) =>
        $"{UnknownKindLead} '{kind}'{UnknownKindSuffix} (installed: "
        + string.Join(", ", installed.Select(item => $"'{item.Value.Kind}'")) + ")";

    public string DescribeAmbiguity(
        IReadOnlyList<Contribution<SubjectKindDeclaration>> candidates)
    {
        var detail = string.Join(", ", candidates.Select(item =>
            $"'{item.Value.Kind}' from '{item.Source.Value}'"));
        return AmbiguousDetails
            ? $"{AmbiguousLead} ({detail}); {AmbiguousTail}"
            : $"{AmbiguousLead}; {AmbiguousTail}";
    }

    public string DescribeMissingExport(PluginId source, string kind) =>
        $"ecosystem '{source.Value}' declares '{kind}'"
        + (DeclaredAs is null ? string.Empty : $" {DeclaredAs}")
        + $" but exports no {MissingExportNoun}"
        + (MissingExportHint is null ? string.Empty : $"; {MissingExportHint}");
}

/// <summary>Resolves a subject kind/aspect to the one plugin that answers it and the service that
/// plugin exports. Every verb routes through here so registration order, ambiguity and a missing
/// export are diagnosed once, identically, instead of per workflow.</summary>
internal sealed class SubjectRouter(PluginHost host)
{
    private readonly PluginHost _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>Selects the unique contribution claiming <paramref name="aspect"/> (or exporting
    /// <typeparamref name="TService"/> when no aspect gates the verb), narrows by kind and, when
    /// <paramref name="source"/> is given, pins the already-selected plugin so a second service
    /// cannot come from a rival ecosystem. <paramref name="subject"/> is null for a verb that
    /// enumerates a kind rather than addressing one subject.</summary>
    public SubjectRouteResult<TService> Resolve<TService>(
        string? subject,
        string? kind,
        AspectId? aspect,
        SubjectRouteNaming naming,
        PluginId? source = null)
        where TService : class
    {
        if (subject is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(naming);

        var contributions = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Where(item => aspect is null
                ? _host.Services(item.Source).GetService(typeof(TService)) is TService
                : item.Value.Aspects.Contains(aspect.Value))
            .ToArray();
        if (contributions.Length == 0)
        {
            return SubjectRouteResult<TService>.Refused(new SubjectRouteRefusal(
                $"{naming.CodePrefix}.no-ecosystem",
                naming.NoProvider,
                naming.NoProviderNext));
        }

        if (source is { } selectedSource)
            contributions = contributions.Where(item => item.Source == selectedSource).ToArray();

        var candidates = kind is null
            ? contributions
            : contributions.Where(item => string.Equals(
                item.Value.Kind, kind, StringComparison.Ordinal)).ToArray();
        if (candidates.Length == 0)
        {
            return SubjectRouteResult<TService>.Refused(new SubjectRouteRefusal(
                $"{naming.CodePrefix}.unknown-kind",
                naming.DescribeUnknownKind(kind!, contributions)));
        }

        if (candidates.Length > 1)
        {
            return SubjectRouteResult<TService>.Refused(new SubjectRouteRefusal(
                $"{naming.CodePrefix}.ambiguous-kind",
                naming.DescribeAmbiguity(candidates)));
        }

        var selected = candidates[0];
        if (_host.Services(selected.Source).GetService(typeof(TService)) is not TService service)
        {
            return SubjectRouteResult<TService>.Refused(new SubjectRouteRefusal(
                $"{naming.CodePrefix}.{naming.MissingExportCode}",
                naming.DescribeMissingExport(selected.Source, selected.Value.Kind)));
        }

        return SubjectRouteResult<TService>.Resolved(new SubjectRoute<TService>(
            selected.Source,
            new EntityRef(selected.Value.Kind, subject ?? string.Empty),
            service));
    }

    /// <summary>Reads a subject's storage boundaries as the kernel consumes them: filesystem roots
    /// and filesystem seals only, with duplicate roots removed. Every verb that opens a session
    /// derives the same view from one declaration.</summary>
    public static async Task<SubjectStorage> DescribeStorageAsync(
        IStorageBoundaryProvider storage,
        EntityRef subject,
        CancellationToken ct)
    {
        var declaration = await storage.DescribeAsync(subject, ct).ConfigureAwait(false);
        return new SubjectStorage(
            declaration.WritableRoots.Where(root => root.Kind == "fs")
                .Select(root => root.Target)
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            declaration.SealedSubtrees.Where(seal => seal.Kind == "fs")
                .Select(seal => new Seal(seal.Kind, seal.Prefix, seal.Reason))
                .ToArray());
    }
}

/// <summary>The filesystem authority one subject's ecosystem declares, reduced to what a kernel
/// session grants and protects.</summary>
internal sealed record SubjectStorage(
    IReadOnlyList<string> WritableRoots,
    IReadOnlyList<Seal> Seals);
