using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ReLib.Auth.Microsoft.XboxLive;

namespace Re.Accounts.Minecraft;

/// <summary>Indicates that the stored Microsoft session cannot be refreshed.</summary>
public sealed class MicrosoftAccountRefreshUnavailableException : Exception
{
    internal MicrosoftAccountRefreshUnavailableException()
        : base("The Microsoft session does not contain a refresh token.")
    {
    }
}

/// <summary>Indicates that Microsoft credential refresh or a downstream identity exchange failed.</summary>
public sealed class MicrosoftAccountRefreshException : Exception
{
    internal MicrosoftAccountRefreshException()
        : base("Microsoft account refresh failed.")
    {
    }
}

/// <summary>Refreshes Microsoft OAuth credentials and exchanges them for a Minecraft session.</summary>
public sealed class MicrosoftAccountRefreshProvider : IMinecraftAccountProviderAdapter
{
    private static readonly Uri TokenEndpoint = new(
        "https://login.microsoftonline.com/consumers/oauth2/v2.0/token");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _clientId;

    /// <summary>Creates a refresh provider over the shared application HTTP client.</summary>
    public MicrosoftAccountRefreshProvider(HttpClient http, string clientId)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        _http = http;
        _clientId = clientId;
    }

    /// <inheritdoc />
    public string Provider => MinecraftAccountProviders.Microsoft;

    /// <inheritdoc />
    public async Task<ProviderRefreshResult> RefreshAsync(
        MinecraftCredentialBundle current,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (string.IsNullOrWhiteSpace(current.RefreshToken))
            throw new MicrosoftAccountRefreshUnavailableException();

        try
        {
            var oauth = await RefreshMicrosoftTokenAsync(current.RefreshToken, ct);
            var exchanger = new XboxLiveTokenExchanger(_http);
            var xbox = await exchanger.AuthenticateWithXboxAsync(oauth.AccessToken, ct);
            var xsts = await exchanger.AuthorizeWithXstsAsync(xbox.Token, ct);
            var minecraft = await exchanger.LoginWithXboxAsync(xsts, ct);
            var profile = await exchanger.GetProfileAsync(minecraft.AccessToken, ct);

            return new ProviderRefreshResult(
                profile.Id,
                profile.Name,
                DateTimeOffset.UtcNow.AddSeconds(minecraft.ExpiresIn),
                new MinecraftCredentialBundle
                {
                    AccessToken = minecraft.AccessToken,
                    RefreshToken = string.IsNullOrWhiteSpace(oauth.RefreshToken)
                        ? current.RefreshToken
                        : oauth.RefreshToken,
                });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            throw new MicrosoftAccountRefreshException();
        }
    }

    private async Task<OAuthTokenResponse> RefreshMicrosoftTokenAsync(
        string refreshToken,
        CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
            ["scope"] = "XboxLive.signin offline_access",
        });
        using var response = await _http.PostAsync(TokenEndpoint, content, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<OAuthTokenResponse>(JsonOptions, ct)
            ?? throw new JsonException("The token response was empty.");
    }

    private sealed record OAuthTokenResponse
    {
        [JsonPropertyName("access_token")]
        public required string AccessToken { get; init; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }
    }
}
