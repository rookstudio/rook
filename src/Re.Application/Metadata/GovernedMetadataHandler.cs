using System.Net;

namespace Re.Application.Metadata;

/// <summary>Request options used by <see cref="GovernedMetadataHandler"/>.</summary>
public static class MetadataRequestOptions
{
    /// <summary>An optional exact response body length.</summary>
    public static HttpRequestOptionsKey<long> ExactResponseBytes { get; } =
        new("Re.Application.Metadata.ExactResponseBytes");

    /// <summary>An optional per-request ceiling that can only attenuate the source ceiling.</summary>
    public static HttpRequestOptionsKey<long> MaxResponseBytes { get; } =
        new("Re.Application.Metadata.MaxResponseBytes");
}

/// <summary>A bounded metadata transport that requires an active operation scope.</summary>
public sealed class GovernedMetadataHandler : DelegatingHandler
{
    private const int MaximumRedirects = 10;
    private readonly IMetadataAuditSink _audit;

    /// <summary>Wraps a transport whose automatic redirects and decompression are disabled.</summary>
    public GovernedMetadataHandler(
        HttpMessageHandler innerHandler,
        IMetadataAuditSink? audit = null)
        : base(innerHandler ?? throw new ArgumentNullException(nameof(innerHandler)))
    {
        _audit = audit ?? NullMetadataAuditSink.Instance;
    }

