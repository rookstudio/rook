using Re.Abi;
using Re.Host;

namespace Re.Cli.Commands;

/// <summary>Lists installed plugins from the host's <see cref="PluginHost.InstalledPlugins"/>:
/// id, lifecycle state and trust tier. Off the host state, not a repo registry (which is a
/// later slice).</summary>
[Command("re.cli/plugin.list", Summary = "List installed plugins")]
public sealed class PluginListCommand : ICommand<PluginListInput, PluginListOutput>
{
    private readonly PluginHost _host;

    /// <summary>Creates the command.</summary>
    public PluginListCommand(CliCommandContext context) => _host = context.Host;

    /// <inheritdoc />
    public Task<PluginListOutput> HandleAsync(PluginListInput input, IExecutionContext context, CancellationToken ct)
    {
        var rows = _host.InstalledPlugins
            .Select(p => new PluginRow(p.Id.Value, p.State.ToString(), p.Trust.ToString()))
            .ToList();
        return Task.FromResult(new PluginListOutput(rows));
    }
}

/// <summary>Input for <see cref="PluginListCommand"/>.</summary>
public sealed record PluginListInput();

/// <summary>A serializable (JSON-safe) row of <see cref="PluginListOutput"/>: enum values are
/// stringified so the JSON shape is stable and machine-consumable.</summary>
public sealed record PluginRow(string Id, string State, string Trust);

/// <summary>Output of <see cref="PluginListCommand"/>.</summary>
public sealed record PluginListOutput(IReadOnlyList<PluginRow> Plugins);