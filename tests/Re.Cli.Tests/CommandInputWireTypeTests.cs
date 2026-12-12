using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Product;
using Respect.CommandLine;

namespace Re.Cli.Tests;

/// <summary>A command declaration is registered when the whole CLI starts, so an input property
/// with a type Respect cannot bind does not fail the command that declares it: it fails catalog
/// construction and takes every command down. This scans the same loaded surface rather than
/// waiting for a terminal smoke test.</summary>
public sealed class CommandInputWireTypeTests
{
    [Fact]
    public void EveryCommandInputUsesABindableWireType()
    {
        _ = typeof(ReCliPlugin).Assembly;
        _ = typeof(ContentDownloadProductPlugin).Assembly;
        _ = typeof(LauncherOverview).Assembly;

        var unsupported = new HashSet<Type>
        {
            typeof(long), typeof(ulong), typeof(short), typeof(ushort), typeof(byte), typeof(sbyte),
            typeof(float), typeof(double), typeof(decimal), typeof(DateTime), typeof(DateTimeOffset),
            typeof(TimeSpan), typeof(decimal?),
        };
        var offenders = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic)
            .SelectMany(Loadable)
            .Where(type => type.GetCustomAttribute<CommandAttribute>() is not null)
            .SelectMany(type => type.GetInterfaces()
                .Where(contract => contract.IsGenericType
                    && contract.GetGenericTypeDefinition() == typeof(ICommand<,>))
                .Select(contract => contract.GetGenericArguments()[0]))
            .Distinct()
            .SelectMany(input => input.GetProperties()
                .Where(property => unsupported.Contains(property.PropertyType))
                .Select(property => $"{input.FullName}.{property.Name}: {property.PropertyType.Name}"))
            .ToArray();

        offenders.Should().BeEmpty(
            "Respect binds string, bool, int, Guid, enums and domain ids; a wider numeric type "
            + "breaks command catalog construction for the entire CLI");
    }

    private static IEnumerable<Type> Loadable(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }
}
