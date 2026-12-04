using Re.Abi;
using Re.Application.SubjectRouting;
using Re.Host;
using Re.Vocab.Core;

namespace Re.Application.Inspection;

/// <summary>One subject whose settings schema is requested; the kind is required only when several
/// installed ecosystems claim the presentable verb.</summary>
public sealed record PresentationTarget(string Subject, string? Kind = null);

/// <summary>The ecosystem that was selected and the settings it described.</summary>
public sealed record PresentationDescription(
    EntityRef Subject,
    PluginId Source,
    IReadOnlyList<SettingField> Fields);

/// <summary>Routes a presentation request by the presentable verb, so a surface never chooses an
/// ecosystem by registration order and a kind that does not claim the verb is never offered.</summary>
public sealed class PresentationWorkflow(PluginHost host)
{
    private static readonly SubjectRouteNaming Naming = new(
        CodePrefix: "presentation",
        NoProvider: "no installed ecosystem claims the presentable verb, so there is nothing to describe",
        UnknownKindLead: "no installed ecosystem declares the kind",
        UnknownKindSuffix: " presentable",
        AmbiguousLead: "several installed ecosystems claim the presentable verb",
        AmbiguousTail: "name one unambiguous kind with --kind so settings are never chosen by registration order",
        MissingExportNoun: "settings describer",
        DeclaredAs: "presentable");

    private readonly SubjectRouter _router = new(host ?? throw new ArgumentNullException(nameof(host)));

    /// <summary>Asks the selected ecosystem to describe the subject's settings as data.</summary>
    public async Task<PresentationDescription> DescribeAsync(
        PresentationTarget target,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);

        var route = _router.Resolve<IPresentable>(
            target.Subject, target.Kind, Aspects.Presentable, Naming);
        if (route.Refusal is { } refusal)
            throw refusal.AsException();

        var resolved = route.Route!;
        var fields = await resolved.Service.DescribeAsync(resolved.Subject, ct).ConfigureAwait(false);
        return new PresentationDescription(resolved.Subject, resolved.Source, fields);
    }
}
