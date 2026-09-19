using System.Net;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Reads bytes from outside the machine into a stream the caller owns. The second effect
/// family: everything here is a read, the handle is demanded before the first packet, and the bytes
/// land in a staging area rather than in the world, so a fetch that goes wrong is discarded rather
/// than repaired.</summary>
public interface IFetcher
{
    /// <summary>The effect family this fetcher answers for; the same string a step's
    /// <see cref="Effect.Kind"/> carries.</summary>
    string Kind { get; }

    /// <summary>The same fetcher, bounded to the addresses this run was consented to
    /// reach.</summary>
    /// <param name="consented">Address prefixes a person allowed this run to read from. A step
    /// declares the one address it means to read and its handle covers exactly that; where a
    /// publisher then moves its own bytes is something no plan could have declared in advance, so a
    /// redirect is authorized by the consent instead - and refused outside it, which is the whole
    /// difference between a consented prefix and a decorative one. Empty follows no redirect at
    /// all, which is what a fetcher nobody bounded has to do.</param>
    IFetcher Within(IReadOnlyList<string> consented);

    /// <summary>Copies exactly <see cref="Effect.ExactBytes"/> from <paramref name="source"/> into
    /// <paramref name="sink"/>, asking <paramref name="capability"/> first — and again for every
    /// address the transport is redirected to, because a grant a server can move a request out of is
    /// not a grant.</summary>
    /// <param name="capability">The handle issued for this step.</param>
    /// <param name="source">The exact bounded read effect the step declared.</param>
    /// <param name="sink">Where the bytes go; written, never rewound.</param>
    /// <param name="ct">Cancellation.</param>
    Task FetchAsync(ICapability capability, Effect source, Stream sink, CancellationToken ct);
}

/// <summary>An <see cref="IFetcher"/> over HTTP. Redirects are followed by hand so each hop is
/// checked against the handle: a consented prefix that a <c>302</c> can walk out of would make the
/// consent decorative. Nothing here interprets the body — verification happens where the bytes are
/// admitted, against the digest the step promised.</summary>
public sealed class HttpFetcher : IFetcher, IDisposable
{
    /// <summary>Redirect hops followed before giving up; a chain longer than this is a
    /// misconfiguration, not a route.</summary>
    private const int MaxHops = 5;

    private readonly HttpClient _http;
    private readonly bool _owned;
    private readonly IReadOnlyList<string> _consented;

