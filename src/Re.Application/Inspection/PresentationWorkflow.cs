using Re.Abi;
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
    private readonly PluginHost _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>Asks the selected ecosystem to describe the subject's settings as data.</summary>
    public async Task<PresentationDescription> DescribeAsync(
        PresentationTarget target,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);

        var contributions = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Where(item => item.Value.Aspects.Contains(Aspects.Presentable))
            .ToArray();
        if (contributions.Length == 0)
            throw new InvalidOperationException(
                "no installed ecosystem claims the presentable verb, so there is nothing to describe");

        var candidates = target.Kind is null
            ? contributions
            : contributions.Where(item => string.Equals(
                item.Value.Kind, target.Kind, StringComparison.Ordinal)).ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException(
                $"no installed ecosystem declares the kind '{target.Kind}' presentable "
                + "(installed: "
                + string.Join(", ", contributions.Select(item => $"'{item.Value.Kind}'")) + ")");
        if (candidates.Length > 1)
            throw new InvalidOperationException(
                "several installed ecosystems claim the presentable verb ("
                + string.Join(", ", candidates.Select(item => $"'{item.Value.Kind}' from "
                    + $"'{item.Source.Value}'"))
                + "); name one unambiguous kind with --kind so settings are never chosen by "
                + "registration order");

        var selected = candidates[0];
        var services = _host.Services(selected.Source);
        if (services.GetService(typeof(IPresentable)) is not IPresentable describer)
            throw new InvalidOperationException(
                $"ecosystem '{selected.Source.Value}' declares '{selected.Value.Kind}' presentable "
                + "but exports no settings describer");

        var subject = new EntityRef(selected.Value.Kind, target.Subject);
        var fields = await describer.DescribeAsync(subject, ct).ConfigureAwait(false);
        return new PresentationDescription(subject, selected.Source, fields);
    }
}
