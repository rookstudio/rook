using Re.Abi;
using System.Text.Json;

namespace Re.Accounts.Minecraft;

/// <summary>Secret bundle stored only as one value in an <c>ISecretVault</c>.</summary>
public sealed record MinecraftCredentialBundle
{
    /// <summary>Current secret representation.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Serialized secret representation version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    /// <summary>Minecraft Services access token.</summary>
    public required string AccessToken { get; init; }
    /// <summary>Provider refresh token, when available.</summary>
    public string? RefreshToken { get; init; }
}

/// <summary>Serialization boundary for credential bundles; callers must store its output in a vault.</summary>
public static class MinecraftCredentialBundleCodec
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Serializes a validated bundle for vault storage.</summary>
    public static string Serialize(MinecraftCredentialBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (bundle.SchemaVersion != MinecraftCredentialBundle.CurrentSchemaVersion)
            throw new ArgumentException("Unsupported credential schema version.", nameof(bundle));
        return JsonSerializer.Serialize(bundle, Options);
    }

    /// <summary>Deserializes and validates a bundle read inside a vault callback.</summary>
    public static MinecraftCredentialBundle Deserialize(string serialized)
    {
        var bundle = JsonSerializer.Deserialize<MinecraftCredentialBundle>(serialized, Options)
            ?? throw new InvalidOperationException("The credential bundle is empty.");
        if (bundle.SchemaVersion != MinecraftCredentialBundle.CurrentSchemaVersion)
            throw new InvalidOperationException("The credential bundle schema is unsupported.");
        return bundle;
    }
}

/// <summary>Creates a read-only vault projection exposing only one account's access token.</summary>
public static class MinecraftAccessTokenProjection
{
    /// <summary>Projects the credential bundle behind <paramref name="reference"/> to its access token.</summary>
    public static ISecretVault Create(ISecretVault source, SecretRef reference) =>
        new AccessTokenVault(source, reference);

    private sealed class AccessTokenVault(ISecretVault source, SecretRef expected) : ISecretVault
    {
        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
            Task.FromException<SecretRef>(Refused());

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(use);
            if (reference != expected)
                return Task.FromException<T>(Refused());
            return source.UseAsync(expected, serialized =>
            {
                var bundle = MinecraftCredentialBundleCodec.Deserialize(serialized);
                return use(bundle.AccessToken);
            }, ct);
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
            Task.FromException(Refused());

        private static InvalidOperationException Refused() =>
            new("The projected access token is read-only and account-bound.");
    }
}

/// <summary>Provider-neutral result kept inside the vault callback during refresh.</summary>
public sealed record ProviderRefreshResult(
    string ProfileId,
    string Username,
    DateTimeOffset? ExpiryUtc,
    MinecraftCredentialBundle Credentials);

/// <summary>Adapter implemented by an authentication provider without coupling the domain to its API.</summary>
public interface IMinecraftAccountProviderAdapter
{
    /// <summary>Stable provider identifier matching account metadata.</summary>
    string Provider { get; }

    /// <summary>Exchanges current credentials for a fresh provider session.</summary>
    Task<ProviderRefreshResult> RefreshAsync(
        MinecraftCredentialBundle current,
        CancellationToken ct = default);
}
