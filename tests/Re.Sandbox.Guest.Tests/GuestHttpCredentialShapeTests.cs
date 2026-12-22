using System.Net.Http;
using System.Text.Json;
using FluentAssertions;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestHttpCredentialShapeTests
{
    [Fact]
    public async Task AutomaticHostCredentialInjectionNeedsNoSecretInTheGuestWireRequest()
    {
        var transport = new FakeHostTransport().On(
            GuestHttpMessageHandler.Operation,
            arguments =>
            {
                using var document = JsonDocument.Parse(arguments);
                var headers = document.RootElement.GetProperty("headers")
                    .EnumerateArray()
                    .Select(header => header.GetProperty("name").GetString())
                    .ToArray();
                headers.Should().Equal("X-Guest");
                arguments.Should().NotContain("Authorization");
                arguments.Should().NotContain("secret");
                return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                    true,
                    JsonDocument.Parse(
                        """{"status":200,"headers":[{"name":"X-Test","values":["ok"]}],"bodyBase64":"aGk="}""")
                        .RootElement.Clone()));
            });
        using var client = new HttpClient(
            new GuestHttpMessageHandler(
                new GuestHostCaller(transport),
                TimeSpan.FromSeconds(30)),
            disposeHandler: true);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://api.example.com/v1/resource");
        request.Headers.TryAddWithoutValidation("X-Guest", "yes");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("hi");
        response.Headers.GetValues("X-Test").Should().Equal("ok");
        var call = transport.Calls.Should().ContainSingle().Subject;
        call.Operation.Should().Be("http.request");
        call.ResourceId.Should().BeNull();
    }
}
