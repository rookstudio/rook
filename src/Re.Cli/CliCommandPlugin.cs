using Re.Abi;
using Re.Cli.Commands;
using Re.Host;

namespace Re.Cli;

/// <summary>Internal plugin hosting the CLI's built-in commands. It registers each command
/// exactly like a game plugin would (<see cref="IPluginBuilder.AddCommand{TCommand,TIn,TOut}"/>)
/// and exports the shared command context into its own container, so the dispatcher can activate
/// the command types with constructor-injected <see cref="CliCommandContext"/>.</summary>
internal sealed class CliCommandPlugin : IPlugin
{
    private readonly CliCommandContext _context;

    public CliCommandPlugin(CliCommandContext context) => _context = context;

    public void Configure(IPluginBuilder builder)
    {
        builder.AddCommand<HelloCommand, HelloInput, HelloOutput>();
        builder.AddCommand<GameShowCommand, GameShowInput, GameShowOutput>();
        builder.AddCommand<GameSelectCommand, GameSelectInput, GameSelectOutput>();
        builder.AddCommand<PluginListCommand, PluginListInput, PluginListOutput>();
        builder.Export<CliCommandContext>(_ => _context);
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}