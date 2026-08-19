using Re.Abi;
using Re.Cli.Commands;
using Re.Host;

namespace Re.Cli;

/// <summary>The built-in CLI plugin. Registers the platform's own commands exactly like a
/// third-party plugin would — through the same <see cref="IPluginBuilder.AddCommand{TCommand,TIn,TOut}"/>
/// — so built-in commands are indistinguishable from plugin commands to the host. Its private
/// container carries the <see cref="PluginHost"/> and <see cref="GameContextResolver"/> instances
/// its commands bind to.</summary>
public sealed class ReCliPlugin : IPlugin
{
    /// <summary>Identity of the built-in CLI plugin; the source of every built-in command.</summary>
    public static readonly PluginId PluginId = new("re.cli");

    private readonly PluginHost _host;
    private readonly GameContextResolver _context;

    /// <summary>Creates the plugin over the given host and context resolver.</summary>
    public ReCliPlugin(PluginHost host, GameContextResolver context)
    {
        _host = host;
        _context = context;
    }

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<GameContextResolver>(_ => _context);
        builder.Export<PluginHost>(_ => _host);

        builder.AddCommand<GameShowCommand, GameShowInput, GameShowOutput>();
        builder.AddCommand<GameSelectCommand, GameSelectInput, GameSelectOutput>();
        builder.AddCommand<PluginListCommand, PluginListInput, PluginListOutput>();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}