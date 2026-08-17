using Re.Abi;

namespace Re.Host;

/// <summary>Broker-side contract for wiring an <see cref="IImport{TService}"/> after all plugins
/// have configured and their containers are built.</summary>
internal interface IImportBinding
{
    Type ServiceType { get; }

    ImportPolicy Policy { get; }

    bool IsResolvable { get; }

    void SetResolver(Func<object?> resolver);
}

/// <summary>Concrete <see cref="IImport{TService}"/>. The resolver is deferred until the broker
/// builds containers, so <see cref="IsAvailable"/> before then is simply false.</summary>
internal sealed class ImportImpl<T> : IImport<T>, IImportBinding where T : class
{
    private readonly ImportPolicy _policy;
    private Func<object?> _resolver = () => null;

    public ImportImpl(ImportPolicy policy) => _policy = policy;

    Type IImportBinding.ServiceType => typeof(T);

    ImportPolicy IImportBinding.Policy => _policy;

    bool IImportBinding.IsResolvable => _resolver() is not null;

    void IImportBinding.SetResolver(Func<object?> resolver) => _resolver = resolver;

    public bool IsAvailable => _resolver() is not null;

    public bool TryGet(out T? service)
    {
        var value = _resolver();
        service = value as T;
        return service is not null;
    }

    public T Value =>
        TryGet(out var service)
            ? service!
            : throw new InvalidOperationException($"Required import of {typeof(T)} is unavailable.");
}