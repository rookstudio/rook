using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;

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
    IReadOnlyList<ContributionStatus>? Diagnostics = null);
