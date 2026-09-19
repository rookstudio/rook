using System.Net;

namespace Re.Application.Tests.Metadata;

internal sealed class RecordingTransport : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _responses = [];

    public int RequestCount { get; private set; }
    public List<Uri> RequestedUris { get; } = [];

    public void Respond(HttpStatusCode status, byte[]? body = null, Uri? location = null)
    {
        _responses.Enqueue((_, _) =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new ByteArrayContent(body ?? []),
            };
            response.Headers.Location = location;
            return Task.FromResult(response);
        });
    }

    public void Respond(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response) =>
        _responses.Enqueue(response);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        RequestCount++;
        RequestedUris.Add(request.RequestUri!);
        return _responses.Dequeue()(request, cancellationToken);
    }
}

internal sealed class RecordingAudit : Re.Application.Metadata.IMetadataAuditSink
{
    public List<Re.Application.Metadata.MetadataAuditEvent> Events { get; } = [];

    public void Record(Re.Application.Metadata.MetadataAuditEvent auditEvent) => Events.Add(auditEvent);
}

internal sealed class LengthlessContent(byte[] bytes) : HttpContent
{
    protected override Task SerializeToStreamAsync(
        Stream stream,
        TransportContext? context) => stream.WriteAsync(bytes).AsTask();

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}
