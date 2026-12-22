using Re.Abi;

namespace Re.Accounts;

/// <summary>A capability-specific request for derived session material. Parameters are
/// provider-neutral hints, never a provider id switch.</summary>
public sealed record AccountSessionRequest(
    string Capability,
    IReadOnlyDictionary<string, string>? Parameters = null);

/// <summary>One named value a provider derived from an account session, such as an identity token
/// and a session token. The name is stable within the capability; the consumer chooses the
/// process-boundary placeholder. <see cref="Secret"/> is true unless the provider explicitly marks
/// the value as safe public profile metadata that may be shown to a guest module.</summary>
public sealed record AccountSessionValue(string Name, string Value, bool Secret = true);

/// <summary>The values and expiry a provider returns for one derived session.</summary>
public sealed record AccountSessionResult(
    IReadOnlyList<AccountSessionValue> Values,
    DateTimeOffset? ExpiryUtc = null);

/// <summary>Implemented by an account provider that can derive game-specific material from an
/// account access token. The provider never writes to the account vault; the account service owns
/// the operation-scoped lease.</summary>
public interface IAccountSessionProvider
{
    /// <summary>Derives the named values for one capability. The access token is a short-lived
    /// projection and must not be retained beyond this call.</summary>
    Task<AccountSessionResult> CreateSessionAsync(
        Account account,
        string accessToken,
        AccountSessionRequest request,
        CancellationToken ct = default);
}

/// <summary>One operation-scoped value leased from a provider. <see cref="Source"/> stays with
/// the lease; only the reference and name cross into a launch description. <see cref="Secret"/>
/// is false only when the provider explicitly marked the value as safe visible metadata.</summary>
public sealed record AccountSecretMaterial(
    PluginId Provider,
    ISecretVault Source,
    SecretRef Reference,
    string Name,
    DateTimeOffset? ExpiryUtc = null,
    bool Secret = true);

/// <summary>A disposable set of derived session values. Disposing deletes every value the lease
/// stored, best-effort, in reverse order.</summary>
public sealed class AccountSessionLease : IAsyncDisposable
{
    private readonly SessionSecretVault _source;

    internal AccountSessionLease(
        SessionSecretVault source,
        IReadOnlyList<AccountSecretMaterial> materials,
        DateTimeOffset? expiresUtc)
    {
        _source = source;
        Materials = materials;
        ExpiresUtc = expiresUtc;
    }

    /// <summary>The named values, each with its own vault reference and expiry.</summary>
    public IReadOnlyList<AccountSecretMaterial> Materials { get; }

    /// <summary>The earliest expiry among the account credential and the provider result.</summary>
    public DateTimeOffset? ExpiresUtc { get; }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _source.DisposeAsync();
}

/// <summary>Tracks every value an operation stored so the lease can remove them even when the
/// provider or caller did not keep the individual references.</summary>
internal sealed class SessionSecretVault(ISecretVault inner) : ISecretVault, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly List<SecretRef> _references = [];
    private readonly HashSet<SecretRef> _allowed = [];
    private bool _disposed;

    public async Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var reference = await inner.StoreAsync(value, ct).ConfigureAwait(false);
        lock (_gate)
        {
            _references.Add(reference);
            _allowed.Add(reference);
        }
        return reference;
    }

    public Task<T> UseAsync<T>(
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(use);
        lock (_gate)
        {
            if (!_allowed.Contains(reference))
            {
                throw new InvalidOperationException(
                    "The secret alias is unavailable for this operation.");
            }
        }
        return inner.UseAsync(reference, use, ct);
    }

    public async Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (!_allowed.Remove(reference))
            {
                throw new InvalidOperationException(
                    "The secret alias is unavailable for this operation.");
            }
        }
        var deleted = false;
        try
        {
            await inner.DeleteAsync(reference, ct).ConfigureAwait(false);
            deleted = true;
        }
        catch (KeyNotFoundException)
        {
            // Already gone; dropping the tracking entry is the correct cleanup.
            deleted = true;
        }
        finally
        {
            // A transient failure keeps the reference for the lease's final sweep. Removing it
            // before the delete succeeds would lose the only record of the value.
            if (deleted)
            {
                lock (_gate)
                    _references.Remove(reference);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        SecretRef[] references;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            references = _references.ToArray();
            _allowed.Clear();
        }

        for (var i = references.Length - 1; i >= 0; i--)
        {
            try
            {
                await inner.DeleteAsync(references[i], CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException
                or InvalidOperationException or KeyNotFoundException)
            {
                // A short-lived value that outlives the launch is still bounded by the operation.
                // A failed cleanup must not hide the launch result; an already-missing value is
                // the same successful end state.
            }
        }
    }
}
