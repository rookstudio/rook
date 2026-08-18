using Microsoft.Extensions.DependencyInjection;
using Re.Abi;

namespace Re.Host;

/// <summary>Executes a command registered by a plugin. Consumer of the registry that
/// <see cref="IPluginBuilder.AddCommand{TCommand,TIn,TOut}"/> fills: resolves the command id to its
/// type, activates it through the source plugin's container, and runs it with an execution context
/// derived from that plugin. Internal to Re.Host — the public dispatch entry point is
/// <see cref="PluginHost.DispatchAsync{TIn,TOut}"/>.</summary>
internal sealed class CommandDispatcher
{
    private readonly PluginHost _host;

    public CommandDispatcher(PluginHost host) => _host = host;

    /// <summary>Dispatches <paramref name="id"/> against <paramref name="input"/> on behalf of
    /// <paramref name="source"/>. The command type is looked up in the source plugin's command
    /// registry, activated via its private container, and its result returned. Errors thrown by
    /// the command propagate to the caller — the broker does not swallow plugin-command failures;
    /// the plugin command owns its errors.</summary>
    public async Task<TOut> DispatchAsync<TIn, TOut>(
        PluginId source, CommandId id, TIn input, CancellationToken ct)
    {
        var plugin = _host.Plugin(source);
        if (!plugin.Builder.Commands.TryGetValue(id, out var commandType))
            throw new CommandResolutionException(id, plugin.Builder.Commands.Keys);

        var command = ActivateCommand(plugin, commandType);
        if (command is not ICommand<TIn, TOut> typed)
            throw new CommandResolutionException(id, plugin.Builder.Commands.Keys,
                $"command {commandType.Name} resolves to {command?.GetType().Name}, " +
                $"which is not an ICommand<{typeof(TIn).Name},{typeof(TOut).Name}>.");

        var context = new ExecutionContext(_host, plugin);
        return await typed.HandleAsync(input, context, ct);
    }

    private object? ActivateCommand(RegisteredPlugin plugin, Type commandType)
    {
        if (plugin.Container is null)
            throw new InvalidOperationException($"plugin {plugin.Id.Value} has no container (not resolved).");

        // Prefer an explicit registration; otherwise resolve constructor dependencies from the
        // plugin's container so a bare AddCommand<TCommand,...> still activates.
        return plugin.Container.GetService(commandType)
            ?? ActivatorUtilities.CreateInstance(plugin.Container, commandType);
    }
}