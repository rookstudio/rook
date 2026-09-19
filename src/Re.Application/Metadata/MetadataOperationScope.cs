namespace Re.Application.Metadata;

/// <summary>Whether an operation may use the network for metadata.</summary>
public enum MetadataNetworkPolicy
{
    /// <summary>Only an already verified cache entry may be used.</summary>
    Offline,
    /// <summary>Network access is allowed within the granted source prefixes.</summary>
    Online,
}

/// <summary>A typed refusal raised before unauthorized metadata I/O.</summary>
public sealed class MetadataAccessException : InvalidOperationException
{
    /// <summary>Creates an access refusal with a stable diagnostic code.</summary>
    public MetadataAccessException(string code, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
    }

    /// <summary>Stable refusal code.</summary>
    public string Code { get; }
}

/// <summary>A short-lived operation grant for a bounded set of metadata endpoints.</summary>
public sealed class MetadataOperationScope : IDisposable
{
    private static readonly AsyncLocal<MetadataOperationScope?> CurrentScope = new();
    private readonly MetadataOperationScope? _parent;
    private readonly IReadOnlyList<MetadataSourceDeclaration> _sources;
    private int _disposed;

    /// <summary>Opens an operation-local grant until the returned scope is disposed.</summary>
    public static MetadataOperationScope Open(
        string owner,
        string operationId,
        IEnumerable<MetadataSourceDeclaration> sources,
        MetadataNetworkPolicy networkPolicy = MetadataNetworkPolicy.Online)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(sources);
        var granted = Array.AsReadOnly(sources.ToArray());
        if (granted.Count == 0 && networkPolicy == MetadataNetworkPolicy.Online)
            throw new ArgumentException("An online scope must grant at least one source.", nameof(sources));

        return new MetadataOperationScope(owner, operationId, granted, networkPolicy);
    }

    private MetadataOperationScope(
        string owner,
        string operationId,
        IReadOnlyList<MetadataSourceDeclaration> sources,
        MetadataNetworkPolicy networkPolicy)
    {
        Owner = owner;
        OperationId = operationId;
        NetworkPolicy = networkPolicy;
        _sources = sources;
        _parent = CurrentScope.Value;
        CurrentScope.Value = this;
    }

    /// <summary>Component that owns the grant.</summary>
    public string Owner { get; }

    /// <summary>Stable operation id.</summary>
    public string OperationId { get; }

    /// <summary>Whether this operation permits network access.</summary>
    public MetadataNetworkPolicy NetworkPolicy { get; }

    internal static MetadataOperationScope Require()
    {
        var scope = CurrentScope.Value;
        if (scope is null || Volatile.Read(ref scope._disposed) != 0)
        {
            throw new MetadataAccessException(
                "metadata.scope.required",
                "Metadata network access requires an active operation scope.");
        }
        return scope;
    }

    internal MetadataSourceDeclaration Demand(Uri target)
    {
        if (NetworkPolicy == MetadataNetworkPolicy.Offline)
        {
            throw new MetadataAccessException(
                "metadata.network.offline",
                $"Metadata network access is disabled for {MetadataUri.Safe(target)}.");
        }

        var source = _sources.FirstOrDefault(candidate => MetadataUri.IsWithin(target, candidate.Prefix));
        return source ?? throw new MetadataAccessException(
            "metadata.source.refused",
            $"Metadata source is not granted: {MetadataUri.Safe(target)}.");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        if (!ReferenceEquals(CurrentScope.Value, this))
            throw new InvalidOperationException("Metadata operation scopes must be disposed in stack order.");
        CurrentScope.Value = _parent;
    }
}
