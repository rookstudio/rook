using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;

namespace Re.Accounts.Minecraft.Tests;

public sealed class MicrosoftAccountRefreshProviderTests
{
    private const string TokenUri =
        "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
    private const string XboxAuthUri = "https://user.auth.xboxlive.com/user/authenticate";
    private const string XstsUri = "https://xsts.auth.xboxlive.com/xsts/authorize";
    private const string MinecraftLoginUri =
        "https://api.minecraftservices.com/authentication/login_with_xbox";
    private const string ProfileUri = "https://api.minecraftservices.com/minecraft/profile";

    [Fact]
    public async Task RefreshPostsExactFormAndCompletesXboxChain()
    {
        var handler = new FakeHandler(HappyResponse);
        using var http = new HttpClient(handler);
        var provider = new MicrosoftAccountRefreshProvider(http, "client-id");

        var result = await provider.RefreshAsync(Current());

        provider.Provider.Should().Be("microsoft");
        result.ProfileId.Should().Be("profile-id");
        result.Username.Should().Be("OnlinePlayer");
        result.Credentials.AccessToken.Should().Be("minecraft-access");
        result.Credentials.RefreshToken.Should().Be("rotated-refresh");
        result.ExpiryUtc.Should().BeAfter(DateTimeOffset.UtcNow);
        handler.Requests.Select(request => request.Uri).Should().Equal(
            TokenUri, XboxAuthUri, XstsUri, MinecraftLoginUri, ProfileUri);

        var tokenRequest = handler.Requests[0];
        tokenRequest.Method.Should().Be(HttpMethod.Post);
        tokenRequest.ContentType.Should().Be("application/x-www-form-urlencoded");
        tokenRequest.Body.Should().Be(
            "client_id=client-id&refresh_token=old-refresh&grant_type=refresh_token&scope=XboxLive.signin+offline_access");
        AssertChainRequests(handler.Requests);
    }

    [Fact]
    public async Task RefreshKeepsOldRefreshTokenWhenMicrosoftDoesNotRotateIt()
    {
        var handler = new FakeHandler((request, ct) => HappyResponse(request, ct, false));
        using var http = new HttpClient(handler);
        var provider = new MicrosoftAccountRefreshProvider(http, "client-id");

        var result = await provider.RefreshAsync(Current());

        result.Credentials.RefreshToken.Should().Be("old-refresh");
    }

    [Fact]
    public async Task MissingRefreshTokenFailsWithoutHttp()
    {
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("HTTP called"));
        using var http = new HttpClient(handler);
        var provider = new MicrosoftAccountRefreshProvider(http, "client-id");
        var current = Current() with { RefreshToken = null };

        var action = () => provider.RefreshAsync(current);

        await action.Should().ThrowAsync<MicrosoftAccountRefreshUnavailableException>()
            .WithMessage("*does not contain a refresh token*");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task CancellationReachesHttpCalls()
    {
        CancellationToken observed = default;
        var handler = new FakeHandler(async (_, ct) =>
        {
            observed = ct;
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("unreachable");
        });
        using var http = new HttpClient(handler);
        var provider = new MicrosoftAccountRefreshProvider(http, "client-id");
        using var cancellation = new CancellationTokenSource();

        var refresh = provider.RefreshAsync(Current(), cancellation.Token);
        await WaitUntilAsync(() => observed.CanBeCanceled);
        cancellation.Cancel();
        var action = async () => await refresh;

        await action.Should().ThrowAsync<OperationCanceledException>();
        observed.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task FailureDoesNotExposeResponseOrTokenSentinels()
    {
        const string tokenSentinel = "secret-token-sentinel";
        const string descriptionSentinel = "secret-description-sentinel";
        var handler = new FakeHandler((_, _) => Task.FromResult(Response(
            HttpStatusCode.BadRequest,
            $$"""{"error":"invalid_grant","error_description":"{{descriptionSentinel}}","token":"{{tokenSentinel}}"}""")));
        using var http = new HttpClient(handler);
        var provider = new MicrosoftAccountRefreshProvider(http, "client-id");

        var action = () => provider.RefreshAsync(Current() with { RefreshToken = tokenSentinel });

        var exception = (await action.Should()
            .ThrowAsync<MicrosoftAccountRefreshException>()).Which;
        exception.ToString().Should().NotContain(tokenSentinel);
        exception.ToString().Should().NotContain(descriptionSentinel);
        exception.Message.Should().Be("Microsoft account refresh failed.");
    }

    private static MinecraftCredentialBundle Current() => new()
    {
        AccessToken = "old-access",
        RefreshToken = "old-refresh",
    };

    private static Task<HttpResponseMessage> HappyResponse(
        HttpRequestMessage request,
        CancellationToken ct) => HappyResponse(request, ct, true);

    private static Task<HttpResponseMessage> HappyResponse(
        HttpRequestMessage request,
        CancellationToken ct,
        bool rotateRefresh)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(request.RequestUri!.AbsoluteUri switch
        {
            TokenUri => Json(rotateRefresh
                ? """{"access_token":"msa-access","refresh_token":"rotated-refresh"}"""
                : """{"access_token":"msa-access"}"""),
            XboxAuthUri => Json(
                """{"Token":"xbox-token","DisplayClaims":{"xui":[{"uhs":"user-hash"}]}}"""),
            XstsUri => Json(
                """{"Token":"xsts-token","DisplayClaims":{"xui":[{"uhs":"user-hash"}]}}"""),
            MinecraftLoginUri => Json(
                """{"access_token":"minecraft-access","expires_in":3600}"""),
            ProfileUri => Json("""{"id":"profile-id","name":"OnlinePlayer"}"""),
            _ => throw new InvalidOperationException($"Unexpected endpoint: {request.RequestUri}"),
        });
    }

    private static void AssertChainRequests(IReadOnlyList<CapturedRequest> requests)
    {
        requests[1].Method.Should().Be(HttpMethod.Post);
        JsonDocument.Parse(requests[1].Body).RootElement
            .GetProperty("Properties").GetProperty("RpsTicket").GetString()
            .Should().Be("d=msa-access");

        requests[2].Method.Should().Be(HttpMethod.Post);
        JsonDocument.Parse(requests[2].Body).RootElement
            .GetProperty("Properties").GetProperty("UserTokens")[0].GetString()
            .Should().Be("xbox-token");

        requests[3].Method.Should().Be(HttpMethod.Post);
        JsonDocument.Parse(requests[3].Body).RootElement
            .GetProperty("identityToken").GetString()
            .Should().Be("XBL3.0 x=user-hash;xsts-token");

        requests[4].Method.Should().Be(HttpMethod.Get);
        requests[4].Authorization.Should().Be("Bearer minecraft-access");
    }

    private static HttpResponseMessage Json(string body) => Response(HttpStatusCode.OK, body);

    private static HttpResponseMessage Response(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
            await Task.Delay(1);
        condition().Should().BeTrue();
    }

    private sealed class FakeHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri!.AbsoluteUri,
                request.Content?.Headers.ContentType?.MediaType,
                request.Content is null
                    ? string.Empty
                    : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Headers.Authorization?.ToString()));
            return await respond(request, cancellationToken);
        }
    }

    private sealed record CapturedRequest(
        HttpMethod Method,
        string Uri,
        string? ContentType,
        string Body,
        string? Authorization);
}
