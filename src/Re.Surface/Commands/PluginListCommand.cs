using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;

namespace Re.Surface.Commands;

/// <summary>Lists installed plugins from the host's <see cref="PluginHost.InstalledPlugins"/>:
/// id, lifecycle state and trust tier. Off the host state, not a repo registry (which is a
/// later slice).</summary>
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
        return Task.FromResult(new PluginListOutput(rows));
    }
}

/// <summary>Input for <see cref="PluginListCommand"/> — deliberately empty: <c>--json</c> is a
/// global surface flag, not a command parameter.</summary>
public sealed record PluginListInput();

/// <summary>A row of <see cref="PluginListOutput"/>: typed ids and enum values (the renderer
/// stringifies them for display and JSON).</summary>
public sealed record PluginRow(PluginId Id, PluginState State, TrustLevel Trust);

/// <summary>Output of <see cref="PluginListCommand"/>.</summary>
public sealed record PluginListOutput(IReadOnlyList<PluginRow> Plugins);