    /// <summary>Creates a fetcher over a transport that cannot follow redirects before the kernel
    /// authorizes their destination.</summary>
    /// <param name="kind">The effect family, so a deployment can serve a second one without a second
    /// implementation.</param>
    public HttpFetcher(string kind = "net")
        : this(new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
        }), kind, consented: [], owned: true)
    {
    }

    /// <summary>Creates a fetcher over a substituted transport for tests. Production callers cannot
    /// inject a client whose handler might follow a redirect before the kernel sees it.</summary>
    internal HttpFetcher(HttpClient http, string kind = "net")
        : this(http, kind, consented: [], owned: false)
    {
    }

    private HttpFetcher(
        HttpClient http, string kind, IReadOnlyList<string> consented, bool owned = false)
    {
        Kind = kind;
        _http = http;
        _consented = consented;
        _owned = owned;
    }

    private HttpFetcher(HttpClient http, string kind, IReadOnlyList<string> consented)
    {
        Kind = kind;
        _http = http;
        _consented = consented;

        // The copy shares a transport it did not create, and therefore never disposes it.
        _owned = false;
    }

    /// <inheritdoc />
    public string Kind { get; }

    /// <inheritdoc />
    /// <remarks>Shares the transport of the fetcher it was made from, which therefore has to
    /// outlive it.</remarks>
    public IFetcher Within(IReadOnlyList<string> consented) =>
        new HttpFetcher(_http, Kind, consented);

    /// <inheritdoc />
    public async Task FetchAsync(
        ICapability capability, Effect source, Stream sink, CancellationToken ct)
    {
        if (source.Kind != Kind || source.Write)
            throw new ArgumentException(
                $"fetcher '{Kind}' requires a read effect of that kind", nameof(source));
        if (source.ExactBytes is not { } exactBytes || exactBytes < 0)
            throw new CapabilityRefusedException(new Diagnostic(
                "fetch.unbounded", null, null,
                $"read of {source.Kind} '{source.Target}' declares no exact byte count"));

        CapabilityGuard.DemandExact(capability, source);
        var address = source.Target;

        for (var hop = 0; hop <= MaxHops; hop++)
        {
            // The first address was demanded above as the exact effect. Redirects cannot carry the
            // step's address, so the run's consent authorizes their reach while the original bound
            // remains unchanged.
            if (hop > 0)
                Authorize(capability, address, moved: true);

            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct);

            // Whatever the transport did on its own, the address the response came from is the one
            // that must be covered - a client that followed a redirect itself moved exactly as far
            // as this loop would have, and is held to the same consent.
            if (response.RequestMessage?.RequestUri?.ToString() is { } reached
                && !string.Equals(reached, address, StringComparison.Ordinal))
                Authorize(capability, reached, moved: true);

            if (IsRedirect(response.StatusCode) && response.Headers.Location is { } location)
            {
                address = location.IsAbsoluteUri
                    ? location.ToString()
                    : new Uri(new Uri(address), location).ToString();
                continue;
            }

            if (!response.IsSuccessStatusCode)
                throw new IOException(
                    $"'{address}' answered {(int)response.StatusCode} {response.ReasonPhrase}");

            if (response.Content.Headers.ContentLength is { } announced
                && announced != exactBytes)
            {
                var relation = announced > exactBytes ? "more" : "fewer";
                throw new IOException(
                    $"'{address}' announced {announced} bytes, {relation} than the published "
                    + $"{exactBytes}");
            }

            await using var body = await response.Content.ReadAsStreamAsync(ct);
            await CopyExactAsync(body, sink, exactBytes, address, ct);
            return;
        }

        throw new IOException($"'{source.Target}' redirected more than {MaxHops} times");
    }

    /// <summary>Authorizes one redirect address, or refuses it. The step's handle proves this fetch
    /// still belongs to a live kernel-issued right; only the run's consent may enlarge that right to
    /// an address the plan did not declare.</summary>
    private void Authorize(ICapability capability, string address, bool moved)
    {
        if (capability is not IAuthorizingCapability || capability.IsRevoked)
        {
            // The standard refusal already words each of those cases exactly.
            CapabilityGuard.Demand(capability, Kind, address, write: false);
            return;
        }

        if (moved && _consented.Any(prefix => CapabilityBroker.Covers(prefix, address)))
            return;

        var why = moved
            ? "the publisher moved its bytes outside everything this run consented to reach"
            : "the handle does not cover it";

        throw new CapabilityRefusedException(new Diagnostic(
            "capability.denied", null, null, $"read of {Kind} '{address}' refused: {why}"));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_owned)
            _http.Dispose();
    }

    private static async Task CopyExactAsync(
        Stream body, Stream sink, long exactBytes, string address, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long copied = 0;

        while (copied < exactBytes)
        {
            var wanted = (int)Math.Min(buffer.Length, exactBytes - copied);
            var read = await body.ReadAsync(buffer.AsMemory(0, wanted), ct);
            if (read == 0)
                throw new IOException(
                    $"'{address}' ended after {copied} bytes; the publisher declared {exactBytes}");

            await sink.WriteAsync(buffer.AsMemory(0, read), ct);
            copied += read;
        }

        var extra = await body.ReadAsync(buffer.AsMemory(0, 1), ct);
        if (extra != 0)
            throw new IOException(
                $"'{address}' exceeded the publisher's declared {exactBytes} bytes");
    }

    private static bool IsRedirect(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
        or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
