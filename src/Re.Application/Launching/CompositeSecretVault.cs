using Re.Abi;
using Re.Host;

namespace Re.Application.Launching;

/// <summary>One read-only vault over several operation-scoped launch leases. The kernel accepts a
/// single <see cref="ISecretVault"/>; a launch that needs two provider tokens therefore gets one
/// router keyed by the opaque alias each lease issued, not a new kernel contract.</summary>
internal sealed class CompositeSecretVault : ISecretVault, IDisposable
{
    private readonly Dictionary<SecretRef, ISecretVault> _vaults = [];
    private readonly IReadOnlyList<LaunchSecretLease> _leases;
    private bool _disposed;

    internal CompositeSecretVault(IReadOnlyList<LaunchSecretLease> leases)
    {
        ArgumentNullException.ThrowIfNull(leases);
        _leases = leases;
        foreach (var lease in leases)
            _vaults.Add(lease.Alias, lease.Vault);
    }

    /// <summary>The kernel only reads launch material; it can never mint or delete a provider
    /// secret through this view.</summary>
    public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
        throw new InvalidOperationException("A launch secret vault is read-only.");

    /// <summary>Routes one alias to the lease that issued it. Unknown aliases are refused before
    /// any source vault is touched.</summary>
    public Task<T> UseAsync<T>(
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(use);
        if (!_vaults.TryGetValue(reference, out var vault))
        {
            throw new InvalidOperationException(
                "The secret alias is unavailable for this operation.");
        }
        return vault.UseAsync(reference, use, ct);
    }

    /// <summary>The kernel cannot delete a lease; disposal below revokes every alias.</summary>
    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
        throw new InvalidOperationException("A launch secret vault is read-only.");

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        for (var i = _leases.Count - 1; i >= 0; i--)
            _leases[i].Dispose();
    }
}
