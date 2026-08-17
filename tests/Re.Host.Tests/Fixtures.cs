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

public static class Points
{
    public static readonly ExtensionPointId Foo = new("test/foo");
    public static readonly ExtensionPointId Undeclared = new("test/undeclared");
}

/// <summary>Base for test plugins; the broker derives the plugin id from the concrete CLR type
/// (matching its v0 convention), so distinct types yield distinct ids.</summary>
public abstract class TestPlugin : IPlugin
{
    public abstract void Configure(IPluginBuilder builder);

    public virtual Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public virtual Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    internal static PluginId Id<T>() => new(typeof(T).FullName!);
}