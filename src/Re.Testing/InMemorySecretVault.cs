using Re.Abi;

namespace Re.Testing;

/// <summary>In-memory <see cref="ISecretVault"/>: values live in a dictionary, <see cref="StoreAsync"/>
/// hands out a fresh <see cref="SecretRef"/> and <see cref="UseAsync{T}"/> runs the callback with
/// the stored plaintext. No ownership scoping in this stub.</summary>
public sealed class InMemorySecretVault : ISecretVault
{
    private readonly Dictionary<SecretRef, string> _secrets = new();

    /// <summary>Stores <paramref name="value"/> and returns a fresh opaque reference.</summary>
    public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
    {
        var reference = new SecretRef(Guid.NewGuid().ToString("N"));
        _secrets[reference] = value;
        return Task.FromResult(reference);
    }

    /// <summary>Runs <paramref name="use"/> with the stored plaintext of
    /// <paramref name="reference"/>.</summary>
    public async Task<T> UseAsync<T>(SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default)
        => await use(_secrets[reference]);

    /// <summary>Removes <paramref name="reference"/> from the vault.</summary>
    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
    {
        _secrets.Remove(reference);
        return Task.CompletedTask;
    }
}