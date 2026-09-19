using Re.Abi;

namespace Re.Host;

/// <summary>The per-plugin view of the secret vault returned by
/// <see cref="IActivationContext.Secrets"/>: references carry their owner's prefix and foreign
/// references are refused, so scoping holds for any underlying vault implementation.</summary>
internal sealed class ScopedSecretVault : ISecretVault
{
    private readonly ISecretVault _inner;
    private readonly PluginId _owner;
    private readonly string _prefix;

    /// <summary>Creates the view of <paramref name="inner"/> owned by <paramref name="owner"/>.</summary>
    public ScopedSecretVault(ISecretVault inner, PluginId owner)
    {
        _inner = inner;
        _owner = owner;
        _prefix = owner.Value + "/";
    }

    /// <summary>Stores the value under a reference only this plugin can present.</summary>
    public async Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
    {
        var stored = await _inner.StoreAsync(value, ct);
        return new SecretRef(_prefix + stored.Value);
    }

    /// <summary>Runs <paramref name="use"/> with the plaintext, after proving the reference is
    /// this plugin's own.</summary>
    public Task<T> UseAsync<T>(SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default)
        => _inner.UseAsync(Owned(reference), use, ct);

    /// <summary>Deletes, after proving the reference is this plugin's own.</summary>
    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        => _inner.DeleteAsync(Owned(reference), ct);

    private SecretRef Owned(SecretRef reference)
    {
        if (!reference.Value.StartsWith(_prefix, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"secret reference is not owned by {_owner.Value}: the vault refuses to reach " +
                "another plugin's secrets");

        return new SecretRef(reference.Value[_prefix.Length..]);
    }
}
