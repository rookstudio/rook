using System.Reflection;
using FluentAssertions;
using Re.Abi;

namespace Re.Cli.Tests;

/// <summary>A declared payload is a promise that a client can resolve the name to a real shape.
/// The catalog publishes the type name as a string, so a rename that leaves the declaration behind
/// would only surface in a client, never in the CLI's own build.</summary>
public sealed class CommandPayloadTypeTests
{
    [Fact]
    public void EveryDeclaredPayload_ResolvesToALoadedType()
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
            .Select(type => (
                Type: type,
                Payload: type.GetCustomAttribute<PayloadAttribute>()))
            .Where(item => item.Payload is not null)
            .ToArray();

        declared.Should().NotBeEmpty("the built-in command surface declares typed payloads");
        foreach (var item in declared)
        {
            var name = item.Payload!.PayloadType.Name;
            types.Should().Contain(
                candidate => candidate.Name == name,
                $"{item.Type.FullName} declares payload type '{name}'");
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
