using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Host;

/// <summary>Executes a command registered by a plugin. Consumer of the registry that
/// <see cref="IPluginBuilder.AddCommand{TCommand,TIn,TOut}"/> fills: resolves the command id to its
/// registration, activates it through the source plugin's container, and runs it with an execution
/// context derived from that plugin. Re.Host's dispatch goes through this dispatcher; the surface
/// layer reaches it via <see cref="PluginHost.DispatchObjectAsync"/> and
/// <see cref="PluginHost.CompleteAsync(PluginId, CommandId, string, string,
/// IReadOnlyDictionary{string, object}, CancellationToken)"/>.</summary>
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
        if (!plugin.Builder.Commands.TryGetValue(id, out var registration))
            throw new CommandResolutionException(id, plugin.Builder.Commands.Keys);

        var command = ActivateCommand(plugin, registration.CommandType);
        if (command is not ICommand<TIn, TOut> typed)
            throw new CommandResolutionException(id, plugin.Builder.Commands.Keys,
                $"command {registration.CommandType.Name} resolves to {command?.GetType().Name}, " +
                $"which is not an ICommand<{typeof(TIn).Name},{typeof(TOut).Name}>.");

        var context = new ExecutionContext(_host, plugin);
        return await typed.HandleAsync(input, context, ct);
    }

    /// <summary>Dispatches a command whose input is provided as a boxed instance. The surface lays
    /// out <paramref name="input"/> from the declaration; its statically-unknown <c>TIn</c>/<c>TOut</c>
    /// are invoked reflectively. The input must be an instance of the registration's <c>TIn</c>.</summary>
    public async Task<object?> DispatchObjectAsync(
        PluginId source, CommandId id, object input, CancellationToken ct)
    {
        var plugin = _host.Plugin(source);
        if (!plugin.Builder.Commands.TryGetValue(id, out var registration))
            throw new CommandResolutionException(id, plugin.Builder.Commands.Keys);

        if (!registration.TIn.IsInstanceOfType(input))
            throw new CommandResolutionException(id, plugin.Builder.Commands.Keys,
                $"input of type {input.GetType().Name} is not an instance of the command's {registration.TIn.Name}.");

        var command = ActivateCommand(plugin, registration.CommandType);
        var context = new ExecutionContext(_host, plugin);
        var handle = registration.CommandType
            .GetMethod(nameof(ICommand<object, object>.HandleAsync))!;
        Task task;
        try
        {
            task = (Task)handle.Invoke(command, new[] { input, context, ct })!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            // Reflection wraps synchronous command throws; surface the command's own exception
            // so its message reaches the renderer instead of the wrapper's boilerplate.
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw; // unreachable
        }

        await task.ConfigureAwait(false);

        // Task<TOut> — the result property holds the command's output.
        return task.GetType().GetProperty(nameof(Task<object>.Result))?.GetValue(task);
    }

    /// <summary>Completes a parameter value with nothing read off the command line — the shape a
    /// caller that has no line to read uses. Same as passing <see langword="null"/> for the typed
    /// values.</summary>
    public Task<IReadOnlyList<string>> CompleteAsync(
        PluginId source, CommandId id, string paramName, string prefix, CancellationToken ct)
        => CompleteAsync(source, id, paramName, prefix, null, ct);

    /// <summary>Completes a parameter value against its <see cref="ICompletionSource"/> (when one
    /// is declared). <paramref name="typed"/> is what the caller read off the command line, keyed
    /// by wire name; the source is handed only the entries its parameter declared as dependencies,
    /// so it cannot come to rely on a sibling it never asked for and the caller does not have to
    /// know which those are. An unknown command, a parameter that declares no completer, or a
    /// completer type that no longer resolves yields an empty list — a keypress is no place to
    /// raise an error. A parameter name the command does not declare does throw: that is the
    /// caller asking about something which was never there.</summary>
    public async Task<IReadOnlyList<string>> CompleteAsync(
        PluginId source, CommandId id, string paramName, string prefix,
        IReadOnlyDictionary<string, object?>? typed, CancellationToken ct)
    {
        var plugin = _host.Plugin(source);
        if (!plugin.Builder.Commands.TryGetValue(id, out var registration))
            return Array.Empty<string>();

        var parameter = registration.Declaration.Params.FirstOrDefault(p => p.Name == paramName)
            ?? throw new CommandResolutionException(id, plugin.Builder.Commands.Keys,
                $"no parameter named '{paramName}' on command {id.Value}.");

        if (parameter.CompleterTypeName is null)
            return Array.Empty<string>();

        var providerType = Type.GetType(parameter.CompleterTypeName, throwOnError: false);
        if (providerType is null || !typeof(ICompletionSource).IsAssignableFrom(providerType))
            return Array.Empty<string>();

        var provider = ActivateService(plugin, providerType);
        if (provider is not ICompletionSource source2)
            return Array.Empty<string>();

        var request = new CompletionRequest(
            prefix,
            BuildSiblingValues(registration.Declaration, parameter, typed),
            registration.CompleterConfig);
        return await source2.CompleteAsync(request, ct);
    }

    /// <summary>Fills sibling values by wire name from the completer's declared dependencies,
    /// taking each one from <paramref name="typed"/>. A dependency nothing was typed for stays
    /// present and null: a source reads "declared, not given" off the null, where an absent key
    /// would read as "never a dependency". Anything typed that the parameter did not declare is
    /// dropped here rather than at the source.</summary>
    private static IReadOnlyDictionary<string, object?> BuildSiblingValues(
        CommandDeclaration declaration, ParamDeclaration parameter,
        IReadOnlyDictionary<string, object?>? typed)
    {
        var values = new Dictionary<string, object?>();
        if (parameter.Dependencies is null)
            return values;

        foreach (var dependency in parameter.Dependencies)
            if (declaration.Params.Any(p => p.Name == dependency))
                values[dependency] = typed?.GetValueOrDefault(dependency);

        return values;
    }

    private object? ActivateService(RegisteredPlugin plugin, Type type)
    {
        if (plugin.Container is null)
            throw new InvalidOperationException($"plugin {plugin.Id.Value} has no container (not resolved).");

        return plugin.Container.GetService(type)
            ?? ActivatorUtilities.CreateInstance(plugin.Container, type);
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