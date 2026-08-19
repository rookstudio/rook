using System.Reflection;
using Spectre.Console.Cli;

namespace Re.Cli;

/// <summary>Minimal <see cref="ITypeRegistrar"/> that resolves the instances registered on this
/// instance (context, global flags) plus any type whose constructor dependencies are all
/// resolvable from those registered services — enough for Spectre to construct our command
/// adapters without a full DI container. Unregistered types resolve to null so Spectre renders
/// help instead of failing hard.</summary>
internal sealed class CliTypeRegistrar : ITypeRegistrar
{
    private readonly Dictionary<Type, Func<ITypeResolver, object>> _factories = new();
    private readonly Dictionary<Type, object> _instances = new();
    private readonly Dictionary<Type, Type> _registrations = new();

    /// <summary>Registers a type resolved lazily through <paramref name="factory"/>.</summary>
    public void Register(Type service, Func<ITypeResolver, object> factory) => _factories[service] = factory;

    /// <summary>Registers a singleton instance.</summary>
    public void RegisterInstance(Type service, object instance) => _instances[service] = instance;

    /// <inheritdoc />
    public void Register(Type service, Type implementation) => _registrations[service] = implementation;

    /// <inheritdoc />
    public void RegisterLazy(Type service, Func<object> factory) => _factories[service] = _ => factory();

    /// <inheritdoc />
    public ITypeResolver Build() => new Resolver(
        new Dictionary<Type, object>(_instances),
        new Dictionary<Type, Func<ITypeResolver, object>>(_factories),
        new Dictionary<Type, Type>(_registrations));

    private sealed class Resolver : ITypeResolver
    {
        private readonly Dictionary<Type, object> _instances;
        private readonly Dictionary<Type, Func<ITypeResolver, object>> _factories;
        private readonly Dictionary<Type, Type> _registrations;

        public Resolver(
            Dictionary<Type, object> instances,
            Dictionary<Type, Func<ITypeResolver, object>> factories,
            Dictionary<Type, Type> registrations)
        {
            _instances = instances;
            _factories = factories;
            _registrations = registrations;
        }

        public object? Resolve(Type? type)
        {
            if (type is null)
                return null;
            if (_instances.TryGetValue(type, out var instance))
                return instance;
            if (_factories.TryGetValue(type, out var factory))
                return factory(this);
            if (_registrations.TryGetValue(type, out var implementation))
                return implementation == type ? Construct(type) : Resolve(implementation);

            // Spectre asks for IEnumerable<T> (e.g. help providers). Absence yields empty.
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return Array.CreateInstance(type.GetGenericArguments()[0], 0);

            // Constructor-injection fallback: build if every parameter is resolvable.
            return Construct(type);
        }

        private object? Construct(Type type)
        {
            var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            if (ctor is null)
                return null;

            var parameters = ctor.GetParameters();
            var args = new object?[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                args[i] = Resolve(parameters[i].ParameterType);
                if (args[i] is null && parameters[i].ParameterType != typeof(string))
                    return null;
            }

            return ctor.Invoke(args);
        }
    }
}