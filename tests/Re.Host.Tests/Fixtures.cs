using Re.Abi;

namespace Re.Host.Tests;

/// <summary>Shared contribution content types and addresses for behavioral tests.</summary>
public interface IFoo
{
}

public sealed class Foo : IFoo
{
}

public interface IService
{
}

public sealed class Service : IService
{
}

/// <summary>Marker event for bus-lifecycle tests.</summary>
public sealed class EvtMsg
{
}

public static class Points
{
    public static readonly ExtensionPointId Foo = new("test/foo");
    public static readonly ExtensionPointId Undeclared = new("test/undeclared");
}

/// <summary>Base for test plugins. Each concrete plugin carries its own explicit
/// <see cref="PluginId"/>, which the test registers with the broker.</summary>
public abstract class TestPlugin : IPlugin
{
    public abstract void Configure(IPluginBuilder builder);

    public virtual Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public virtual Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}