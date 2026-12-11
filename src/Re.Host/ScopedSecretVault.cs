using Re.Abi;

namespace Re.Host;

/// <summary>A per-plugin vault view. Ownership is verified against the value stored by the
/// underlying vault, not against the reference prefix alone.</summary>
internal sealed class ScopedSecretVault : ISecretVault
{
    private readonly ISecretVault _inner;
    private readonly PluginId _owner;
    private readonly string _prefix;
    private readonly string _ownerTag;

    /// <summary>Creates the view of <paramref name="inner"/> owned by <paramref name="owner"/>.</summary>
    public ScopedSecretVault(ISecretVault inner, PluginId owner)
    {
        _inner = inner;
        _owner = owner;
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.Value);
        _prefix = owner.Value + "/scoped-v1/";
        // Length framing keeps even owner ids containing separators distinct.
        _ownerTag = FormattableString.Invariant($"rook.scoped-secret.v1:{owner.Value.Length}:{owner.Value}:");
    }

    /// <summary>Stores the value under a reference only this plugin can present.</summary>
    public async Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        var stored = await _inner.StoreAsync(_ownerTag + value, ct);
        return new SecretRef(_prefix + stored.Value);
    }

    /// <summary>Runs <paramref name="use"/> with the plaintext, after proving the reference is
    /// this plugin's own.</summary>
    public Task<T> UseAsync<T>(SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(use);
        return _inner.UseAsync(UnderlyingReference(reference), value => use(Unwrap(value)), ct);
    }

    /// <summary>Deletes only after verifying ownership against the stored value.</summary>
    public async Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
    {
        var innerReference = UnderlyingReference(reference);
        await _inner.UseAsync(innerReference, value =>
        {
            VerifyOwner(value);
            return Task.FromResult(true);
        }, ct);
        await _inner.DeleteAsync(innerReference, ct);
    }

    private SecretRef UnderlyingReference(SecretRef reference)
    {
        if (reference.Value is not { } value || !value.StartsWith(_prefix, StringComparison.Ordinal)
            || value.Length == _prefix.Length)
            throw NotOwned();

        return new SecretRef(value[_prefix.Length..]);
    }

    private string Unwrap(string value)
    {
        VerifyOwner(value);
        return value[_ownerTag.Length..];
    }

    private void VerifyOwner(string value)
    {
        if (!value.StartsWith(_ownerTag, StringComparison.Ordinal))
            throw NotOwned();
    }

    private InvalidOperationException NotOwned() => new(
        $"secret reference is not owned by {_owner.Value}: the vault refuses to reach another plugin's secrets");
}
