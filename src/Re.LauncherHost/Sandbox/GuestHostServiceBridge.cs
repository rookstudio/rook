using System.Collections.Immutable;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Accounts;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>Host-owned implementation of every guest service call exposed by the guest
/// service proxies in <c>Re.Sandbox.Guest</c>. The bridge resolves services lazily from the
/// live module bag, validates guest arguments strictly, enforces declared origin/game scope, and
/// keeps credentials, process ownership and network transport in the host process.</summary>
internal sealed class GuestHostServiceBridge
{
    internal const int MaxArgumentBytes = 256 * 1024;
    internal const int MaxHttpRequestBodyBytes = 24 * 1024;
    internal const int MaxHttpResponseBodyBytes = 4 * 1024 * 1024;
    internal const int HttpResponseChunkBytes = 16 * 1024;
    internal const int MaxHttpHeaders = 128;
    internal const int MaxHttpHeaderValueBytes = 8 * 1024;
    internal const int MaxHttpHeaderBytes = 16 * 1024;
    internal const int MaxHttpUrlBytes = 8 * 1024;
    internal const int MaxHttpContinuations = 4;
    internal const int MaxErrorMessageBytes = 512;

    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);

    private static readonly HttpClient DefaultHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        MaxConnectionsPerServer = 4,
        MaxResponseHeadersLength = 64,
        ConnectCallback = ConnectPublicAddressAsync,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private static readonly HashSet<string> AllowedHttpMethods = new(StringComparer.Ordinal)
    {
        "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS",
    };

    private static readonly HashSet<string> ForbiddenHttpRequestHeaders = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Content-Length", "Transfer-Encoding", "Upgrade", "Trailer",
        "TE", "Expect", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization",
        "Proxy-Connection", "Accept-Encoding",
    };

    private static readonly HashSet<string> ForbiddenHttpResponseHeaders = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Content-Length", "Transfer-Encoding", "Upgrade", "Trailer", "TE",
        "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "Proxy-Connection",
    };

    private readonly ModuleServices _services;
    private readonly ModuleSandboxGrants _grants;
    private readonly IReadOnlySet<string> _ownedGameIds;
    private readonly IReadOnlyDictionary<string, string> _resolvedRoots;
    private readonly IPrompt? _prompt;
    private readonly bool _promptBridge;
    private readonly HttpClient _http;
    private readonly HashSet<string> _ownedProcessSessions = new(StringComparer.Ordinal);
    private readonly object _processSessionGate = new();
    private readonly Dictionary<string, HttpContinuation> _httpContinuations =
        new(StringComparer.Ordinal);
    private readonly object _httpContinuationGate = new();

    internal GuestHostServiceBridge(
        ModuleServices services,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlySet<string> ownedGameIds,
        IPrompt? prompt,
        bool promptBridge,
        HttpClient? http = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
        _resolvedRoots = resolvedRoots
            ?? throw new ArgumentNullException(nameof(resolvedRoots));
        _ownedGameIds = ownedGameIds ?? throw new ArgumentNullException(nameof(ownedGameIds));
        _prompt = prompt;
        _promptBridge = promptBridge;
        _http = http ?? DefaultHttp;
    }

    internal async Task<SandboxHostCallOutcome> HandleAsync(
        SandboxHostCallRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        try
        {
            return request.Operation switch
            {
                "http.request" => await HttpRequestAsync(request.Arguments, ct).ConfigureAwait(false),
                "http.read" => HttpRead(request.Arguments),
                "http.close" => HttpClose(request.Arguments),
                "gate.launch" => await LaunchGateAsync(request.Arguments, ct).ConfigureAwait(false),
                "gate.update" => await UpdateGateAsync(request.Arguments, ct).ConfigureAwait(false),
                "external-play.begin" => await ExternalPlayBeginAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "external-play.stop" => await ExternalPlayStopAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "process.query" => QueryProcesses(request.Arguments),
                "process-session.start" => await ProcessSessionStartAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "process-session.status" => ProcessSessionStatus(request.Arguments),
                "process-session.find" => ProcessSessionFind(request.Arguments),
                "process-session.list" => ProcessSessionList(request.Arguments),
                "process-session.wait" => await ProcessSessionWaitAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "process-session.stop" => await ProcessSessionStopAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "process-session.read-output" => await ProcessSessionReadOutputAsync(
                        request.Arguments,
                        ct)
                    .ConfigureAwait(false),
                "java.inspect" => await InspectJavaAsync(request.Arguments, ct).ConfigureAwait(false),
                "account.get" => await AccountGetAsync(request.Arguments, ct).ConfigureAwait(false),
                "account.resolve" => await AccountResolveAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "account.list" => await AccountListAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "account.selected" => await AccountSelectedAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "account.binding" => await AccountBindingAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "account.bindings" => await AccountBindingsAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "account.session.supports" => AccountSessionSupports(request.Arguments),
                "account.session.health" => AccountSessionHealth(request.Arguments),
                "account.select" => throw Refuse(
                    "host.grant-denied",
                    "Account selection changes are host-owned and require an explicit host action."),
                "play-stats.current" => await PlayStatsCurrentAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "play-stats.running" => await PlayStatsRunningAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "play-stats.running-for" => await PlayStatsRunningForAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "play-stats.session" => await PlayStatsSessionAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "play-stats.sessions" => await PlayStatsSessionsAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "play-stats.game" => await PlayStatsGameAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "play-stats.games" => await PlayStatsGamesAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "play-stats.summary" => await PlayStatsSummaryAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "settings.list" => await SettingsListAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "settings.get" => await SettingsGetAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "launch-output.latest" => await LaunchOutputLatestAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "content-references.list" => await ContentReferencesListAsync(
                        request.Arguments,
                        ct)
                    .ConfigureAwait(false),
                "prompt.confirm" => await PromptConfirmAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "prompt.ask" => await PromptAskAsync(request.Arguments, ct).ConfigureAwait(false),
                "prompt.secret" => await PromptSecretAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "prompt.select" => await PromptSelectAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "prompt.show" => await PromptShowAsync(request.Arguments, ct).ConfigureAwait(false),
                _ => throw Refuse(
                    "host.operation-unsupported",
                    $"Host operation '{BoundToken(request.Operation)}' is not available to guests."),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HostCallRefusal refusal)
        {
            return SandboxHostCallOutcome.Failure(refusal.Code, Bound(refusal.Message));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return SandboxHostCallOutcome.Failure(
                "host.operation-failed",
                Bound(exception.Message));
        }
    }

    private async Task<SandboxHostCallOutcome> HttpRequestAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<HttpRequestInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.Method)
            || input.Method.Length > 16
            || !AllowedHttpMethods.Contains(input.Method))
        {
            throw Refuse("host.invalid-request", "HTTP method is not permitted.");
        }

        if (string.IsNullOrWhiteSpace(input.Url)
            || input.Url.Length > MaxHttpUrlBytes
            || !Uri.TryCreate(input.Url, UriKind.Absolute, out var uri))
        {
            throw Refuse("host.invalid-request", "HTTP URL is invalid.");
        }

        if (uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw Refuse("host.grant-denied", "HTTP URL must be an https origin without user info or fragment.");
        }

        if (!IsOriginGranted(uri))
        {
            throw Refuse("host.grant-denied", "HTTP origin is not granted by sandbox.grants.json.");
        }

        var headers = input.Headers ?? [];
        if (headers.Count > MaxHttpHeaders)
            throw Refuse("host.invalid-request", "HTTP request has too many headers.");

        byte[]? body = null;
        if (!string.IsNullOrEmpty(input.BodyBase64))
        {
            if (input.BodyBase64.Length > ((MaxHttpRequestBodyBytes + 2) / 3) * 4)
                throw Refuse("host.invalid-request", "HTTP request body is too large.");
            try
            {
                body = Convert.FromBase64String(input.BodyBase64);
            }
            catch (FormatException)
            {
                throw Refuse("host.invalid-request", "HTTP request body is not valid base64.");
            }

            if (body.Length > MaxHttpRequestBodyBytes)
                throw Refuse("host.invalid-request", "HTTP request body is too large.");
        }

        using var request = new HttpRequestMessage(new HttpMethod(input.Method), uri);
        if (body is not null)
            request.Content = new ByteArrayContent(body);
        foreach (var header in headers)
        {
            ValidateHeader(header, requestHeaders: true);
            var validHeader = header!;
            var values = validHeader.Values!;
            if (ForbiddenHttpRequestHeaders.Contains(validHeader.Name))
                throw Refuse("host.invalid-request", $"HTTP request header '{validHeader.Name}' is not permitted.");
            if (request.Content is not null
                && request.Content.Headers.TryAddWithoutValidation(validHeader.Name, values))
            {
                continue;
            }

            if (!request.Headers.TryAddWithoutValidation(validHeader.Name, values))
                throw Refuse("host.invalid-request", $"HTTP request header '{validHeader.Name}' is invalid.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HttpTimeout);
        using var response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token)
            .ConfigureAwait(false);

        var status = (int)response.StatusCode;
        if (status is < 100 or > 599)
            throw Refuse("host.operation-failed", "HTTP response status is invalid.");

        var responseHeaders = new List<HttpHeaderOutput>();
        CollectHeaders(response.Headers, responseHeaders);
        if (response.Content is not null)
            CollectHeaders(response.Content.Headers, responseHeaders);
        if (responseHeaders.Count > MaxHttpHeaders)
            throw Refuse("host.operation-failed", "HTTP response has too many headers.");

        byte[] responseBody;
        if (response.Content is null)
        {
            responseBody = [];
        }
        else
        {
            await using var stream = await response.Content
                .ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
            responseBody = await ReadBoundedAsync(
                    stream,
                    MaxHttpResponseBodyBytes,
                    timeout.Token)
                .ConfigureAwait(false);
        }

        return Reply(CreateHttpResponseOutput(status, responseHeaders, responseBody));
    }

    private SandboxHostCallOutcome HttpRead(string arguments)
    {
        var input = ReadArguments<HttpChunkInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.ContinuationId)
            || input.ContinuationId.Length > 128
            || HasControl(input.ContinuationId))
        {
            throw Refuse("host.invalid-request", "HTTP continuation id is invalid.");
        }

        byte[] chunk;
        bool more;
        lock (_httpContinuationGate)
        {
            if (!_httpContinuations.TryGetValue(input.ContinuationId, out var state))
                throw Refuse("host.http-stream-not-found", "HTTP response continuation no longer exists.");
            var remaining = state.Body.Length - state.Offset;
            var take = Math.Min(HttpResponseChunkBytes, remaining);
            chunk = state.Body.AsSpan(state.Offset, take).ToArray();
            state.Offset += take;
            more = state.Offset < state.Body.Length;
            if (!more)
                _httpContinuations.Remove(input.ContinuationId);
        }

        return Reply(new HttpChunkOutput(Convert.ToBase64String(chunk), more));
    }

    private SandboxHostCallOutcome HttpClose(string arguments)
    {
        var input = ReadArguments<HttpChunkInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.ContinuationId)
            || input.ContinuationId.Length > 128
            || HasControl(input.ContinuationId))
        {
            throw Refuse("host.invalid-request", "HTTP continuation id is invalid.");
        }

        lock (_httpContinuationGate)
            _httpContinuations.Remove(input.ContinuationId);
        return ReplyElement(null);
    }

    private HttpResponseOutput CreateHttpResponseOutput(
        int status,
        IReadOnlyList<HttpHeaderOutput> headers,
        byte[] body)
    {
        if (body.Length <= HttpResponseChunkBytes)
        {
            return new HttpResponseOutput(
                status,
                headers,
                body.Length == 0 ? null : Convert.ToBase64String(body));
        }

        var continuationId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16))
            .ToLowerInvariant();
        var firstChunk = body.AsSpan(0, HttpResponseChunkBytes).ToArray();
        lock (_httpContinuationGate)
        {
            while (_httpContinuations.Count >= MaxHttpContinuations)
            {
                var oldest = _httpContinuations.Keys.First();
                _httpContinuations.Remove(oldest);
            }

            _httpContinuations[continuationId] = new HttpContinuation(
                body,
                HttpResponseChunkBytes);
        }

        return new HttpResponseOutput(
            status,
            headers,
            Convert.ToBase64String(firstChunk),
            continuationId);
    }

    private sealed class HttpContinuation(byte[] body, int offset)
    {
        internal byte[] Body { get; } = body;

        internal int Offset { get; set; } = offset;
    }

    private static async ValueTask<Stream> ConnectPublicAddressAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(host, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException exception)
        {
            throw new HttpRequestException("The granted HTTP origin host could not be resolved.", exception);
        }

        foreach (var address in addresses)
        {
            if (!IsPublicAddress(address))
                continue;
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken)
                    .ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
            }
        }

        throw new HttpRequestException(
            "The granted HTTP origin did not resolve to a public routable address.");
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6
            && address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return !(bytes[0] == 0
                || bytes[0] == 10
                || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                || bytes[0] == 127
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 0 && bytes[2] is 0 or 2)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100)
                || (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113)
                || bytes[0] >= 224);
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return false;
        if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback))
            return false;
        var v6 = address.GetAddressBytes();
        return !((v6[0] == 0xFC || v6[0] == 0xFD)
            || (v6[0] == 0xFE && (v6[1] & 0xC0) == 0x80)
            || (v6[0] == 0xFF)
            || (v6[0] == 0x20 && v6[1] == 0x01 && (v6[2] == 0x0D && v6[3] == 0xB8
                || v6[2] == 0x00 && v6[3] == 0x00))
            || (v6[0] == 0x20 && v6[1] == 0x02)
            || v6[0] == 0x01 && v6[1] == 0x00 && v6[2] == 0 && v6[3] == 0);
    }

    private bool IsOriginGranted(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
            return false;
        foreach (var grant in _grants.Origins)
        {
            if (!string.Equals(uri.Host, grant.Host, StringComparison.OrdinalIgnoreCase))
                continue;
            var port = uri.IsDefaultPort ? 443 : uri.Port;
            if (port != grant.Port)
                continue;
            var path = uri.AbsolutePath;
            if (!PathMatchesPrefix(path, grant.PathPrefix))
                continue;
            return true;
        }

        return false;
    }

    private static bool PathMatchesPrefix(string path, string prefix)
    {
        if (prefix == "/")
            return path.StartsWith('/');
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        if (path.Length == prefix.Length || prefix.EndsWith('/'))
            return true;
        return path[prefix.Length] == '/';
    }

    private static void CollectHeaders(
        System.Net.Http.Headers.HttpHeaders source,
        List<HttpHeaderOutput> target)
    {
        var totalBytes = 0;
        foreach (var header in source)
        {
            if (ForbiddenHttpResponseHeaders.Contains(header.Key))
                continue;
            var values = header.Value.Where(value => value is not null).ToArray();
            if (values.Length == 0)
                continue;
            if (target.Count >= MaxHttpHeaders)
                throw Refuse("host.operation-failed", "HTTP response has too many headers.");
            ValidateHeader(new HttpHeaderInput(header.Key, values), requestHeaders: false);
            totalBytes += Encoding.UTF8.GetByteCount(header.Key);
            foreach (var value in values)
                totalBytes += Encoding.UTF8.GetByteCount(value);
            if (totalBytes > MaxHttpHeaderBytes)
            {
                throw Refuse(
                    "host.operation-failed",
                    "HTTP response headers exceed the guest bound.");
            }

            target.Add(new HttpHeaderOutput(header.Key, values));
        }
    }

    private static void ValidateHeader(HttpHeaderInput? header, bool requestHeaders)
    {
        var kind = requestHeaders ? "request" : "response";
        if (header is null
            || string.IsNullOrEmpty(header.Name)
            || header.Name.Length > 256
            || HasControl(header.Name))
        {
            throw Refuse("host.invalid-request", $"HTTP {kind} header name is invalid.");
        }

        var values = header.Values ?? [];
        if (values.Count == 0 || values.Count > MaxHttpHeaders)
            throw Refuse("host.invalid-request", $"HTTP {kind} header values are invalid.");
        foreach (var value in values)
        {
            if (value is null
                || value.Length > MaxHttpHeaderValueBytes
                || HasControl(value))
            {
                throw Refuse("host.invalid-request", $"HTTP {kind} header value is invalid.");
            }
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(
        Stream stream,
        int maxBytes,
        CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            if (buffer.Length + read > maxBytes)
                throw Refuse("host.operation-failed", "HTTP response body exceeds the guest bound.");
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private async Task<SandboxHostCallOutcome> LaunchGateAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<GameGateInput>(arguments);
        EnsureOwnedGame(input.GameId);
        ValidateBoundedText(input.InstanceId, "instanceId");
        var gate = RequireService<IGameLaunchGate>();
        var decision = await gate
            .PrepareLaunchAsync(input.GameId, input.InstanceId, ct)
            .ConfigureAwait(false);
        return Reply(decision);
    }

    private async Task<SandboxHostCallOutcome> UpdateGateAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<GameGateInput>(arguments);
        EnsureOwnedGame(input.GameId);
        ValidateBoundedText(input.InstanceId, "instanceId");
        var gate = RequireService<IGameUpdateGate>();
        var decision = await gate
            .PrepareLaunchAsync(input.GameId, input.InstanceId, ct)
            .ConfigureAwait(false);
        return Reply(decision);
    }

    private async Task<SandboxHostCallOutcome> ExternalPlayBeginAsync(
        string arguments,
        CancellationToken ct)
    {
        var watch = ReadArguments<ExternalPlayWatch>(arguments);
        if (watch.Start is null || watch.Evidence is null)
            throw Refuse("host.invalid-request", "External play watch is missing its start or evidence.");
        EnsureOwnedGame(watch.Start.GameId);
        var sessions = RequireService<IExternalPlaySessions>();
        var session = await sessions.BeginAsync(watch, ct).ConfigureAwait(false);
        return Reply(session);
    }

    private async Task<SandboxHostCallOutcome> ExternalPlayStopAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<SessionIdInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.SessionId) || input.SessionId.Length > 256)
            throw Refuse("host.invalid-request", "Session id is invalid.");
        var sessions = RequireService<IExternalPlaySessions>();
        var stopped = await sessions.StopAsync(input.SessionId, ct).ConfigureAwait(false);
        return Reply(new { stopped });
    }

    private SandboxHostCallOutcome QueryProcesses(string arguments)
    {
        var query = ReadArguments<ProcessQuerySpec>(arguments);
        EnsureProcessQueryBounds(query);
        var processes = RequireService<IProcessQuery>();
        return Reply(processes.Find(query));
    }

    private async Task<SandboxHostCallOutcome> ProcessSessionStartAsync(
        string arguments,
        CancellationToken ct)
    {
        var spec = ReadArguments<ProcessSessionSpec>(arguments);
        var safe = ValidateProcessSessionSpec(spec);
        var sessions = RequireService<IProcessSessions>();
        var session = await sessions.StartAsync(safe, ct).ConfigureAwait(false);
        lock (_processSessionGate)
            _ownedProcessSessions.Add(session.Id);
        return Reply(Snapshot(session));
    }

    private SandboxHostCallOutcome ProcessSessionStatus(string arguments)
    {
        var input = ReadArguments<SessionIdInput>(arguments);
        var session = RequireOwnedProcessSession(input.SessionId);
        return Reply(Snapshot(session));
    }

    private SandboxHostCallOutcome ProcessSessionFind(string arguments)
    {
        var input = ReadArguments<SessionIdInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.SessionId)
            || input.SessionId.Length > 128
            || !IsOwnedProcessSession(input.SessionId))
        {
            return ReplyElement(OptionalSnapshot(null));
        }

        var sessions = RequireService<IProcessSessions>();
        var session = sessions.Find(input.SessionId);
        return ReplyElement(OptionalSnapshot(session));
    }

    private SandboxHostCallOutcome ProcessSessionList(string arguments)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var sessions = RequireService<IProcessSessions>();
        string[] owned;
        lock (_processSessionGate)
            owned = [.. _ownedProcessSessions];
        var snapshots = new List<ProcessSessionSnapshotOutput>(owned.Length);
        foreach (var id in owned)
        {
            var session = sessions.Find(id);
            if (session is not null)
                snapshots.Add(Snapshot(session));
        }

        return Reply(snapshots);
    }

    private async Task<SandboxHostCallOutcome> ProcessSessionWaitAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<SessionIdInput>(arguments);
        var session = RequireOwnedProcessSession(input.SessionId);
        var result = await session.WaitAsync(ct).ConfigureAwait(false);
        return Reply(result);
    }

    private async Task<SandboxHostCallOutcome> ProcessSessionStopAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<SessionIdInput>(arguments);
        var session = RequireOwnedProcessSession(input.SessionId);
        await session.StopAsync(ct).ConfigureAwait(false);
        return ReplyElement(null);
    }

    private async Task<SandboxHostCallOutcome> ProcessSessionReadOutputAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<ProcessSessionReadInput>(arguments);
        if (input.MaxChars is <= 0 or > 64 * 1024)
            throw Refuse("host.invalid-request", "Process output read length is out of range.");
        var session = RequireOwnedProcessSession(input.SessionId);
        var output = await session.ReadOutputAsync(input.MaxChars, ct).ConfigureAwait(false);
        return Reply(output);
    }

    private IProcessSession RequireOwnedProcessSession(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)
            || id.Length > 128
            || !IsOwnedProcessSession(id))
        {
            throw Refuse("host.grant-denied", "The process session is not owned by this guest.");
        }

        var sessions = RequireService<IProcessSessions>();
        return sessions.Find(id)
            ?? throw Refuse("host.process-session-not-found", "The process session no longer exists.");
    }

    private bool IsOwnedProcessSession(string id)
    {
        lock (_processSessionGate)
            return _ownedProcessSessions.Contains(id);
    }

    private static ProcessSessionSnapshotOutput Snapshot(IProcessSession session) =>
        new(
            session.Id,
            session.ProcessId,
            session.HasExited,
            session.ExitCode);

    private static JsonElement? OptionalSnapshot(IProcessSession? session) =>
        session is null
            ? null
            : JsonSerializer.SerializeToElement(
                Snapshot(session),
                GuestModuleSession.JsonOptions);

    private ProcessSessionSpec ValidateProcessSessionSpec(ProcessSessionSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Executable)
            || spec.Executable.Length > 4096
            || HasControl(spec.Executable)
            || !Path.IsPathFullyQualified(spec.Executable))
        {
            throw Refuse("host.invalid-request", "Process executable must be a safe absolute path.");
        }

        var executable = ResolveSafePath(spec.Executable);
        if (!IsUnderGrantedReadRoot(executable, ["game", "runtime"]))
        {
            throw Refuse(
                "host.grant-denied",
                "Process executable must be inside a granted game or runtime root.");
        }

        var workingDirectory = string.IsNullOrWhiteSpace(spec.WorkingDirectory)
            ? Path.GetDirectoryName(executable) ?? string.Empty
            : spec.WorkingDirectory;
        if (workingDirectory.Length > 4096
            || HasControl(workingDirectory)
            || !Path.IsPathFullyQualified(workingDirectory))
        {
            throw Refuse("host.invalid-request", "Process working directory is invalid.");
        }

        workingDirectory = Path.GetFullPath(workingDirectory);
        if (!IsUnderGrantedReadRoot(workingDirectory, allowedRoles: null, directory: true))
        {
            throw Refuse(
                "host.grant-denied",
                "Process working directory must be inside a granted read-only root.");
        }

        var arguments = spec.Arguments ?? [];
        if (arguments.Count > 128)
            throw Refuse("host.invalid-request", "Process arguments exceed the bound.");
        foreach (var argument in arguments)
        {
            if (argument is null
                || argument.Length > 4096
                || argument.Contains('\0', StringComparison.Ordinal))
            {
                throw Refuse("host.invalid-request", "Process argument is invalid.");
            }
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in spec.Environment ?? new Dictionary<string, string>())
        {
            if (!IsProcessEnvironmentKey(key)
                || value is null
                || value.Length > 8192
                || value.Contains('\0', StringComparison.Ordinal)
                || IsDangerousProcessEnvironment(key))
            {
                throw Refuse("host.grant-denied", "Process environment contains a refused variable.");
            }

            environment[key] = value;
        }

        if (environment.Count > 32)
            throw Refuse("host.invalid-request", "Process environment exceeds the bound.");

        var censor = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in spec.Censor ?? new Dictionary<string, string>())
        {
            if (key is null || value is null
                || key.Length > 4096 || value.Length > 4096
                || key.Contains('\0', StringComparison.Ordinal)
                || value.Contains('\0', StringComparison.Ordinal))
            {
                throw Refuse("host.invalid-request", "Process censor map is invalid.");
            }

            censor[key] = value;
        }

        if (censor.Count > 32)
            throw Refuse("host.invalid-request", "Process censor map exceeds the bound.");

        return new ProcessSessionSpec(
            executable,
            [.. arguments],
            workingDirectory,
            environment)
        {
            Censor = censor,
            ScrubSensitiveEnvironment = true,
        };
    }

    private static string ResolveSafePath(string path)
    {
        var full = Path.GetFullPath(path);
        var current = new FileInfo(full);
        if (current.LinkTarget is not null)
        {
            var final = current.ResolveLinkTarget(returnFinalTarget: true)
                ?? throw new HostCallRefusal(
                    "host.grant-denied",
                    "Process path symlink could not be resolved.");
            return Path.GetFullPath(final.FullName);
        }

        return full;
    }

    private static bool IsProcessEnvironmentKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 128)
            return false;
        if (key[0] is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_'))
            return false;
        for (var index = 1; index < key.Length; index++)
        {
            var character = key[index];
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
                or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDangerousProcessEnvironment(string key) =>
        key is "LD_PRELOAD" or "LD_LIBRARY_PATH" or "LD_AUDIT" or "LD_DEBUG"
            or "DYLD_INSERT_LIBRARIES" or "DYLD_LIBRARY_PATH" or "DYLD_FRAMEWORK_PATH"
            or "DOTNET_STARTUP_HOOKS" or "DOTNET_STARTUP_HOOK"
            or "DOTNET_PROFILER" or "DOTNET_PROFILER_PATH"
            or "CORECLR_ENABLE_PROFILING" or "CORECLR_PROFILER" or "CORECLR_PROFILER_PATH"
            or "DOTNET_DiagnosticPorts" or "DOTNET_DbgEnableMiniDump"
            or "DOTNET_DbgMiniDumpName" or "COMPlus_DbgEnableMiniDump"
            or "COMPlus_DbgMiniDumpName" or "DOTNET_ROOT";

    private static void EnsureProcessQueryBounds(ProcessQuerySpec query)
    {
        if (query.Names is null || query.Names.Count > 128)
            throw Refuse("host.invalid-request", "Process query names are missing or too many.");
        foreach (var name in query.Names)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || HasControl(name))
                throw Refuse("host.invalid-request", "Process query contains an invalid name.");
        }

        if (query.CommandLines is null)
            return;
        if (query.CommandLines.Count > 64)
            throw Refuse("host.invalid-request", "Process query has too many command-line matchers.");
        foreach (var match in query.CommandLines)
        {
            if (match is null
                || match.ProcessNames is null
                || match.ProcessNames.Count > 128
                || match.Arguments is null
                || match.Arguments.Count > 256)
            {
                throw Refuse("host.invalid-request", "Process query contains an invalid matcher.");
            }

            foreach (var name in match.ProcessNames)
            {
                if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || HasControl(name))
                    throw Refuse("host.invalid-request", "Process query contains an invalid process name.");
            }

            foreach (var argument in match.Arguments)
            {
                if (argument is null || argument.Length > 4096 || HasControl(argument))
                    throw Refuse("host.invalid-request", "Process query contains an invalid argument.");
            }
        }
    }

    private async Task<SandboxHostCallOutcome> InspectJavaAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<JavaInspectInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.Executable)
            || input.Executable.Length > 4096
            || input.MinimumMajor <= 0)
        {
            throw Refuse("host.invalid-request", "Java probe input is invalid.");
        }

        var executable = Path.GetFullPath(input.Executable);
        var name = Path.GetFileName(executable);
        if (!string.Equals(name, "java", StringComparison.Ordinal)
            && !string.Equals(name, "java.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse("host.grant-denied", "Only java executables may be inspected.");
        }

        if (!IsUnderGrantedReadRoot(executable))
        {
            throw Refuse(
                "host.grant-denied",
                "Java executable must be inside a host-resolved read-only root grant.");
        }

        var probe = RequireService<IJavaRuntimeProbe>();
        var info = await probe.InspectAsync(executable, input.MinimumMajor, ct)
            .ConfigureAwait(false);
        return Reply(info);
    }

    private bool IsUnderGrantedReadRoot(
        string path,
        IReadOnlyCollection<string>? allowedRoles = null,
        bool directory = false)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var resolved = ResolveLinkPath(full, directory);
            if (!directory && !File.Exists(resolved))
                return false;
            if (directory && !Directory.Exists(resolved))
                return false;

            foreach (var (name, root) in _resolvedRoots)
            {
                var grant = _grants.Roots.FirstOrDefault(item =>
                    string.Equals(item.Name, name, StringComparison.Ordinal));
                if (grant is null
                    || !string.Equals(grant.Access, "read", StringComparison.Ordinal)
                    || (allowedRoles is not null && !allowedRoles.Contains(grant.Role)))
                {
                    continue;
                }

                var fullRoot = ResolveLinkPath(Path.GetFullPath(root), directory: true);
                var relative = Path.GetRelativePath(fullRoot, resolved);
                if (relative == ".."
                    || relative.StartsWith(
                        ".." + Path.DirectorySeparatorChar,
                        StringComparison.Ordinal)
                    || Path.IsPathRooted(relative))
                {
                    continue;
                }

                return true;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return false;
    }

    private static string ResolveLinkPath(string fullPath, bool directory)
    {
        FileSystemInfo entry = directory
            ? new DirectoryInfo(fullPath)
            : new FileInfo(fullPath);
        if (entry.LinkTarget is null)
            return fullPath;
        var final = entry.ResolveLinkTarget(returnFinalTarget: true);
        return final is null ? fullPath : Path.GetFullPath(final.FullName);
    }

    private async Task<SandboxHostCallOutcome> PlayStatsCurrentAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<OptionalGameInput>(arguments);
        ValidateOptionalEntityId(input.GameId, "gameId");
        var stats = RequireService<IPlayStats>();
        return OptionalReply(
            await stats.CurrentAsync(input.GameId, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PlayStatsRunningAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var stats = RequireService<IPlayStats>();
        return Reply(await stats.RunningAsync(ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PlayStatsRunningForAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<RunningForInput>(arguments);
        RequireText(input.GameId, "gameId", 256);
        ValidateOptionalEntityId(input.InstanceId, "instanceId");
        var stats = RequireService<IPlayStats>();
        return OptionalReply(
            await stats.RunningForAsync(input.GameId, input.InstanceId, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PlayStatsSessionAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<SessionIdInput>(arguments);
        RequireText(input.SessionId, "sessionId", 256);
        var stats = RequireService<IPlayStats>();
        return OptionalReply(
            await stats.GetSessionAsync(input.SessionId, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PlayStatsSessionsAsync(
        string arguments,
        CancellationToken ct)
    {
        var query = ReadArguments<PlaySessionQuery>(arguments);
        var stats = RequireService<IPlayStats>();
        return Reply(await stats.SessionsAsync(query, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PlayStatsGameAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<GameIdInput>(arguments);
        RequireText(input.GameId, "gameId", 256);
        var stats = RequireService<IPlayStats>();
        return OptionalReply(
            await stats.GetGameAsync(input.GameId, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PlayStatsGamesAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var stats = RequireService<IPlayStats>();
        return Reply(await stats.ListGamesAsync(ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PlayStatsSummaryAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var stats = RequireService<IPlayStats>();
        return Reply(await stats.SummaryAsync(ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> SettingsListAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var settings = RequireService<ISettingsService>();
        return Reply(await settings.ListAsync(ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> SettingsGetAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<SettingsKeyInput>(arguments);
        RequireText(input.Key, "key", 128);
        var settings = RequireService<ISettingsService>();
        return Reply(await settings.GetAsync(input.Key, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> LaunchOutputLatestAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<RunningForInput>(arguments);
        RequireText(input.GameId, "gameId", 256);
        ValidateOptionalEntityId(input.InstanceId, "instanceId");
        var outputs = RequireService<ILaunchSessionOutputs>();
        return OptionalReply(
            await outputs.LatestAsync(input.GameId, input.InstanceId, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> ContentReferencesListAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var references = RequireService<IContentReferences>();
        return Reply(await references.ListReferencedAsync(ct).ConfigureAwait(false));
    }

    private static void ValidateOptionalEntityId(string? value, string label)
    {
        if (value is not null)
            RequireText(value, label, 256);
    }

    private async Task<SandboxHostCallOutcome> AccountGetAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<AccountIdInput>(arguments);
        RequireText(input.AccountId, "accountId", 256);
        var directory = RequireService<IAccountDirectory>();
        return OptionalReply(await directory.GetAsync(input.AccountId, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> AccountResolveAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<AccountReferenceInput>(arguments);
        RequireText(input.Reference, "reference", 512);
        var directory = RequireService<IAccountDirectory>();
        return OptionalReply(
            await directory.ResolveAsync(input.Reference, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> AccountListAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var directory = RequireService<IAccountDirectory>();
        return Reply(await directory.ListAsync(ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> AccountSelectedAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<ConsumerInput>(arguments);
        var consumerId = input.ConsumerId ?? string.Empty;
        RequireText(consumerId, "consumerId", 256);
        var directory = RequireService<IAccountDirectory>();
        return OptionalReply(
            await directory.GetSelectedAsync(consumerId, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> AccountBindingAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<ConsumerInput>(arguments);
        var consumerId = input.ConsumerId ?? string.Empty;
        RequireText(consumerId, "consumerId", 256);
        var directory = RequireService<IAccountDirectory>();
        return OptionalReply(
            await directory.GetBindingAsync(consumerId, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> AccountBindingsAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var directory = RequireService<IAccountDirectory>();
        return Reply(await directory.ListBindingsAsync(ct).ConfigureAwait(false));
    }

    private SandboxHostCallOutcome AccountSessionSupports(string arguments)
    {
        var input = ReadArguments<AccountSessionInput>(arguments);
        if (input.Account is null)
            throw Refuse("host.invalid-request", "Account is missing.");
        RequireText(input.Capability, "capability", 128);
        var broker = RequireService<IAccountSessionBroker>();
        return Reply(broker.Supports(input.Account, input.Capability));
    }

    private SandboxHostCallOutcome AccountSessionHealth(string arguments)
    {
        var input = ReadArguments<AccountSessionHealthInput>(arguments);
        if (input.Account is null)
            throw Refuse("host.invalid-request", "Account is missing.");
        ValidateBoundedText(input.Capability, "capability");
        if (input.Capability is { Length: > 128 })
            throw Refuse("host.invalid-request", "Capability is too long.");
        var broker = RequireService<IAccountSessionBroker>();
        return Reply(broker.GetHealth(input.Account, input.Capability));
    }

    private async Task<SandboxHostCallOutcome> PromptConfirmAsync(
        string arguments,
        CancellationToken ct)
    {
        var prompt = RequirePrompt();
        var input = ReadArguments<PromptConfirmInput>(arguments);
        RequireText(input.Question, "question", 4096);
        var answer = await prompt.ConfirmAsync(input.Question, input.DefaultValue, ct)
            .ConfigureAwait(false);
        return Reply(answer);
    }

    private async Task<SandboxHostCallOutcome> PromptAskAsync(
        string arguments,
        CancellationToken ct)
    {
        var prompt = RequirePrompt();
        var input = ReadArguments<PromptTextInput>(arguments);
        RequireText(input.Label, "label", 4096);
        ValidateOptionalText(input.DefaultValue, "defaultValue", 4096);
        return OptionalReply(
            await prompt.AskAsync(input.Label, input.DefaultValue, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PromptSecretAsync(
        string arguments,
        CancellationToken ct)
    {
        var prompt = RequirePrompt();
        var input = ReadArguments<PromptTextInput>(arguments);
        RequireText(input.Label, "label", 4096);
        ValidateOptionalText(input.DefaultValue, "defaultValue", 4096);
        return OptionalReply(
            await prompt.AskSecretAsync(input.Label, input.DefaultValue, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> PromptSelectAsync(
        string arguments,
        CancellationToken ct)
    {
        var prompt = RequirePrompt();
        var input = ReadArguments<PromptSelectInput>(arguments);
        RequireText(input.Label, "label", 4096);
        if (input.Options is null
            || input.Options.Count == 0
            || input.Options.Count > 256
            || input.Options.Any(option => option is null || option.Length > 4096 || HasControl(option)))
        {
            throw Refuse("host.invalid-request", "Prompt options are invalid.");
        }

        var selected = await prompt.SelectAsync(input.Label, input.Options, ct)
            .ConfigureAwait(false);
        return OptionalIntReply(selected);
    }

    private async Task<SandboxHostCallOutcome> PromptShowAsync(
        string arguments,
        CancellationToken ct)
    {
        var prompt = RequirePrompt();
        var input = ReadArguments<PromptShowInput>(arguments);
        RequireText(input.Title, "title", 4096);
        if (input.Lines is null
            || input.Lines.Count > 256
            || input.Lines.Any(line => line is null || line.Length > 4096 || HasControl(line)))
        {
            throw Refuse("host.invalid-request", "Prompt lines are invalid.");
        }

        await prompt.ShowAsync(input.Title, input.Lines, ct).ConfigureAwait(false);
        return ReplyElement(null);
    }

    private IPrompt RequirePrompt()
    {
        if (!_promptBridge)
            throw Refuse("prompt.unavailable", "The interactive prompt bridge is disabled in this host.");
        return _prompt
            ?? throw Refuse("prompt.unavailable", "The host has no interactive prompt service.");
    }

    private T RequireService<T>() where T : class =>
        _services.Find<T>()
        ?? throw Refuse(
            "host.service-unavailable",
            $"Host service '{typeof(T).Name}' is not available in this composition.");

    private void EnsureOwnedGame(string? gameId)
    {
        RequireText(gameId, "gameId", 256);
        if (!_ownedGameIds.Contains(gameId!))
        {
            throw Refuse(
                "host.grant-denied",
                "The game does not belong to this module.");
        }
    }

    private T ReadArguments<T>(string arguments) where T : class
    {
        if (string.IsNullOrWhiteSpace(arguments))
            throw Refuse("host.invalid-request", "Host call arguments are empty.");
        if (Encoding.UTF8.GetByteCount(arguments) > MaxArgumentBytes)
            throw Refuse("host.invalid-request", "Host call arguments exceed the bound.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(arguments, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32,
            });
        }
        catch (JsonException)
        {
            throw Refuse("host.invalid-request", "Host call arguments are not valid strict JSON.");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw Refuse("host.invalid-request", "Host call arguments must be a JSON object.");
            if (FindDuplicateProperty(document.RootElement) is not null)
                throw Refuse("host.invalid-request", "Host call arguments repeat a property.");

            try
            {
                var value = document.RootElement.Deserialize<T>(GuestModuleSession.JsonOptions);
                return value
                    ?? throw Refuse("host.invalid-request", "Host call arguments are incomplete.");
            }
            catch (JsonException)
            {
                throw Refuse("host.invalid-request", "Host call arguments have an invalid shape.");
            }
        }
    }

    private static string? FindDuplicateProperty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    return property.Name;
                var nested = FindDuplicateProperty(property.Value);
                if (nested is not null)
                    return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindDuplicateProperty(item);
                if (nested is not null)
                    return nested;
            }
        }

        return null;
    }

    private static void RequireText(string? value, string label, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || HasControl(value))
        {
            throw Refuse("host.invalid-request", $"Argument '{label}' is invalid.");
        }
    }

    private static void ValidateBoundedText(string? value, string label)
    {
        if (value is not null && (value.Length > 4096 || HasControl(value)))
            throw Refuse("host.invalid-request", $"Argument '{label}' is invalid.");
    }

    private static void ValidateOptionalText(string? value, string label, int maxLength)
    {
        if (value is not null && (value.Length > maxLength || HasControl(value)))
            throw Refuse("host.invalid-request", $"Argument '{label}' is invalid.");
    }

    private static bool HasControl(string value)
    {
        foreach (var character in value)
        {
            if (character == '\0' || char.IsControl(character))
                return true;
        }

        return false;
    }

    private static string BoundToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
            return string.Empty;
        return token.Length <= 96 && !HasControl(token) ? token : "invalid";
    }

    private static string Bound(string? message) =>
        string.IsNullOrEmpty(message)
            ? "The host refused the operation."
            : message.Length <= MaxErrorMessageBytes
                ? message
                : message[..MaxErrorMessageBytes];

    private static HostCallRefusal Refuse(string code, string message) =>
        new(code, message);

    private static SandboxHostCallOutcome Reply<T>(T value)
    {
        var element = value is null
            ? (JsonElement?)null
            : JsonSerializer.SerializeToElement(value, GuestModuleSession.JsonOptions);
        return ReplyElement(element);
    }

    private static SandboxHostCallOutcome OptionalReply<T>(T? value) where T : class
    {
        var element = value is null
            ? (JsonElement?)null
            : JsonSerializer.SerializeToElement(value, GuestModuleSession.JsonOptions);
        return ReplyElement(element);
    }

    private static SandboxHostCallOutcome OptionalIntReply(int? value)
    {
        JsonElement? element = value is null
            ? null
            : JsonSerializer.SerializeToElement(value.Value, GuestModuleSession.JsonOptions);
        return ReplyElement(element);
    }

    private static SandboxHostCallOutcome ReplyElement(JsonElement? element)
    {
        var envelope = GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, element));
        return SandboxHostCallOutcome.Success(envelope);
    }

    private sealed class HostCallRefusal(string code, string message) : Exception(message)
    {
        internal string Code { get; } = code;
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record EmptyInput;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record HttpRequestInput(
        string Method,
        string Url,
        IReadOnlyList<HttpHeaderInput>? Headers,
        string? BodyBase64 = null);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record HttpHeaderInput(string Name, IReadOnlyList<string>? Values);

    public sealed record HttpHeaderOutput(string Name, IReadOnlyList<string> Values);

    public sealed record HttpResponseOutput(
        int Status,
        IReadOnlyList<HttpHeaderOutput> Headers,
        string? BodyBase64,
        string? ContinuationId = null);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record HttpChunkInput(string ContinuationId);

    public sealed record HttpChunkOutput(string? BodyBase64, bool More);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record GameGateInput(string GameId, string? InstanceId);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record OptionalGameInput(string? GameId);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record GameIdInput(string GameId);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record RunningForInput(string GameId, string? InstanceId);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SettingsKeyInput(string Key);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SessionIdInput(string SessionId);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ProcessSessionReadInput(string SessionId, int MaxChars);

    public sealed record ProcessSessionSnapshotOutput(
        string Id,
        int? ProcessId,
        bool HasExited,
        int? ExitCode);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record JavaInspectInput(string Executable, int MinimumMajor);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountIdInput(string AccountId);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountReferenceInput(string Reference);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ConsumerInput(string? ConsumerId = "default");

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountSessionInput(Account? Account, string Capability);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountSessionHealthInput(Account? Account, string? Capability);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record PromptConfirmInput(string Question, bool DefaultValue = false);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record PromptTextInput(string Label, string? DefaultValue = null);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record PromptSelectInput(string Label, IReadOnlyList<string>? Options);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record PromptShowInput(string Title, IReadOnlyList<string>? Lines);
}