    /// <summary>Creates the production transport with redirects and decompression disabled.</summary>
    public static GovernedMetadataHandler CreateDefault(IMetadataAuditSink? audit = null) =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
        }, audit);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
        {
            throw new MetadataAccessException(
                "metadata.method.refused",
                $"Metadata transport does not allow method {request.Method.Method}.");
        }
        if (request.Headers.Authorization is not null || request.Headers.Contains("Cookie"))
        {
            throw new MetadataAccessException(
                "metadata.credentials.refused",
                "Metadata transport does not accept credential-bearing requests.");
        }

        var target = request.RequestUri;
        MetadataOperationScope? scope = null;
        MetadataSourceDeclaration? source = null;
        try
        {
            if (target is null || !target.IsAbsoluteUri)
                throw new MetadataAccessException("metadata.uri.invalid", "Metadata URI must be absolute.");
            scope = MetadataOperationScope.Require();
            source = scope.Demand(target);
            var exact = ReadPositiveOption(request, MetadataRequestOptions.ExactResponseBytes);
            var requestedMax = ReadPositiveOption(request, MetadataRequestOptions.MaxResponseBytes);
            var maxBytes = requestedMax.HasValue
                ? Math.Min(source.MaxResponseBytes, requestedMax.Value)
                : source.MaxResponseBytes;
            if (exact > maxBytes)
            {
                throw new MetadataAccessException(
                    "metadata.bound.refused",
                    "The exact response size exceeds the granted response ceiling.");
            }

            var currentRequest = request;
            for (var redirects = 0; ; redirects++)
            {
                var response = await base.SendAsync(currentRequest, cancellationToken)
                    .ConfigureAwait(false);
                if (!IsRedirect(response.StatusCode))
                    return await BufferAsync(
                            response, scope, source, target, request.Method, exact, maxBytes,
                            cancellationToken)
                        .ConfigureAwait(false);

                if (redirects >= MaximumRedirects)
                {
                    response.Dispose();
                    throw new MetadataAccessException(
                        "metadata.redirect.limit",
                        "Metadata response exceeded the redirect limit.");
                }

                var redirected = ResolveRedirect(target, response.Headers.Location);
                response.Dispose();
                source = scope.Demand(redirected);
                maxBytes = requestedMax.HasValue
                    ? Math.Min(source.MaxResponseBytes, requestedMax.Value)
                    : source.MaxResponseBytes;
                if (exact > maxBytes)
                {
                    throw new MetadataAccessException(
                        "metadata.bound.refused",
                        "The exact response size exceeds the redirected source ceiling.");
                }
                target = redirected;
                currentRequest = CloneForRedirect(request, target);
            }
        }
        catch (MetadataAccessException exception)
        {
            Record(scope, source, request.Method, target, MetadataAuditOutcome.Refused, null, exception.Code);
            throw;
        }
        catch (OperationCanceledException)
        {
            Record(scope, source, request.Method, target, MetadataAuditOutcome.Canceled, null, "metadata.canceled");
            throw;
        }
        catch (Exception)
        {
            Record(scope, source, request.Method, target, MetadataAuditOutcome.Failed, null, "metadata.transport.failed");
            throw;
        }
    }

    private async Task<HttpResponseMessage> BufferAsync(
        HttpResponseMessage response,
        MetadataOperationScope scope,
        MetadataSourceDeclaration source,
        Uri target,
        HttpMethod method,
        long? exactBytes,
        long maxBytes,
        CancellationToken ct)
    {
        var declared = response.Content.Headers.ContentLength;
        if (declared > maxBytes || exactBytes.HasValue && declared.HasValue && declared != exactBytes)
        {
            response.Dispose();
            Record(scope, source, method, target, MetadataAuditOutcome.InvalidBody, declared,
                "metadata.body.length");
            throw new MetadataAccessException(
                "metadata.body.length",
                "Metadata response length does not satisfy its declared byte bound.");
        }

        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            total = checked(total + read);
            if (total > maxBytes)
            {
                response.Dispose();
                Record(scope, source, method, target, MetadataAuditOutcome.InvalidBody, total,
                    "metadata.body.oversized");
                throw new MetadataAccessException(
                    "metadata.body.oversized",
                    "Metadata response exceeded its granted byte ceiling.");
            }
            output.Write(buffer, 0, read);
        }

        if (exactBytes.HasValue && total != exactBytes)
        {
            response.Dispose();
            Record(scope, source, HttpMethod.Get, target, MetadataAuditOutcome.InvalidBody, total,
                "metadata.body.short");
            throw new MetadataAccessException(
                "metadata.body.short",
                "Metadata response did not match its exact byte bound.");
        }

        var original = response.Content;
        var replacement = new ByteArrayContent(output.ToArray());
        foreach (var header in original.Headers)
            replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
        original.Dispose();
        response.Content = replacement;
        Record(scope, source, method, target, MetadataAuditOutcome.Succeeded, total);
        return response;
    }

    private void Record(
        MetadataOperationScope? scope,
        MetadataSourceDeclaration? source,
        HttpMethod method,
        Uri? target,
        MetadataAuditOutcome outcome,
        long? bytes,
        string? code = null) =>
        _audit.Record(new MetadataAuditEvent(
            scope?.Owner ?? "[none]",
            scope?.OperationId ?? "[none]",
            source?.Id ?? "[none]",
            method.Method,
            MetadataUri.Safe(target),
            outcome,
            bytes,
            code));

    private static long? ReadPositiveOption(
        HttpRequestMessage request,
        HttpRequestOptionsKey<long> key)
    {
        if (!request.Options.TryGetValue(key, out var value))
            return null;
        if (value <= 0)
            throw new MetadataAccessException("metadata.bound.invalid", "Response byte bounds must be positive.");
        return value;
    }

    private static bool IsRedirect(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod or
        HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static Uri ResolveRedirect(Uri current, Uri? location)
    {
        if (location is null)
            throw new MetadataAccessException("metadata.redirect.invalid", "Metadata redirect has no location.");
        return location.IsAbsoluteUri ? location : new Uri(current, location);
    }

    private static HttpRequestMessage CloneForRedirect(HttpRequestMessage original, Uri target)
    {
        var clone = new HttpRequestMessage(original.Method, target)
        {
            Version = original.Version,
            VersionPolicy = original.VersionPolicy,
        };
        foreach (var header in original.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        foreach (var option in original.Options)
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        return clone;
    }
}
