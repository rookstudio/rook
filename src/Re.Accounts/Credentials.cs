using Re.Abi;
using System.Text.Json;

namespace Re.Accounts;

/// <summary>A provider credential bundle stored only as one value in an <see cref="ISecretVault"/>.
/// The account module never interprets provider-specific fields; it hands the access token to the
/// consumer through a read-only projection.</summary>
public sealed record AccountCredential
{
    /// <summary>Current secret representation.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Serialized secret representation version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    /// <summary>Provider access token.</summary>
    public required string AccessToken { get; init; }
    /// <summary>Provider refresh token, when available.</summary>
    public string? RefreshToken { get; init; }
}

/// <summary>Serialization boundary for credential bundles; callers must store its output in a vault.</summary>
public static class AccountCredentialCodec
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Serializes a validated bundle for vault storage.</summary>
    public static string Serialize(AccountCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (credential.SchemaVersion != AccountCredential.CurrentSchemaVersion)
            throw new ArgumentException("Unsupported credential schema version.", nameof(credential));
        return JsonSerializer.Serialize(credential, Options);
    }

    /// <summary>Deserializes and validates a bundle read inside a vault callback.</summary>
    public static AccountCredential Deserialize(string serialized)
    {
        var credential = JsonSerializer.Deserialize<AccountCredential>(serialized, Options)
            ?? throw new InvalidOperationException("The credential bundle is empty.");
        if (credential.SchemaVersion != AccountCredential.CurrentSchemaVersion)
            throw new InvalidOperationException("The credential bundle schema is unsupported.");
        return credential;
    }

    /// <summary>Projects a credential bundle to its access token without exposing the rest.</summary>
    public static AccountCredentialProjection ProjectAccessToken(
        ISecretVault source,
        SecretRef reference) =>
        new(source, reference);

    /// <summary>Reads one credential bundle through a vault callback.</summary>
    public static Task<AccountCredential> ReadAsync(
        ISecretVault vault,
        SecretRef reference,
        CancellationToken ct = default) =>
        vault.UseAsync(reference, serialized => Task.FromResult(Deserialize(serialized)), ct);
}

/// <summary>A read-only vault projection exposing only the access token of one account credential.</summary>
public sealed class AccountCredentialProjection : ISecretVault
{
    private readonly ISecretVault _source;
    private readonly SecretRef _expected;

    internal AccountCredentialProjection(ISecretVault source, SecretRef expected)
    {
        _source = source;
        _expected = expected;
    }

    /// <summary>The account credential reference this projection is bound to.</summary>
    public SecretRef Reference => _expected;

    /// <inheritdoc />
    public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
        Task.FromException<SecretRef>(Refused());

    /// <inheritdoc />
    public Task<T> UseAsync<T>(
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(use);
        if (reference != _expected)
            return Task.FromException<T>(Refused());
        return _source.UseAsync(_expected, serialized =>
            use(AccountCredentialCodec.Deserialize(serialized).AccessToken), ct);
    }

    /// <inheritdoc />
    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
        Task.FromException(Refused());

    private static InvalidOperationException Refused() =>
        new("The projected access token is read-only and account-bound.");
}
