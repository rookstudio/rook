namespace Re.Abi;

/// <summary>A service imported from another plugin's exports (or this plugin's own container).</summary>
public interface IImport<TService> where TService : class
{
    /// <summary>Whether the requested service is currently resolvable.</summary>
    bool IsAvailable { get; }

    /// <summary>Throws when the service is required but unavailable.</summary>
    TService Value { get; }

    /// <summary>Tries to resolve the service. False (and null) when unavailable.</summary>
    bool TryGet(out TService? service);
}

/// <summary>Whether a missing import is acceptable.</summary>
public enum ImportPolicy
{
    /// <summary>Missing is fine; <see cref="IImport{TService}.IsAvailable"/> is false.</summary>
    Optional,

    /// <summary>Missing fails the plugin at resolve time.</summary>
    Required
}