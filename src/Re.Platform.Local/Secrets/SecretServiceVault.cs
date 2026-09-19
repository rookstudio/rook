using System.Security.Cryptography;
using Re.Abi;

namespace Re.Platform.Local.Secrets;

/// <summary>Stores secrets in the Linux Secret Service behind stable opaque references.</summary>
public sealed class SecretServiceVault : ISecretVault
{
    private const string ReferencePrefix = "ss1:";
    private const int IdBytes = 16;
    private readonly ISecretServiceBackend _backend;

    /// <summary>Creates a vault backed by the installed <c>secret-tool</c> client.</summary>
    public SecretServiceVault()
        : this(new SecretToolBackend())
    {
    }

    internal SecretServiceVault(ISecretServiceBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    /// <inheritdoc />
    public async Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        ct.ThrowIfCancellationRequested();

        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(IdBytes));
        await _backend.StoreAsync(id, value, ct).ConfigureAwait(false);
        return new SecretRef(ReferencePrefix + id);
    }

    /// <inheritdoc />
    public async Task<T> UseAsync<T>(
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(use);
        var id = Parse(reference);
        ct.ThrowIfCancellationRequested();

        var value = await _backend.LookupAsync(id, ct).ConfigureAwait(false)
            ?? throw new SecretNotFoundException();
        ct.ThrowIfCancellationRequested();
        return await use(value).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
    {
        var id = Parse(reference);
        ct.ThrowIfCancellationRequested();
        if (!await _backend.DeleteAsync(id, ct).ConfigureAwait(false))
            throw new SecretNotFoundException();
    }

    private static string Parse(SecretRef reference)
    {
        var value = reference.Value;
        if (value is null || value.Length != ReferencePrefix.Length + (IdBytes * 2)
            || !value.StartsWith(ReferencePrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException("The secret reference is not a valid Secret Service reference.",
                nameof(reference));
        }

        var id = value[ReferencePrefix.Length..];
        if (id.Any(character => character is not (>= '0' and <= '9')
                and not (>= 'a' and <= 'f')))
        {
            throw new ArgumentException("The secret reference is not a valid Secret Service reference.",
                nameof(reference));
        }

        return id;
    }
}
