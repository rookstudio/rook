using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The redirect consent is enforced at the transport, not in a canned handler: a real
/// loopback server answers the first hop and the fetcher must refuse before requesting the second.</summary>
public sealed class FetchLoopbackTests
{
    [Fact]
    public async Task ARedirectOutsideTheConsentedPrefixIsRefusedBeforeTheNextRequest()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var requests = 0;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            await ReadRequestAsync(stream);
            Interlocked.Increment(ref requests);
            var response = Encoding.ASCII.GetBytes(
                "HTTP/1.1 302 Found\r\nLocation: /outside/secret\r\nContent-Length: 0\r\n" +
                "Connection: close\r\n\r\n");
            await stream.WriteAsync(response);
        });

        var start = $"http://127.0.0.1:{port}/allowed/start";
        var broker = new CapabilityBroker(
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["net"] = [start],
            });
        var step = new StepEnvelope(
            new StepId("fetch"),
            [new Effect("net", start, Write: false, ExactBytes: 1)],
            Reversibility.Irreversible,
            Interruptible: false,
            new Payload("test/fetch@1", default));
        using var capability = await broker.IssueAsync(step, CancellationToken.None);
        using var fetcher = new HttpFetcher();
        var bounded = fetcher.Within([$"http://127.0.0.1:{port}/allowed/"]);

        var fetch = () => bounded.FetchAsync(
            capability,
            new Effect("net", start, Write: false, ExactBytes: 1),
            new MemoryStream(),
            CancellationToken.None);

        await fetch.Should().ThrowAsync<CapabilityRefusedException>()
            .Where(exception => exception.Diagnostic.Code == "capability.denied");
        await server;
        requests.Should().Be(1, "the redirected hop must never reach the socket");
        listener.Stop();
    }

    private static async Task ReadRequestAsync(NetworkStream stream)
    {
        var buffer = new byte[1024];
        var seen = new StringBuilder();
        while (!seen.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0)
                return;
            seen.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }
    }
}
