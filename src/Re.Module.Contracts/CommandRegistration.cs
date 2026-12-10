using System.Reflection;
using System.Runtime.ExceptionServices;
using Re.Abi;

namespace Re.Module.Sdk;

/// <summary>Registers command types from an assembly instead of a hand-maintained generic list.
/// A command still needs <see cref="CommandAttribute"/> and one <see cref="ICommand{TIn,TOut}"/>
/// implementation; the attribute remains the single route declaration. Service filtering keeps a
/// multi-plugin module from registering another plugin's commands.</summary>
public static class CommandRegistrationExtensions
{
    /// <summary>Registers every attributed command in <paramref name="assembly"/> whose public or
    /// non-public constructor takes <paramref name="serviceType"/>.</summary>
    /// <returns>The number of commands registered.</returns>
    public static int AddCommandsFromAssembly(
        this IPluginBuilder builder,
        Assembly assembly,
        Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return Add(builder, assembly, serviceType);
    }

    /// <summary>Registers every attributed command in <paramref name="assembly"/>. Use this only
    /// when the plugin owns the whole assembly's command surface.</summary>
    /// <returns>The number of commands registered.</returns>
    public static int AddCommandsFromAssembly(this IPluginBuilder builder, Assembly assembly) =>
        Add(builder, assembly, serviceType: null);

    private static int Add(IPluginBuilder builder, Assembly assembly, Type? serviceType)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(assembly);
        var add = typeof(IPluginBuilder).GetMethod(
                nameof(IPluginBuilder.AddCommand),
                BindingFlags.Instance | BindingFlags.Public)
            ?? throw new InvalidOperationException("IPluginBuilder.AddCommand was not found.");
        var count = 0;
        foreach (var type in assembly.GetTypes().OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (type.IsAbstract
                || type.IsInterface
                || type.ContainsGenericParameters
                || type.GetCustomAttribute<CommandAttribute>() is null)
            {
                continue;
            }

            if (serviceType is not null
                && !type.GetConstructors(
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Any(constructor => constructor.GetParameters()
                        .Any(parameter => parameter.ParameterType == serviceType)))
            {
                continue;
            }

            var contracts = type.GetInterfaces()
                .Where(candidate => candidate.IsGenericType
                    && candidate.GetGenericTypeDefinition() == typeof(ICommand<,>))
                .ToArray();
            if (contracts.Length != 1)
            {
                throw new InvalidOperationException(
                    $"{type.FullName} declares {contracts.Length} ICommand<,> contracts; "
                    + "a command must implement exactly one.");
            }

            var arguments = contracts[0].GetGenericArguments();
            try
            {
                add.MakeGenericMethod(type, arguments[0], arguments[1])
                    .Invoke(builder, parameters: null);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }

            count++;
        }

        return count;
    }
}
