using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Lists installed plugins from the host: id, lifecycle state and trust tier.</summary>
[Command("re.cli/plugin.list", Summary = "List installed plugins")]
public sealed class PluginListCommand : ICommand<PluginListInput, PluginListOutput>
{
    private readonly PluginHost _host;

    /// <summary>Creates the command.</summary>
    public PluginListCommand(PluginHost host) => _host = host;

    /// <inheritdoc />
    public Task<PluginListOutput> HandleAsync(PluginListInput input, IExecutionContext context, CancellationToken ct)
    {
        var rows = _host.InstalledPlugins
            .Select(p => new PluginRow(p.Id, p.State, p.Trust))
            .ToList();
        var diagnostics = input.Diagnostics
            ? rows.SelectMany(row => _host.Diagnostics(row.Id))
                .Where(status => status.Verdict is not ContributionVerdict.Honored
                    and not ContributionVerdict.Superseded)
                .ToArray()
            : null;
        return Task.FromResult(new PluginListOutput(rows, diagnostics));
    }
}

/// <summary>Input for <see cref="PluginListCommand"/>.</summary>
/// <param name="Diagnostics">Include refused extension-point verdicts in the result.</param>
public sealed record PluginListInput(
    [property: Flag("--diagnostics", help: "Include refused extension-point verdicts.")]
    bool Diagnostics = false);

/// <summary>A row of <see cref="PluginListOutput"/>: typed ids and enum values, stringified by
/// the renderer.</summary>
public sealed record PluginRow(PluginId Id, PluginState State, TrustLevel Trust);

/// <summary>Output of <see cref="PluginListCommand"/>. A drawing surface reads it as a plugins
/// table whose leading glyph and state cell are coloured by lifecycle (an active plugin reads
/// positive, a failed or quarantined one negative, a disabled one muted) and whose trust cell is
/// coloured by tier (a pinned first-party plugin positive, a merely-signed one informational, an
/// unsigned one an amber caveat). The plain record stays the machine-readable truth under
/// <c>--json</c>.</summary>
/// <param name="Plugins">Installed plugins and their lifecycle state.</param>
/// <param name="Diagnostics">Refused point verdicts when the caller asked for them.</param>
public sealed record PluginListOutput(
    IReadOnlyList<PluginRow> Plugins,
    IReadOnlyList<ContributionStatus>? Diagnostics = null) : IRichlyPresentable
{
    /// <inheritdoc />
    public PresentationView Present()
    {
        var rows = Plugins
            .Select(plugin => (IReadOnlyList<PresentedValue>)
            [
                new PresentedValue(StateGlyph(plugin.State), StateEmphasis(plugin.State)),
                new PresentedValue(plugin.Id.Value),
                new PresentedValue(plugin.State.ToString(), StateEmphasis(plugin.State)),
                new PresentedValue(plugin.Trust.ToString(), TrustEmphasis(plugin.Trust)),
            ])
            .ToList();
        var sections = new List<PresentationSection>
        {
            new TableSection([" ", "Id", "State", "Trust"], rows) { Title = "Plugins" },
        };
        if (Diagnostics is { Count: > 0 })
        {
            sections.Add(new FieldsSection(
                Diagnostics.Select(status => PresentedField.Of(
                    $"{status.Source.Value} · {status.Point.Value}",
                    $"{status.Verdict}: {status.ReasonCode}"
                    + (string.IsNullOrWhiteSpace(status.Reason) ? string.Empty : $" — {status.Reason}")))
                    .ToArray())
            {
                Title = "Refused contributions",
            });
        }
        return new PresentationView(sections);
    }

    private static string StateGlyph(PluginState state) => state switch
    {
        PluginState.Active => "\u25cf",
        PluginState.Failed or PluginState.Quarantined => "\u2716",
        PluginState.Disabled => "\u00b7",
        _ => "\u25cb",
    };

    private static Emphasis StateEmphasis(PluginState state) => state switch
    {
        PluginState.Active => Emphasis.Positive,
        PluginState.Failed or PluginState.Quarantined => Emphasis.Negative,
        PluginState.Disabled => Emphasis.Muted,
        _ => Emphasis.Info,
    };

    private static Emphasis TrustEmphasis(TrustLevel trust) => trust switch
    {
        TrustLevel.Trusted => Emphasis.Positive,
        TrustLevel.Signed => Emphasis.Info,
        _ => Emphasis.Warning,
    };
}