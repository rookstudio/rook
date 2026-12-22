using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using Re.Abi;
using Re.Module.Sdk;

namespace Re.Sandbox.Guest;

/// <summary>The guest-side execution context handed to adapters whose contract accepts one (for
/// example <see cref="INetplayGame.LaunchJoinAsync"/>). Authority stays inside the guest: it names
/// no host plugin container and exposes only the guest module's own service bag.</summary>
internal sealed class GuestExecutionContext(
    PluginId caller,
    ILogger log,
    IJobs jobs,
    IPrompt prompt,
    IServiceProvider services) : IExecutionContext
{
    /// <inheritdoc />
    public PluginId Caller { get; } = caller;

    /// <inheritdoc />
    public ILogger Log { get; } = log;

    /// <inheritdoc />
    public IJobs Jobs { get; } = jobs;

    /// <inheritdoc />
    public IPrompt Prompt { get; } = prompt;

    /// <inheritdoc />
    public IServiceProvider Services { get; } = services;
}

/// <summary>Exposes the guest module's own <see cref="ModuleServices"/> bag through
/// <see cref="IServiceProvider"/> without widening the host-visible service surface.</summary>
internal sealed class GuestModuleServiceProvider(ModuleServices services) : IServiceProvider
{
    private static readonly MethodInfo FindDefinition = typeof(ModuleServices)
        .GetMethod(nameof(ModuleServices.Find), BindingFlags.Public | BindingFlags.Instance)
        ?? throw new InvalidOperationException("ModuleServices.Find was not found.");
    private static readonly ConcurrentDictionary<Type, MethodInfo> FindMethods = new();

    /// <inheritdoc />
    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceType.IsGenericParameter)
            return null;
        MethodInfo method;
        try
        {
            method = FindMethods.GetOrAdd(
                serviceType,
                static type => FindDefinition.MakeGenericMethod(type));
        }
        catch (ArgumentException)
        {
            return null;
        }

        try
        {
            return method.Invoke(services, null);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}
