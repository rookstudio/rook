using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Lists every subject kind installed ecosystems expose, the verbs each claims and whether
/// its ecosystem also describes storage boundaries. This is the discovery surface behind every
/// opaque <c>--kind</c> value.</summary>
[Command("re.cli/kinds", Summary = "List installed subject kinds and their capabilities")]
public sealed class KindsCommand : ICommand<KindsInput, KindsOutput>
{
    private readonly PluginHost _host;

    /// <summary>Creates the command over the live host.</summary>
    public KindsCommand(PluginHost host) => _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <inheritdoc />
    public Task<KindsOutput> HandleAsync(
        KindsInput input, IExecutionContext context, CancellationToken ct)
    {
        var rows = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .OrderBy(item => item.Value.Kind, StringComparer.Ordinal)
            .Select(item => new KindRow(
                item.Value.Kind,
                item.Value.DisplayName,
                item.Source.Value,
                item.Value.Aspects.Select(aspect => aspect.Value).Order(StringComparer.Ordinal).ToArray(),
                _host.Services(item.Source).GetService(typeof(IStorageBoundaryProvider))
                    is IStorageBoundaryProvider))
            .ToArray();
        return Task.FromResult(new KindsOutput(rows));
    }
}

/// <summary>Input for <see cref="KindsCommand"/> — deliberately empty.</summary>
public sealed record KindsInput();

/// <summary>One installed subject kind.</summary>
/// <param name="Kind">The opaque kind token accepted by <c>--kind</c>.</param>
/// <param name="DisplayName">The human label.</param>
/// <param name="Source">The ecosystem plugin that declares it.</param>
/// <param name="Aspects">The verb ids the kind claims.</param>
/// <param name="DescribesStorage">Whether the ecosystem exports storage boundaries for it.</param>
public sealed record KindRow(
    string Kind,
    string DisplayName,
    string Source,
    IReadOnlyList<string> Aspects,
    bool DescribesStorage);

/// <summary>Output of <see cref="KindsCommand"/>.</summary>
public sealed record KindsOutput(IReadOnlyList<KindRow> Kinds) : IPresentableResult, IRichlyPresentable
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe() =>
        Kinds.Select(kind => new ResultField(
            kind.Kind,
            $"{kind.DisplayName}; from {kind.Source}; verbs: "
            + (kind.Aspects.Count == 0 ? "none" : string.Join(", ", kind.Aspects))
            + $"; storage: {(kind.DescribesStorage ? "yes" : "no")}")).ToArray();

    /// <inheritdoc />
    public PresentationView Present()
    {
        var rows = Kinds.Select(kind => (IReadOnlyList<PresentedValue>)
        [
            new PresentedValue(kind.Kind, Emphasis.Accent),
            new PresentedValue(
                kind.Aspects.Count == 0 ? "none" : string.Join(", ", kind.Aspects.Select(Verb)),
                Emphasis.Muted),
            new PresentedValue(
                kind.DescribesStorage ? "described" : "none",
                kind.DescribesStorage ? Emphasis.Positive : Emphasis.Muted),
        ]).ToList();
        return new PresentationView(
        [
            new TableSection(["Kind", "Verbs", "Storage"], rows)
            {
                Title = "Subject kinds",
            },
        ]);
    }

    private static string Verb(string aspect) => aspect switch
    {
        "re.vocab/launchable@1" => "launch",
        "re.vocab/reconcilable@1" => "plan",
        "re.vocab/snapshotable@1" => "snapshot",
        "re.vocab/presentable@1" => "settings",
        "re.vocab/enumerable@1" => "list",
        _ => aspect,
    };
}
