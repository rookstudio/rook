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

    /// <summary>Reports whether the Secret Service client is reachable, decided only by resolving the
    /// <c>secret-tool</c> executable on the current <c>PATH</c>. This never stores, uses, or deletes a
    /// secret, so a doctor may call it without any credential side effect. A present client is not a
    /// promise the collection is unlocked; it is the availability signal a health surface reports.</summary>
    public static VaultClientAvailability InspectAvailability() =>
        ResolveOnPath("secret-tool")
            ? VaultClientAvailability.Available
            : VaultClientAvailability.Unavailable;

    private static bool ResolveOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return false;

        foreach (var directory in path.Split(Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, executable);
                if (File.Exists(candidate) && IsExecutable(candidate))
                    return true;
            }
            catch (ArgumentException)
            {
                // A malformed PATH segment is not a client; keep scanning the rest.
            }
        }

        return false;
    }

    private static bool IsExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return true;
        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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
