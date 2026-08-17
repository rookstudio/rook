namespace Re.Abi;

/// <summary>Stores plugin secrets behind opaque <see cref="SecretRef"/>s. The value is never handed
/// to a plugin; the host substitutes it into process arguments only at launch.</summary>
public interface ISecretVault
{
    /// <summary>Stores <paramref name="value"/> and returns an opaque handle to it.</summary>
    Task<SecretRef> StoreAsync(string value, CancellationToken ct = default);

    /// <summary>Restricted access to this plugin's own secrets; the value never escapes the
    /// callback.</summary>
    Task<T> UseAsync<T>(SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default);

    /// <summary>Deletes the stored secret.</summary>
    Task DeleteAsync(SecretRef reference, CancellationToken ct = default);
}