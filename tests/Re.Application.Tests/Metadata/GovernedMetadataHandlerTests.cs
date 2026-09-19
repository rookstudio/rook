using System.Net;
using FluentAssertions;
using Re.Application.Metadata;

namespace Re.Application.Tests.Metadata;

public sealed class GovernedMetadataHandlerTests
{
    private static readonly MetadataSourceDeclaration Source =
        new("mojang", new Uri("https://meta.example.test/v1/"), 8);

    [Fact]
    public async Task Refuses_without_scope_before_transport()
    {
        var transport = new RecordingTransport();
        using var client = new HttpClient(new GovernedMetadataHandler(transport));

        var act = () => client.GetAsync("https://meta.example.test/v1/index.json");

        (await act.Should().ThrowAsync<MetadataAccessException>()).Which.Code
            .Should().Be("metadata.scope.required");
        transport.RequestCount.Should().Be(0);
    }

    [Fact]
    public async Task Scope_attenuates_access_to_path_prefix()
    {
        var transport = new RecordingTransport();
        using var client = new HttpClient(new GovernedMetadataHandler(transport));
        using var scope = MetadataOperationScope.Open("minecraft", "op-1", [Source]);

        var act = () => client.GetAsync("https://meta.example.test/v10/index.json");

        (await act.Should().ThrowAsync<MetadataAccessException>()).Which.Code
            .Should().Be("metadata.source.refused");
        transport.RequestCount.Should().Be(0);
    }

    [Fact]
    public async Task Checks_redirect_target_before_second_request()
    {
        var transport = new RecordingTransport();
        transport.Respond(HttpStatusCode.Redirect, location: new Uri("https://outside.example/file"));
        using var client = new HttpClient(new GovernedMetadataHandler(transport));
        using var scope = MetadataOperationScope.Open("minecraft", "op-2", [Source]);

        var act = () => client.GetAsync("https://meta.example.test/v1/index.json");

        (await act.Should().ThrowAsync<MetadataAccessException>()).Which.Code
            .Should().Be("metadata.source.refused");
        transport.RequestCount.Should().Be(1);
    }

    [Fact]
    public async Task Rejects_stream_that_exceeds_source_ceiling()
    {
        var transport = new RecordingTransport();
        transport.Respond((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new LengthlessContent(new byte[9]),
        }));
        using var client = new HttpClient(new GovernedMetadataHandler(transport));
        using var scope = MetadataOperationScope.Open("minecraft", "op-3", [Source]);

        var act = () => client.GetAsync("https://meta.example.test/v1/index.json");

        (await act.Should().ThrowAsync<MetadataAccessException>()).Which.Code
            .Should().Be("metadata.body.oversized");
    }

    [Fact]
    public async Task Rejects_body_shorter_than_exact_bound()
    {
        var transport = new RecordingTransport();
        transport.Respond(HttpStatusCode.OK, [1, 2]);
        using var client = new HttpClient(new GovernedMetadataHandler(transport));
        using var scope = MetadataOperationScope.Open("minecraft", "op-4", [Source]);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://meta.example.test/v1/index.json");
        request.Options.Set(MetadataRequestOptions.ExactResponseBytes, 3);

        var act = () => client.SendAsync(request);

        (await act.Should().ThrowAsync<MetadataAccessException>()).Which.Code
            .Should().Be("metadata.body.length");
    }

    [Fact]
    public async Task Cancellation_propagates_and_is_audited()
    {
        var transport = new RecordingTransport();
        transport.Respond(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var audit = new RecordingAudit();
        using var client = new HttpClient(new GovernedMetadataHandler(transport, audit));
        using var scope = MetadataOperationScope.Open("minecraft", "op-5", [Source]);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var act = () => client.GetAsync("https://meta.example.test/v1/index.json", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        audit.Events.Should().ContainSingle().Which.Outcome.Should().Be(MetadataAuditOutcome.Canceled);
    }

    [Fact]
    public async Task Offline_scope_refuses_before_transport()
    {
        var transport = new RecordingTransport();
        using var client = new HttpClient(new GovernedMetadataHandler(transport));
        using var scope = MetadataOperationScope.Open(
            "minecraft", "op-6", [], MetadataNetworkPolicy.Offline);

        var act = () => client.GetAsync("https://meta.example.test/v1/index.json");

        (await act.Should().ThrowAsync<MetadataAccessException>()).Which.Code
            .Should().Be("metadata.network.offline");
        transport.RequestCount.Should().Be(0);
    }

    [Fact]
    public async Task Audit_omits_query_and_credentials()
    {
        var transport = new RecordingTransport();
        var audit = new RecordingAudit();
        using var client = new HttpClient(new GovernedMetadataHandler(transport, audit));
        using var scope = MetadataOperationScope.Open("minecraft", "op-7", [Source]);
        const string secret = "credential-sentinel";

        var act = () => client.GetAsync(
            $"https://meta.example.test/v10/index.json?token={secret}");

        await act.Should().ThrowAsync<MetadataAccessException>();
        audit.Events.Should().ContainSingle();
        audit.Events[0].Resource.Should().NotContain("token").And.NotContain(secret);
        audit.Events[0].ToString().Should().NotContain(secret);
    }
}
