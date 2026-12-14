using System.Reflection;
using System.Runtime.ExceptionServices;
using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Host;

/// <summary>Executes a plugin-registered command: resolves the id to its registration, activates
/// it through the source plugin's container, and runs it with a context bound to that plugin. The
/// surface reaches it via <see cref="PluginHost.DispatchObjectAsync"/> and
/// <see cref="PluginHost.CompleteAsync(PluginId, CommandId, string, string,
/// IReadOnlyDictionary{string, object}, CancellationToken)"/>.</summary>
internal sealed class CommandDispatcher
{
    private readonly PluginHost _host;

    public CommandDispatcher(PluginHost host) => _host = host;

    /// <summary>Dispatches a command on behalf of <paramref name="source"/>; command errors
    /// propagate — the plugin command owns its failures.</summary>
    public async Task<TOut> DispatchAsync<TIn, TOut>(
        PluginId source, CommandId id, TIn input, CancellationToken ct)
    {
        var plugin = _host.Plugin(source);
        EnsureActive(plugin, id);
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

    /// <summary>Dispatches a command whose input is a boxed instance, invoked reflectively; the
    /// input must be an instance of the registration's <c>TIn</c>.</summary>
    public async Task<object?> DispatchObjectAsync(
        PluginId source, CommandId id, object input, CancellationToken ct)
    {
        var plugin = _host.Plugin(source);
        EnsureActive(plugin, id);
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

    /// <summary>Completes with nothing read off the command line; same as passing
    /// <see langword="null"/> for the typed values.</summary>
    public Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        PluginId source, CommandId id, string paramName, string prefix, CancellationToken ct)
        => CompleteAsync(source, id, paramName, prefix, null, ct);

    /// <summary>Completes a parameter against its declared <see cref="ICompletionSource"/>; the
    /// source sees only its declared dependencies. Unknown command, missing completer or
    /// unresolvable provider yields an empty list — a keypress is no place to raise an error; an
    /// undeclared parameter name does throw.</summary>
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        PluginId source, CommandId id, string paramName, string prefix,
        IReadOnlyDictionary<string, object?>? typed, CancellationToken ct)
    {
        var plugin = _host.Plugin(source);
        if (plugin.State != PluginState.Active)
            return Array.Empty<CompletionCandidate>();
        if (!plugin.Builder.Commands.TryGetValue(id, out var registration))
            return Array.Empty<CompletionCandidate>();

        var parameter = registration.Declaration.Params.FirstOrDefault(p => p.Name == paramName)
            ?? throw new CommandResolutionException(id, plugin.Builder.Commands.Keys,
                $"no parameter named '{paramName}' on command {id.Value}.");

        if (parameter.CompleterTypeName is null)
            return Array.Empty<CompletionCandidate>();

        var providerType = Type.GetType(parameter.CompleterTypeName, throwOnError: false);
        if (providerType is null || !typeof(ICompletionSource).IsAssignableFrom(providerType))
            return Array.Empty<CompletionCandidate>();

        var provider = ActivateService(plugin, providerType);
        if (provider is not ICompletionSource source2)
            return Array.Empty<CompletionCandidate>();

        var request = new CompletionRequest(
            prefix,
            BuildSiblingValues(registration.Declaration, parameter, typed),
            registration.CompleterConfig);
        return await source2.CompleteAsync(request, ct);
    }

    /// <summary>Fills sibling values from the declared dependencies; an untyped dependency stays
    /// present and null ("declared, not given" — an absent key would read "never a dependency"),
    /// and undeclared typed values are dropped here.</summary>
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

    private static void EnsureActive(RegisteredPlugin plugin, CommandId id)
    {
        if (plugin.State != PluginState.Active)
        {
            throw new CommandResolutionException(
                id,
                plugin.Builder.Commands.Keys,
                $"plugin '{plugin.Id.Value}' is {plugin.State}; a command only routes while active.");
        }
    }

    private object? ActivateService(RegisteredPlugin plugin, Type type)
    {
        if (plugin.Container is null)
            throw new InvalidOperationException($"plugin {plugin.Id.Value} has no container (not resolved).");

        return plugin.Container.GetService(type)
            ?? CreateInstance(plugin.Container, type);
    }

    private object? ActivateCommand(RegisteredPlugin plugin, Type commandType)
    {
        if (plugin.Container is null)
            throw new InvalidOperationException($"plugin {plugin.Id.Value} has no container (not resolved).");

        // Prefer an explicit registration; a bare AddCommand<TCommand,...> still activates via
        // container-resolved constructor dependencies.
        return plugin.Container.GetService(commandType)
            ?? CreateInstance(plugin.Container, commandType);
    }

    /// <summary>Activates a command over the plugin's private export container. Prefers a
    /// constructor whose parameters are all resolvable from the container or their defaults and
    /// chooses the longest such constructor, matching the DI activation the plugin model shipped
    /// with without building a provider per plugin.</summary>
    private static object CreateInstance(IServiceProvider provider, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        ConstructorInfo? best = null;
        object?[]? bestArguments = null;
        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            var parameters = constructor.GetParameters();
            var arguments = new object?[parameters.Length];
            var usable = true;
            for (var index = 0; index < parameters.Length; index++)
            {
                var parameter = parameters[index];
                if (parameter.ParameterType == typeof(IServiceProvider))
                {
                    arguments[index] = provider;
                    continue;
                }
                var service = provider.GetService(parameter.ParameterType);
                if (service is not null)
                {
                    arguments[index] = service;
                    continue;
                }
                if (parameter.HasDefaultValue)
                {
                    arguments[index] = parameter.DefaultValue;
                    continue;
                }
                usable = false;
                break;
            }
            if (!usable)
                continue;
            if (best is null || parameters.Length > best.GetParameters().Length)
            {
                best = constructor;
                bestArguments = arguments;
            }
        }
        if (best is null)
        {
            throw new InvalidOperationException(
                $"No public constructor of '{type.FullName}' can be satisfied by the plugin container.");
        }
        try
        {
            return best.Invoke(bestArguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}