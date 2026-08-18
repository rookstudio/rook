using Spectre.Console.Cli;

namespace Re.Cli;

/// <summary>Minimal <see cref="ITypeRegistrar"/> that resolves exactly the instances registered
/// on this instance. Enough for injecting a fixed
/// set of CLI services (the command context and the per-invocation global flags) into Spectre
/// command constructors, without pulling in a full DI container.</summary>
internal sealed class CliTypeRegistrar : ITypeRegistrar
{
    private readonly Dictionary<Type, Func<ITypeResolver, object>> _factories = new();
    private readonly Dictionary<Type, object> _instances = new();

    /// <summary>Registers a type resolved lazily through <paramref name="factory"/>.</summary>
    public void Register(Type service, Func<ITypeResolver, object> factory) => _factories[service] = factory;

    /// <summary>Registers a singleton instance.</summary>
    public void RegisterInstance(Type service, object instance) => _instances[service] = instance;

    /// <inheritdoc />
    public void Register(Type service, Type implementation)
        => Register(service, resolver => resolver.Resolve(implementation) ?? Activator.CreateInstance(implementation)!);

    /// <inheritdoc />
    public void RegisterLazy(Type service, Func<object> factory) => _factories[service] = _ => factory();

    /// <inheritdoc />
    public ITypeResolver Build() => new Resolver(_instances, _factories);

    private sealed class Resolver : ITypeResolver
    {
        private readonly Dictionary<Type, object> _instances;
        private readonly Dictionary<Type, Func<ITypeResolver, object>> _factories;

        public Resolver(
            Dictionary<Type, object> instances,
            Dictionary<Type, Func<ITypeResolver, object>> factories)
        {
            _instances = instances;
            _factories = factories;
        }

        public object? Resolve(Type? type)
        {
            if (type is null)
                return null;
            if (_instances.TryGetValue(type, out var instance))
                return instance;
            if (_factories.TryGetValue(type, out var factory))
                return factory(this);
            return null;
        }
    }
}