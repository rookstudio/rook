using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Accounts.Minecraft;

/// <summary>Indicates that the stored Ely.by session cannot be refreshed.</summary>
public sealed class ElyByAccountRefreshUnavailableException : Exception
{
    internal ElyByAccountRefreshUnavailableException()
        : base("The Ely.by session does not contain a refresh token.")
    {
    }
}

/// <summary>Indicates that Ely.by credential refresh or the profile fetch failed.</summary>
public sealed class ElyByAccountRefreshException : Exception
{
    internal ElyByAccountRefreshException()
        : base("Ely.by account refresh failed.")
    {
    }
}

/// <summary>Refreshes Ely.by OAuth credentials and reads the current Minecraft profile.</summary>
public sealed class ElyByAccountRefreshProvider : IMinecraftAccountProviderAdapter
{
    // ReLib.Auth.ElyBy owns the same grant, but only against an in-memory cached session; a stored
    // credential is refreshed here with the identical form and scope so the round trip is offline
    // testable and no launcher state has to live inside the authenticator instance.
    private static readonly Uri TokenEndpoint = new("https://account.ely.by/api/oauth2/v1/token");
    private static readonly Uri ProfileEndpoint = new("https://account.ely.by/api/account/v1/info");
    private const string Scope = "account_info minecraft_server_session offline_access";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _clientId;

    /// <summary>Creates a refresh provider over the shared application HTTP client.</summary>
    public ElyByAccountRefreshProvider(HttpClient http, string clientId)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        _http = http;
        _clientId = clientId;
    }

    /// <inheritdoc />
    public string Provider => MinecraftAccountProviders.ElyBy;

    /// <inheritdoc />
    public async Task<ProviderRefreshResult> RefreshAsync(
        MinecraftCredentialBundle current,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (string.IsNullOrWhiteSpace(current.RefreshToken))
            throw new ElyByAccountRefreshUnavailableException();

        try
        {
            var oauth = await RefreshElyByTokenAsync(current.RefreshToken, ct);
            var profile = await FetchProfileAsync(oauth.AccessToken, ct);

            return new ProviderRefreshResult(
                profile.Uuid ?? profile.Id.ToString(CultureInfo.InvariantCulture),
                profile.Username ?? "Unknown",
                oauth.ExpiresIn is { } expiresIn
                    ? DateTimeOffset.UtcNow.AddSeconds(expiresIn)
                    : null,
                new MinecraftCredentialBundle
                {
                    AccessToken = oauth.AccessToken,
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
            throw new ElyByAccountRefreshException();
        }
    }

    private async Task<OAuthTokenResponse> RefreshElyByTokenAsync(
        string refreshToken,
        CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = Scope,
        });
        using var response = await _http.PostAsync(TokenEndpoint, content, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<OAuthTokenResponse>(JsonOptions, ct)
            ?? throw new JsonException("The token response was empty.");
    }

    private async Task<ElyByProfileResponse> FetchProfileAsync(string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ProfileEndpoint);
        request.Headers.Authorization = new("Bearer", accessToken);
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ElyByProfileResponse>(JsonOptions, ct)
            ?? throw new JsonException("The profile response was empty.");
    }

    private sealed record OAuthTokenResponse
    {
        [JsonPropertyName("access_token")]
        public required string AccessToken { get; init; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int? ExpiresIn { get; init; }
    }

    private sealed record ElyByProfileResponse
    {
        [JsonPropertyName("id")]
        public int Id { get; init; }

        [JsonPropertyName("username")]
        public string? Username { get; init; }

        [JsonPropertyName("uuid")]
        public string? Uuid { get; init; }
    }
}
