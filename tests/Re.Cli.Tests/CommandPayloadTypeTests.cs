using System.Reflection;
using FluentAssertions;
using Re.Abi;

namespace Re.Cli.Tests;

/// <summary>A declared <c>PayloadType</c> is a promise that a client can resolve the name to a
/// real shape. The catalog publishes it as a string, so a rename that leaves the declaration
/// behind would only surface in a client, never in the CLI's own build.</summary>
public sealed class CommandPayloadTypeTests
{
    [Fact]
    public void EveryDeclaredPayloadType_ResolvesToALoadedType()
    {
        // Touch every command-bearing assembly the test project references so the scan is not
        // decided by whatever happened to be JIT-loaded first.
        _ = typeof(ReCliPlugin).Assembly;
        _ = typeof(Re.Cli.App.OverviewCommand).Assembly;
        _ = typeof(Re.Module.Accounts.AccountListCommand).Assembly;
        _ = typeof(Re.Product.LauncherOverview).Assembly;
        _ = typeof(Re.GameKit.ContentDownloadList).Assembly;
        _ = typeof(Re.Kernel.ContentStoreUsage).Assembly;

        var types = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic)
            .SelectMany(Loadable)
            .ToArray();
        var declared = types
            .Select(type => (Type: type, Command: type.GetCustomAttribute<CommandAttribute>()))
            .Where(item => item.Command?.PayloadType is { Length: > 0 })
            .ToArray();

        declared.Should().NotBeEmpty("the built-in command surface declares typed payloads");
        foreach (var (type, command) in declared)
        {
            types.Should().Contain(
                candidate => candidate.Name == command!.PayloadType,
                $"{type.FullName} declares payload type '{command!.PayloadType}'");
        }
    }

    private static IEnumerable<Type> Loadable(System.Reflection.Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (System.Reflection.ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }
}
