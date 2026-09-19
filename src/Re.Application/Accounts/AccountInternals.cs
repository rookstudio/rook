using Re.Abi;

namespace Re.Application.Accounts;

/// <summary>Provider-private durable account state; never return it from a product operation.</summary>
internal sealed record StoredProductAccount(
    ProductAccount Account,
    SecretRef? CredentialHandle);

/// <summary>Durable account metadata boundary owned by the application composition.</summary>
internal interface IProductAccountRepository
{
    Task<StoredProductAccount?> GetAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<StoredProductAccount>> ListAsync(CancellationToken ct = default);
    Task SaveAsync(StoredProductAccount account, CancellationToken ct = default);
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
    Task SelectAsync(string id, CancellationToken ct = default);
    Task<StoredProductAccount?> GetSelectedAsync(CancellationToken ct = default);
}

internal static class AccountCredentialCodec
{
    private const string Prefix = "account-credential-v1:";

    public static string Encode(ProviderCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        var json = System.Text.Json.JsonSerializer.Serialize(credential);
        return Prefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));
    }

    public static ProviderCredential Decode(string value)
    {
        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("The stored account credential has an unsupported version.");

        try
        {
            var json = System.Text.Encoding.UTF8.GetString(
                Convert.FromBase64String(value[Prefix.Length..]));
            return System.Text.Json.JsonSerializer.Deserialize<ProviderCredential>(json)
                ?? throw new InvalidOperationException("The stored account credential is empty.");
        }
        catch (Exception exception) when (
            exception is FormatException or System.Text.Json.JsonException)
        {
            throw new InvalidOperationException("The stored account credential is invalid.");
        }
    }
}
