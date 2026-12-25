using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.GameKit;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.LauncherHost;

/// <summary>Host-owned implementation of every guest service call exposed by the guest
/// service proxies in <c>Re.Sandbox.Guest</c>. The bridge resolves services lazily from the
/// live module bag, validates guest arguments strictly, enforces declared origin/game scope, and
/// keeps credentials, process ownership and network transport in the host process.</summary>
internal sealed class GuestHostServiceBridge
{
    internal const int MaxArgumentBytes = 256 * 1024;
    internal const int MaxHttpRequestBodyBytes = 24 * 1024;

    /// <summary>Legacy non-streaming <c>http.request</c> still buffers its complete body inline
    /// and keeps the original 4 MiB bound. Guest runtimes opt into true streaming responses;
    /// that path uses <see cref="MaxHttpStreamingResponseBodyBytes"/>.</summary>
    internal const int MaxHttpResponseBodyBytes = 4 * 1024 * 1024;

    /// <summary>Hard cumulative response-body cap for streaming HTTP responses (2 GiB).</summary>
    internal const long MaxHttpStreamingResponseBodyBytes = 2L * 1024 * 1024 * 1024;

    internal const int HttpResponseChunkBytes = 16 * 1024;
    internal const int MaxHttpHeaders = 128;
    internal const int MaxHttpHeaderValueBytes = 8 * 1024;
    internal const int MaxHttpHeaderBytes = 16 * 1024;
    internal const int MaxHttpUrlBytes = 8 * 1024;
    internal const int MaxHttpContinuations = 4;
    internal const int MaxErrorMessageBytes = 512;

    /// <summary>Legacy non-streaming request budget, preserved from the original bridge.</summary>
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Time allowed to obtain response headers per hop.</summary>
    private static readonly TimeSpan DefaultHttpHeadersTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Idle/per-chunk read timeout; each read chunk gets a fresh budget so a long but
    /// healthy download is never cut off by a fixed total-response timeout.</summary>
    private static readonly TimeSpan DefaultHttpChunkTimeout = TimeSpan.FromSeconds(30);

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
    private readonly IReadOnlyDictionary<string, string> _resolvedWritableRoots;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _resolvedAdditionalRoots;
    private readonly IReadOnlyList<string> _extraWritableRoots;
    private readonly IPrompt? _prompt;
    private readonly bool _promptBridge;
    private readonly HttpClient _http;
    private readonly TimeSpan _httpHeadersTimeout;
    private readonly TimeSpan _httpChunkTimeout;
    private readonly long _maxHttpStreamingResponseBodyBytes;
    private readonly HashSet<string> _ownedProcessSessions = new(StringComparer.Ordinal);
    private readonly object _processSessionGate = new();
    private readonly Dictionary<string, HttpContinuation> _httpContinuations =
        new(StringComparer.Ordinal);
    private readonly object _httpContinuationGate = new();
    private readonly ConcurrentDictionary<string, IProcessStarter> _processStarters =
        new(StringComparer.Ordinal);
    private readonly string _moduleId;
    private readonly HashSet<string> _ownedPlaySessions = new(StringComparer.Ordinal);
    private readonly object _playSessionGate = new();
    private readonly object _sessionFileGate = new();
    private readonly Dictionary<string, AccountSessionFileLease> _sessionFileLeases =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _sessionFileLeaseTimes =
        new(StringComparer.Ordinal);
    private readonly List<string> _sessionFileLeaseOrder = [];
    private static readonly TimeSpan SessionFileLeaseLifetime = TimeSpan.FromMinutes(10);
    private AccountSessionFileProjection? _sessionFileProjection;
    private readonly object _accountSelectionGate = new();
    private readonly HashSet<string> _capabilitySelectedAccounts = new(StringComparer.Ordinal);
    private readonly IReadOnlySet<string> _declaredCapabilities;
    private readonly IReadOnlyList<GuestHttpCredentialBinding> _httpCredentials;
    private readonly IReadOnlyList<GuestLaunchCredentialBinding> _launchCredentials;
    private readonly GuestCredentialVault _credentialVault;
    private static readonly PluginId HostCredentialProvider = new("host.sandbox-credentials");
    private readonly Func<ProcessSessionSpec, ProcessSessionSpec?>? _confineProcessSession;
    private readonly string? _snapshotDirectory;

    internal GuestHostServiceBridge(
        ModuleServices services,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlySet<string> ownedGameIds,
        IPrompt? prompt,
        bool promptBridge,
        HttpClient? http = null,
        string moduleId = "unknown",
        IReadOnlyDictionary<string, string>? resolvedWritableRoots = null,
        IReadOnlyList<string>? writableRoots = null,
        TimeSpan? httpHeadersTimeout = null,
        TimeSpan? httpChunkTimeout = null,
        long maxHttpStreamingResponseBodyBytes = MaxHttpStreamingResponseBodyBytes,
        Func<ProcessSessionSpec, ProcessSessionSpec?>? confineProcessSession = null,
        string? snapshotDirectory = null,
        IReadOnlyCollection<string>? declaredCapabilities = null,
        IReadOnlyList<GuestHttpCredentialBinding>? httpCredentials = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resolvedAdditionalRoots = null,
        IReadOnlyList<GuestLaunchCredentialBinding>? launchCredentials = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
        _resolvedRoots = resolvedRoots
            ?? throw new ArgumentNullException(nameof(resolvedRoots));
        _resolvedWritableRoots = resolvedWritableRoots is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(resolvedWritableRoots, StringComparer.Ordinal);
        _resolvedAdditionalRoots = resolvedAdditionalRoots is null
            ? ImmutableDictionary<string, IReadOnlyList<string>>.Empty
            : new Dictionary<string, IReadOnlyList<string>>(
                resolvedAdditionalRoots,
                StringComparer.Ordinal);
        _extraWritableRoots = writableRoots is null ? [] : [.. writableRoots];
        _ownedGameIds = ownedGameIds ?? throw new ArgumentNullException(nameof(ownedGameIds));
        _prompt = prompt;
        _promptBridge = promptBridge;
        _http = http ?? DefaultHttp;
        _httpHeadersTimeout = ValidateHttpTimeout(
            httpHeadersTimeout ?? DefaultHttpHeadersTimeout,
            nameof(httpHeadersTimeout));
        _httpChunkTimeout = ValidateHttpTimeout(
            httpChunkTimeout ?? DefaultHttpChunkTimeout,
            nameof(httpChunkTimeout));
        if (maxHttpStreamingResponseBodyBytes <= 0
            || maxHttpStreamingResponseBodyBytes > MaxHttpStreamingResponseBodyBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxHttpStreamingResponseBodyBytes));
        }
        _maxHttpStreamingResponseBodyBytes = maxHttpStreamingResponseBodyBytes;
        _confineProcessSession = confineProcessSession;
        _snapshotDirectory = string.IsNullOrWhiteSpace(snapshotDirectory)
            ? null
            : Path.GetFullPath(snapshotDirectory);
        _moduleId = string.IsNullOrWhiteSpace(moduleId) || moduleId.Length > 128
            || moduleId.Any(char.IsControl)
            ? "unknown"
            : moduleId;
        _declaredCapabilities = declaredCapabilities is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : declaredCapabilities.ToHashSet(StringComparer.Ordinal);
        _httpCredentials = httpCredentials is null ? [] : [.. httpCredentials.Where(item => item is not null)];
        _launchCredentials = launchCredentials is null
            ? []
            : [.. launchCredentials.Where(item => item is not null)];
        var credentialValues = new Dictionary<SecretRef, string>();
        foreach (var binding in _launchCredentials)
        {
            if (string.IsNullOrEmpty(binding.Value))
                continue;
            if (string.IsNullOrWhiteSpace(binding.Name)
                || string.IsNullOrWhiteSpace(binding.Usage)
                || string.IsNullOrWhiteSpace(binding.Placeholder))
            {
                throw new ArgumentException(
                    "Launch credential bindings must declare a name, usage and placeholder.",
                    nameof(launchCredentials));
            }
            if (!credentialValues.TryAdd(
                    GuestLaunchCredentialBindings.ReferenceFor(binding),
                    binding.Value))
            {
                throw new ArgumentException(
                    "Launch credential bindings must be unique per name and usage.",
                    nameof(launchCredentials));
            }
        }
        _credentialVault = new GuestCredentialVault(credentialValues);
    }

    private static TimeSpan ValidateHttpTimeout(TimeSpan value, string parameterName)
    {
        if (value <= TimeSpan.Zero || value == Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(parameterName);
        return value;
    }

    internal string RegisterProcessStarter(IProcessStarter starter)
    {
        ArgumentNullException.ThrowIfNull(starter);
        if (_processStarters.Count >= 16)
            throw new InvalidOperationException("Too many active guest launch process boundaries.");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _processStarters[token] = starter;
        return token;
    }

    internal void UnregisterProcessStarter(string token) =>
        _processStarters.TryRemove(token, out _);

    internal async Task<SandboxHostCallOutcome> HandleAsync(
        SandboxHostCallRequest request,
        CancellationToken ct,
        GuestDispatchConsent? consent = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        PruneExpiredSessionFiles();
        try
        {
            return request.Operation switch
            {
                "http.request" => await HttpRequestAsync(request.Arguments, ct).ConfigureAwait(false),
                "http.read" => await HttpReadAsync(request.Arguments, ct).ConfigureAwait(false),
                "http.close" => await HttpCloseAsync(request.Arguments, ct).ConfigureAwait(false),
                "gate.launch" => await LaunchGateAsync(request.Arguments, ct).ConfigureAwait(false),
                "gate.update" => await UpdateGateAsync(request.Arguments, ct).ConfigureAwait(false),
                "gate.content-update" => await ContentUpdateGateAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "external-play.begin" => await ExternalPlayBeginAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "external-play.stop" => await ExternalPlayStopAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "process.query" => QueryProcesses(request.Arguments),
                "process-session.start" => await ProcessSessionStartAsync(
                        request.Arguments,
                        consent,
                        ct)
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
                "java.inspect-home" => await InspectJavaHomeAsync(
                        request.Arguments,
                        consent,
                        ct)
                    .ConfigureAwait(false),
                "import.stage-directory" => await ImportStageDirectoryAsync(
                        request.Arguments,
                        consent,
                        ct)
                    .ConfigureAwait(false),
                "selected-file.stage-input" => await SelectedFileStageInputAsync(
                        request.Arguments,
                        consent,
                        ct)
                    .ConfigureAwait(false),
                "selected-file.export-output" => await SelectedFileExportOutputAsync(
                        request.Arguments,
                        consent,
                        ct)
                    .ConfigureAwait(false),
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
                "account.session.selected" => await AccountSessionSelectedAsync(
                        request.Arguments,
                        ct)
                    .ConfigureAwait(false),
                "account.session-file.reserve" => await AccountSessionFileReserveAsync(
                        request.Arguments,
                        ct)
                    .ConfigureAwait(false),
                "account.session-file.materialize" => await AccountSessionFileMaterializeAsync(
                        request.Arguments,
                        ct)
                    .ConfigureAwait(false),
                "account.session-file.delete" => await AccountSessionFileDeleteAsync(
                        request.Arguments,
                        ct)
                    .ConfigureAwait(false),
                "account.session-file.release" => await AccountSessionFileReleaseAsync(
                        request.Arguments,
                        ct)
                    .ConfigureAwait(false),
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
                "launch.workflow.launch" => await LaunchWorkflowAsync(
                        request.Arguments,
                        consent,
                        ct)
                    .ConfigureAwait(false),
                "launch.workflow.account-launch" => await AccountLaunchWorkflowAsync(
                        request.Arguments,
                        consent,
                        ct)
                    .ConfigureAwait(false),
                "external.handoff" => await ExternalHandoffAsync(
                        request.Arguments,
                        consent,
                        ct)
                    .ConfigureAwait(false),
                "reconciliation.plan" => await ReconciliationPlanAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "reconciliation.install" => await ReconciliationApplyAsync(
                        request.Arguments, repair: false, ct)
                    .ConfigureAwait(false),
                "reconciliation.repair" => await ReconciliationApplyAsync(
                        request.Arguments, repair: true, ct)
                    .ConfigureAwait(false),
                "reconciliation.stage-overrides" => await ReconciliationStageOverridesAsync(
                        request.Arguments, ct)
                    .ConfigureAwait(false),
                "reconciliation.inspect" => await ReconciliationInspectAsync(request.Arguments, ct)
                    .ConfigureAwait(false),
                "launchable.process-start" => await LaunchableProcessStartAsync(
                        request.ResourceId,
                        request.Arguments,
                        ct)
                    .ConfigureAwait(false),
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

        if (input.Streaming)
            return await HttpStreamingRequestAsync(input.Method, uri, headers, body, ct)
                .ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HttpTimeout);
        try
        {
            using var response = await SendGuestHttpAsync(
                    input.Method,
                    uri,
                    headers,
                    body,
                    timeout.Token)
                .ConfigureAwait(false);
            var status = ReadHttpStatus(response);
            var responseHeaders = ReadHttpResponseHeaders(response);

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
        catch (OperationCanceledException) when (
            !ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw Refuse(
                "host.operation-failed",
                $"HTTP request timed out after {HttpTimeout.TotalSeconds:0.###} seconds.");
        }
    }

    private async Task<SandboxHostCallOutcome> HttpStreamingRequestAsync(
        string method,
        Uri uri,
        IReadOnlyList<HttpHeaderInput> headers,
        byte[]? body,
        CancellationToken ct)
    {
        var response = await SendGuestHttpAsync(method, uri, headers, body, ct)
            .ConfigureAwait(false);
        var ownsResponseLocally = true;
        HttpContinuation? continuation = null;
        try
        {
            var status = ReadHttpStatus(response);
            var declaredLength = response.Content?.Headers.ContentLength;
            if (declaredLength > _maxHttpStreamingResponseBodyBytes)
            {
                throw Refuse(
                    "host.operation-failed",
                    $"HTTP response body exceeds the guest bound of {_maxHttpStreamingResponseBodyBytes} bytes.");
            }

            var responseHeaders = ReadHttpResponseHeaders(response);
            if (response.Content is null)
                return Reply(new HttpResponseOutput(status, responseHeaders, null));

            var stream = await response.Content
                .ReadAsStreamAsync(ct)
                .ConfigureAwait(false);
            continuation = new HttpContinuation(
                response,
                stream,
                _httpChunkTimeout,
                _maxHttpStreamingResponseBodyBytes);
            ownsResponseLocally = false;
            var first = await continuation.ReadStreamChunkAsync(ct).ConfigureAwait(false);
            if (!first.More)
            {
                continuation.Dispose();
                continuation = null;
                return Reply(new HttpResponseOutput(
                    status,
                    responseHeaders,
                    first.Data.Length == 0 ? null : Convert.ToBase64String(first.Data)));
            }

            var continuationId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16))
                .ToLowerInvariant();
            var firstChunk = Convert.ToBase64String(first.Data);
            StoreHttpContinuation(continuationId, continuation);
            continuation = null;
            return Reply(new HttpResponseOutput(
                status,
                responseHeaders,
                firstChunk,
                continuationId));
        }
        catch
        {
            continuation?.Dispose();
            throw;
        }
        finally
        {
            if (ownsResponseLocally)
                response.Dispose();
        }
    }

    private static int ReadHttpStatus(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        if (status is < 100 or > 599)
            throw Refuse("host.operation-failed", "HTTP response status is invalid.");
        return status;
    }

    private static List<HttpHeaderOutput> ReadHttpResponseHeaders(HttpResponseMessage response)
    {
        var responseHeaders = new List<HttpHeaderOutput>();
        CollectHeaders(response.Headers, responseHeaders);
        if (response.Content is not null)
            CollectHeaders(response.Content.Headers, responseHeaders);
        if (responseHeaders.Count > MaxHttpHeaders)
            throw Refuse("host.operation-failed", "HTTP response has too many headers.");
        return responseHeaders;
    }

    private async Task<HttpResponseMessage> SendGuestHttpAsync(
        string initialMethod,
        Uri initialUri,
        IReadOnlyList<HttpHeaderInput> headers,
        byte[]? initialBody,
        CancellationToken ct)
    {
        const int maxRedirects = 5;
        var method = initialMethod;
        var uri = initialUri;
        var body = initialBody;
        var stripSensitiveHeaders = false;
        for (var hop = 0; ; hop++)
        {
            var activeCredentials = ResolveHttpCredentialBindings(uri);
            using var request = new HttpRequestMessage(new HttpMethod(method), uri);
            if (body is not null)
                request.Content = new ByteArrayContent(body);
            foreach (var header in headers)
            {
                ValidateHeader(header, requestHeaders: true);
                var validHeader = header!;
                var values = validHeader.Values!;
                if (ForbiddenHttpRequestHeaders.Contains(validHeader.Name))
                {
                    throw Refuse(
                        "host.invalid-request",
                        $"HTTP request header '{validHeader.Name}' is not permitted.");
                }
                if (stripSensitiveHeaders
                    && (string.Equals(validHeader.Name, "Authorization", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(validHeader.Name, "Cookie", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                if (body is null
                    && validHeader.Name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (activeCredentials.Any(binding =>
                        string.Equals(binding.Header, validHeader.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw Refuse(
                        "host.grant-denied",
                        "A guest-supplied header conflicts with a host credential binding.");
                }
                if (request.Content is not null
                    && request.Content.Headers.TryAddWithoutValidation(validHeader.Name, values))
                {
                    continue;
                }

                if (!request.Headers.TryAddWithoutValidation(validHeader.Name, values))
                {
                    throw Refuse(
                        "host.invalid-request",
                        $"HTTP request header '{validHeader.Name}' is invalid.");
                }
            }

            foreach (var binding in activeCredentials)
            {
                var value = string.Concat(binding.Prefix ?? string.Empty, binding.Value);
                if (!request.Headers.TryAddWithoutValidation(binding.Header, value))
                {
                    throw Refuse(
                        "host.operation-failed",
                        "The host credential binding could not be applied to the HTTP request.");
                }
            }

            using var headersTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headersTimeout.CancelAfter(_httpHeadersTimeout);
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        headersTimeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (
                !ct.IsCancellationRequested && headersTimeout.IsCancellationRequested)
            {
                throw Refuse(
                    "host.operation-failed",
                    $"HTTP response headers timed out after {_httpHeadersTimeout.TotalSeconds:0.###} seconds.");
            }

            if (!IsHttpRedirect(response.StatusCode))
                return response;
            var location = response.Headers.Location;
            if (location is null)
                return response;
            if (hop >= maxRedirects)
            {
                response.Dispose();
                throw Refuse("host.operation-failed", "HTTP redirect limit exceeded.");
            }

            var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (next.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(next.UserInfo)
                || !string.IsNullOrEmpty(next.Fragment))
            {
                response.Dispose();
                throw Refuse(
                    "host.grant-denied",
                    "HTTP redirect target must be an https origin without user info or fragment.");
            }
            if (!IsOriginGranted(next))
            {
                response.Dispose();
                throw Refuse(
                    "host.grant-denied",
                    "HTTP redirect origin is not granted by sandbox.grants.json.");
            }

            if ((response.StatusCode == HttpStatusCode.SeeOther && method != "HEAD")
                || (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                    && method == "POST"))
            {
                method = "GET";
                body = null;
            }
            if (!IsSameHttpOrigin(uri, next))
                stripSensitiveHeaders = true;
            response.Dispose();
            uri = next;
        }
    }

    private static bool IsSameHttpOrigin(Uri left, Uri right) =>
        string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase)
        && left.Port == right.Port;

    private static bool IsHttpRedirect(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
        or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private async Task<SandboxHostCallOutcome> HttpReadAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<HttpChunkInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.ContinuationId)
            || input.ContinuationId.Length > 128
            || GuestJson.HasControl(input.ContinuationId))
        {
            throw Refuse("host.invalid-request", "HTTP continuation id is invalid.");
        }

        HttpContinuation state;
        byte[]? bufferedChunk = null;
        var bufferedMore = false;
        var buffered = false;
        lock (_httpContinuationGate)
        {
            if (!_httpContinuations.TryGetValue(input.ContinuationId, out state!))
                throw Refuse("host.http-stream-not-found", "HTTP response continuation no longer exists.");
            if (state.IsBuffered)
            {
                buffered = true;
                (bufferedChunk, bufferedMore) = state.ReadBuffered();
                if (!bufferedMore)
                    _httpContinuations.Remove(input.ContinuationId);
            }
        }

        if (buffered)
        {
            return Reply(new HttpChunkOutput(
                bufferedChunk!.Length == 0 ? null : Convert.ToBase64String(bufferedChunk),
                bufferedMore));
        }

        try
        {
            var (data, more) = await state.ReadStreamChunkAsync(ct).ConfigureAwait(false);
            if (!more)
            {
                RemoveHttpContinuation(input.ContinuationId, state);
                await state.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return Reply(new HttpChunkOutput(
                data.Length == 0 ? null : Convert.ToBase64String(data),
                more));
        }
        catch
        {
            RemoveHttpContinuation(input.ContinuationId, state);
            await state.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<SandboxHostCallOutcome> HttpCloseAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<HttpChunkInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.ContinuationId)
            || input.ContinuationId.Length > 128
            || GuestJson.HasControl(input.ContinuationId))
        {
            throw Refuse("host.invalid-request", "HTTP continuation id is invalid.");
        }

        HttpContinuation? state = null;
        lock (_httpContinuationGate)
            _httpContinuations.Remove(input.ContinuationId, out state);
        if (state is not null)
            await state.CloseAsync(ct).ConfigureAwait(false);
        return ReplyElement(null);
    }

    /// <summary>Closes every live response continuation (streams and legacy buffers). Called
    /// after one guest worker dispatch finishes and when the owning session is disposed so an
    /// abandoned stream cannot keep an HTTP response or connection alive.</summary>
    internal void CloseHttpContinuations()
    {
        List<HttpContinuation> states;
        lock (_httpContinuationGate)
        {
            states = [.. _httpContinuations.Values];
            _httpContinuations.Clear();
        }

        foreach (var state in states)
            state.Dispose();
    }

    public void Dispose()
    {
        CloseHttpContinuations();
        List<AccountSessionFileLease> leases;
        lock (_sessionFileGate)
        {
            leases = [.. _sessionFileLeases.Values];
            _sessionFileLeases.Clear();
            _sessionFileLeaseOrder.Clear();
            _sessionFileLeaseTimes.Clear();
        }
        foreach (var lease in leases)
            _ = lease.DisposeAsync();
    }

    private void PruneExpiredSessionFiles()
    {
        List<AccountSessionFileLease> expired = [];
        var cutoff = DateTimeOffset.UtcNow - SessionFileLeaseLifetime;
        lock (_sessionFileGate)
        {
            if (_sessionFileLeases.Count == 0)
                return;
            for (var index = _sessionFileLeaseOrder.Count - 1; index >= 0; index--)
            {
                var id = _sessionFileLeaseOrder[index];
                if (!_sessionFileLeaseTimes.TryGetValue(id, out var created)
                    || created > cutoff)
                {
                    continue;
                }
                _sessionFileLeaseOrder.RemoveAt(index);
                _sessionFileLeaseTimes.Remove(id);
                if (_sessionFileLeases.Remove(id, out var lease))
                    expired.Add(lease);
            }
        }

        foreach (var lease in expired)
            _ = lease.DisposeAsync();
    }

    private ProcessSessionSpec ConfineProcessSession(ProcessSessionSpec validated)
    {
        if (_confineProcessSession is not null)
        {
            return _confineProcessSession(validated)
                ?? throw Refuse(
                    "host.grant-denied",
                    "The confined process boundary refused this guest process.");
        }

        var factory = SandboxedGuestProcessFactory.ForCurrentRelease();
        var result = factory.Build(
            _grants,
            _resolvedRoots,
            _resolvedWritableRoots,
            _extraWritableRoots,
            _snapshotDirectory,
            validated,
            _resolvedAdditionalRoots);
        if (!result.IsAllowed || result.Process is null)
        {
            var detail = result.Refusals.IsDefaultOrEmpty
                ? "The confined process plan was refused."
                : string.Join(
                    "; ",
                    result.Refusals
                        .Take(3)
                        .Select(refusal => refusal.Detail)
                        .Where(text => !string.IsNullOrWhiteSpace(text)));
            throw Refuse("host.grant-denied", Bound(detail));
        }
        return result.Process.Session;
    }

    private void RemoveHttpContinuation(string continuationId, HttpContinuation state)
    {
        lock (_httpContinuationGate)
        {
            if (_httpContinuations.TryGetValue(continuationId, out var current)
                && ReferenceEquals(current, state))
            {
                _httpContinuations.Remove(continuationId);
            }
        }
    }

    private void StoreHttpContinuation(string continuationId, HttpContinuation state)
    {
        List<HttpContinuation>? evicted = null;
        lock (_httpContinuationGate)
        {
            while (_httpContinuations.Count >= MaxHttpContinuations)
            {
                var oldest = _httpContinuations.Keys.First();
                if (_httpContinuations.Remove(oldest, out var old))
                    (evicted ??= []).Add(old);
                else
                    break;
            }

            _httpContinuations[continuationId] = state;
        }

        if (evicted is null)
            return;
        foreach (var item in evicted)
            item.Dispose();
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
        StoreHttpContinuation(
            continuationId,
            new HttpContinuation(body, HttpResponseChunkBytes));

        return new HttpResponseOutput(
            status,
            headers,
            Convert.ToBase64String(firstChunk),
            continuationId);
    }

    private sealed class HttpContinuation : IDisposable
    {
        private readonly byte[]? _bufferedBody;
        private int _bufferedOffset;
        private readonly HttpResponseMessage? _response;
        private readonly Stream? _stream;
        private readonly TimeSpan _chunkTimeout;
        private readonly long _maxBytes;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly CancellationTokenSource _abort = new();
        private long _bytesRead;
        private volatile bool _closed;
        private int _disposed;

        internal HttpContinuation(byte[] body, int offset)
        {
            _bufferedBody = body;
            _bufferedOffset = offset;
        }

        internal HttpContinuation(
            HttpResponseMessage response,
            Stream stream,
            TimeSpan chunkTimeout,
            long maxBytes)
        {
            _response = response;
            _stream = stream;
            _chunkTimeout = chunkTimeout;
            _maxBytes = maxBytes;
        }

        internal bool IsBuffered => _bufferedBody is not null;

        internal (byte[] Data, bool More) ReadBuffered()
        {
            var body = _bufferedBody!;
            var remaining = body.Length - _bufferedOffset;
            var take = Math.Min(HttpResponseChunkBytes, remaining);
            var data = body.AsSpan(_bufferedOffset, take).ToArray();
            _bufferedOffset += take;
            return (data, _bufferedOffset < body.Length);
        }

        internal async ValueTask<(byte[] Data, bool More)> ReadStreamChunkAsync(
            CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_closed)
                {
                    throw Refuse(
                        "host.http-stream-not-found",
                        "HTTP response continuation no longer exists.");
                }

                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(
                    ct,
                    _abort.Token);
                readTimeout.CancelAfter(_chunkTimeout);

                async ValueTask<int> ReadAsync(Memory<byte> buffer)
                {
                    try
                    {
                        return await _stream!.ReadAsync(buffer, readTimeout.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (_abort.IsCancellationRequested)
                    {
                        _closed = true;
                        throw Refuse(
                            "host.http-stream-not-found",
                            "HTTP response continuation was closed.");
                    }
                    catch (OperationCanceledException)
                    {
                        _closed = true;
                        throw Refuse(
                            "host.operation-failed",
                            $"HTTP response read timed out after {_chunkTimeout.TotalSeconds:0.###} seconds.");
                    }
                }

                var remaining = _maxBytes - _bytesRead;
                if (remaining <= 0)
                {
                    var probe = new byte[1];
                    var read = await ReadAsync(probe).ConfigureAwait(false);
                    if (read == 0)
                    {
                        _closed = true;
                        return ([], false);
                    }

                    _closed = true;
                    throw Refuse(
                        "host.operation-failed",
                        $"HTTP response body exceeds the guest bound of {_maxBytes} bytes.");
                }

                var take = (int)Math.Min(HttpResponseChunkBytes, remaining);
                var buffer = new byte[take];
                var total = 0;
                while (total < take)
                {
                    var read = await ReadAsync(buffer.AsMemory(total, take - total))
                        .ConfigureAwait(false);
                    if (read == 0)
                        break;
                    total += read;
                }

                if (total == 0)
                {
                    _closed = true;
                    return ([], false);
                }

                _bytesRead += total;
                var more = total == take;
                if (!more)
                    _closed = true;
                var data = total == buffer.Length
                    ? buffer
                    : buffer.AsSpan(0, total).ToArray();
                return (data, more);
            }
            finally
            {
                _gate.Release();
            }
        }

        internal async Task CloseAsync(CancellationToken ct)
        {
            _abort.Cancel();
            var entered = false;
            try
            {
                await _gate.WaitAsync(ct).ConfigureAwait(false);
                entered = true;
            }
            catch (OperationCanceledException)
            {
            }

            if (!entered)
            {
                CloseCore();
                return;
            }

            try
            {
                CloseCore();
            }
            finally
            {
                _gate.Release();
            }
        }

        public void Dispose()
        {
            _abort.Cancel();
            if (_gate.Wait(0))
            {
                try
                {
                    CloseCore();
                }
                finally
                {
                    _gate.Release();
                }
            }
            else
            {
                CloseCore();
            }
        }

        private void CloseCore()
        {
            _closed = true;
            _abort.Cancel();
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _stream?.Dispose();
                _response?.Dispose();
            }
        }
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
            string? tunnel = null;
            if (!IsPublicAddress(address) && (tunnel = SyntheticDnsTunnel(host, port, address)) is null)
                continue;
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                // Linux SO_BINDTODEVICE: never let a synthetic answer fall through to the LAN.
                if (tunnel is not null)
                    socket.SetRawSocketOption(1, 25, Encoding.UTF8.GetBytes(tunnel + '\0'));
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken)
                    .ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) when (!cancellationToken.IsCancellationRequested)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException(
            "The granted HTTP origin did not resolve to a public routable address.");
    }

    // Some Linux TUN resolvers allocate synthetic A records in the benchmarking block.
    // Accept only named HTTPS origins routed from a tunnel in that same block, never
    // the tunnel's own on-link subnet (including its DNS and gateway endpoints).
    private static string? SyntheticDnsTunnel(string host, int port, IPAddress address)
    {
        if (!OperatingSystem.IsLinux() || port != 443 || IPAddress.TryParse(host, out _)
            || !SyntheticPool.Contains(address))
            return null;
        using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            route.Connect(address, port); // Route lookup only; sends no datagram.
            if (route.LocalEndPoint is not IPEndPoint local || !SyntheticPool.Contains(local.Address))
                return null;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!File.Exists($"/sys/class/net/{adapter.Name}/tun_flags"))
                    continue;
                foreach (var ip in adapter.GetIPProperties().UnicastAddresses)
                    if (ip.Address.Equals(local.Address) && IsSyntheticPeer(address, ip.Address, ip.PrefixLength))
                        return adapter.Name;
            }
        }
        catch (SocketException) { return null; }
        catch (NetworkInformationException) { return null; }
        return null;
    }

    private static readonly IPNetwork SyntheticPool = IPNetwork.Parse("198.18.0.0/15");

    internal static bool IsSyntheticPeer(IPAddress answer, IPAddress local, int prefixLength)
    {
        if (answer.AddressFamily != AddressFamily.InterNetwork || local.AddressFamily != AddressFamily.InterNetwork
            || !SyntheticPool.Contains(answer) || !SyntheticPool.Contains(local) || prefixLength is < 15 or > 32)
            return false;
        var network = local.GetAddressBytes();
        for (var bit = prefixLength; bit < 32; bit++)
            network[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        return !new IPNetwork(new IPAddress(network), prefixLength).Contains(answer);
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
                || (bytes[0] == 198 && bytes[1] is 18 or 19)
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
            || (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B)
            || (v6[0] == 0xFE && (v6[1] & 0xC0) is 0x80 or 0xC0)
            || (v6[0] == 0xFF)
            || (v6[0] == 0x20 && v6[1] == 0x01 && (v6[2] == 0x0D && v6[3] == 0xB8
                || v6[2] == 0x00 && v6[3] == 0x00))
            || (v6[0] == 0x20 && v6[1] == 0x02)
            || v6[0] == 0x01 && v6[1] == 0x00 && v6[2] == 0 && v6[3] == 0);
    }

    internal bool IsOriginGranted(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
            return false;
        foreach (var grant in _grants.Origins)
        {
            if (OriginMatches(grant, uri))
                return true;
        }

        return false;
    }

    private static bool OriginMatches(SandboxOriginGrant grant, Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
            return false;
        if (!string.Equals(uri.Host, grant.Host, StringComparison.OrdinalIgnoreCase))
            return false;
        var port = uri.IsDefaultPort ? 443 : uri.Port;
        if (port != grant.Port)
            return false;
        return PathMatchesPrefix(uri.AbsolutePath, grant.PathPrefix);
    }

    private IReadOnlyList<GuestHttpCredentialBinding> ResolveHttpCredentialBindings(Uri uri)
    {
        var matchedOrigins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in _grants.Origins)
        {
            if (OriginMatches(grant, uri))
                matchedOrigins.Add(grant.Name);
        }
        if (matchedOrigins.Count == 0)
        {
            throw Refuse(
                "host.grant-denied",
                "HTTP origin is not granted by sandbox.grants.json.");
        }

        var active = new List<GuestHttpCredentialBinding>();
        foreach (var grant in _grants.Credentials)
        {
            if (!string.Equals(grant.Usage, "http", StringComparison.Ordinal))
                continue;
            if (!grant.Origins.Any(matchedOrigins.Contains))
                continue;

            var binding = _httpCredentials.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, grant.Name, StringComparison.Ordinal));
            if (binding is null)
            {
                if (grant.Optional)
                    continue;
                throw Refuse(
                    "host.grant-denied",
                    $"HTTP credential grant '{grant.Name}' is unavailable.");
            }
            if (string.IsNullOrEmpty(binding.Value))
            {
                if (grant.Optional)
                    continue;
                throw Refuse(
                    "host.grant-denied",
                    $"HTTP credential grant '{grant.Name}' has no host secret.");
            }
            active.Add(binding);
        }

        for (var left = 0; left < active.Count; left++)
        {
            for (var right = left + 1; right < active.Count; right++)
            {
                if (string.Equals(
                        active[left].Header,
                        active[right].Header,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw Refuse(
                        "host.grant-denied",
                        "HTTP credential bindings are ambiguous for this request origin.");
                }
            }
        }

        return active;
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
            || GuestJson.HasControl(header.Name))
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
                || GuestJson.HasControl(value))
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

    private async Task<SandboxHostCallOutcome> ContentUpdateGateAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<GameGateInput>(arguments);
        EnsureOwnedGame(input.GameId);
        ValidateBoundedText(input.InstanceId, "instanceId");
        var gate = RequireService<IContentUpdateGate>();
        var result = await gate
            .PrepareLaunchAsync(input.GameId, input.InstanceId, ct)
            .ConfigureAwait(false);
        return Reply(result);
    }

    private async Task<SandboxHostCallOutcome> ExternalPlayBeginAsync(
        string arguments,
        CancellationToken ct)
    {
        var watch = ReadArguments<ExternalPlayWatch>(arguments);
        if (watch.Start is null || watch.Evidence is null)
            throw Refuse("host.invalid-request", "External play watch is missing its start or evidence.");
        EnsureOwnedGame(watch.Start.GameId);
        EnsureProcessQueryBounds(watch.Evidence);
        if (watch.Start.GameName is { Length: > 256 } || GuestJson.HasControl(watch.Start.GameName ?? string.Empty))
            throw Refuse("host.invalid-request", "External play game name is invalid.");
        if (watch.GracePeriod is { } grace
            && (grace < TimeSpan.Zero || grace > TimeSpan.FromDays(1)))
        {
            throw Refuse("host.invalid-request", "External play grace period is out of range.");
        }

        // Host-generated identity and start time: a guest can never reopen or backdate a
        // session that belongs to another launch.
        var safeWatch = watch with
        {
            Start = watch.Start with
            {
                SessionId = null,
                ProcessId = null,
                ProcessStartedAt = null,
                StartedAt = null,
                Source = PlaySessionSources.External,
                Tracking = PlayTrackingModes.External,
                NativeRichPresence = false,
            },
        };
        var sessions = RequireService<IExternalPlaySessions>();
        var session = await sessions.BeginAsync(safeWatch, ct).ConfigureAwait(false);
        lock (_playSessionGate)
            _ownedPlaySessions.Add(session.SessionId);
        return Reply(session);
    }

    private async Task<SandboxHostCallOutcome> ExternalPlayStopAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<SessionIdInput>(arguments);
        if (string.IsNullOrWhiteSpace(input.SessionId) || input.SessionId.Length > 256)
            throw Refuse("host.invalid-request", "Session id is invalid.");
        lock (_playSessionGate)
        {
            if (!_ownedPlaySessions.Contains(input.SessionId))
            {
                throw Refuse(
                    "host.grant-denied",
                    "The external play session does not belong to this guest.");
            }
        }

        var sessions = RequireService<IExternalPlaySessions>();
        var stopped = await sessions.StopAsync(input.SessionId, ct).ConfigureAwait(false);
        lock (_playSessionGate)
            _ownedPlaySessions.Remove(input.SessionId);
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
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        if (consent is null || !consent.TryConsumeProcessSession())
        {
            throw Refuse(
                "host.grant-denied",
                "Guest modules cannot start host processes without host process consent.");
        }

        var spec = ReadStrictArguments<ProcessSessionSpec>(arguments);
        var validated = ValidateProcessSessionSpec(spec);
        var prepared = ApplyToolCredentialBindings(validated);
        var confined = ConfineProcessSession(prepared);
        var sessions = RequireService<IProcessSessions>();
        var session = await sessions.StartAsync(confined, ct).ConfigureAwait(false);
        if (session is null
            || string.IsNullOrWhiteSpace(session.Id)
            || session.Id.Length > 128
            || GuestJson.HasControl(session.Id))
        {
            throw Refuse(
                "host.invalid-request",
                "The host process session returned an invalid identity.");
        }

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
        if (GuestPluginExportValidation.ValidateProcessSessionSpec(spec) is { } structuralError)
            throw Refuse("host.invalid-request", structuralError);
        if (!Path.IsPathFullyQualified(spec.Executable))
            throw Refuse("host.invalid-request", "Process executable must be a safe absolute path.");

        var executable = ResolveSafePath(spec.Executable);
        if (!IsUnderGrantedProcessExecutableRoot(executable))
        {
            throw Refuse(
                "host.grant-denied",
                "Process executable must be inside a granted game or runtime root, or a granted writable state/cache root.");
        }

        var workingDirectory = string.IsNullOrWhiteSpace(spec.WorkingDirectory)
            ? Path.GetDirectoryName(executable) ?? string.Empty
            : spec.WorkingDirectory;
        if (workingDirectory.Length == 0
            || !Path.IsPathFullyQualified(workingDirectory))
        {
            throw Refuse("host.invalid-request", "Process working directory is invalid.");
        }

        workingDirectory = ResolveSafePath(workingDirectory);
        if (!IsUnderGrantedProcessWorkingRoot(workingDirectory))
        {
            throw Refuse(
                "host.grant-denied",
                "Process working directory must be inside a granted read, write or state/cache root.");
        }

        var arguments = spec.Arguments ?? [];
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in spec.Environment ?? new Dictionary<string, string>())
        {
            if (IsDangerousProcessEnvironment(key))
                throw Refuse("host.grant-denied", "Process environment contains a refused variable.");
            environment[key] = value;
        }

        var censor = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in spec.Censor ?? new Dictionary<string, string>())
            censor[key] = value;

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

    private IReadOnlyList<LaunchSecretMaterial> LaunchCredentialMaterials()
    {
        List<LaunchSecretMaterial>? materials = null;
        foreach (var grant in _grants.Credentials)
        {
            if (!string.Equals(grant.Usage, "launch", StringComparison.Ordinal))
                continue;
            var binding = FindCredentialBinding("launch", grant.Name);
            if (binding is null
                || string.IsNullOrEmpty(binding.Value)
                || !string.Equals(binding.Placeholder, grant.Placeholder, StringComparison.Ordinal)
                || !SandboxCredentialGrant.IsValidPlaceholder(binding.Placeholder))
            {
                if (grant.Optional)
                    continue;
                throw Refuse(
                    "host.grant-denied",
                    $"Launch credential grant '{BoundToken(grant.Name)}' is unavailable.");
            }
            materials ??= [];
            materials.Add(new LaunchSecretMaterial(
                HostCredentialProvider,
                _credentialVault,
                GuestLaunchCredentialBindings.ReferenceFor(binding),
                binding.Placeholder!));
        }
        return materials ?? [];
    }

    private IReadOnlyList<LaunchSecretMaterial> MergeLaunchMaterials(
        IReadOnlyList<LaunchSecretMaterial> hostMaterials,
        IReadOnlyList<LaunchSecretMaterial> accountMaterials)
    {
        if (hostMaterials.Count == 0)
            return accountMaterials;
        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<LaunchSecretMaterial>(
            hostMaterials.Count + accountMaterials.Count);
        foreach (var material in hostMaterials)
        {
            if (!placeholders.Add(material.Placeholder))
            {
                throw Refuse(
                    "host.invalid-request",
                    "Launch credential placeholders must be distinct.");
            }
            merged.Add(material);
        }
        foreach (var material in accountMaterials)
        {
            if (!placeholders.Add(material.Placeholder))
            {
                throw Refuse(
                    "host.invalid-request",
                    "Launch credential placeholders conflict with account material placeholders.");
            }
            merged.Add(material);
        }
        return merged;
    }

    private ProcessSessionSpec ApplyToolCredentialBindings(ProcessSessionSpec validated)
    {
        List<SandboxCredentialGrant>? toolGrants = null;
        foreach (var grant in _grants.Credentials)
        {
            if (!string.Equals(grant.Usage, "tool", StringComparison.Ordinal))
                continue;
            toolGrants ??= [];
            toolGrants.Add(grant);
        }
        if (toolGrants is null)
            return validated;

        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        var replacements = new List<KeyValuePair<string, string>>();
        var unresolved = new List<string>();
        foreach (var grant in toolGrants)
        {
            var binding = FindCredentialBinding("tool", grant.Name);
            var available = binding is not null
                && !string.IsNullOrEmpty(binding.Value)
                && string.Equals(binding.Placeholder, grant.Placeholder, StringComparison.Ordinal)
                && SandboxCredentialGrant.IsValidPlaceholder(binding.Placeholder);
            if (!available)
            {
                if (!grant.Optional)
                {
                    throw Refuse(
                        "host.grant-denied",
                        $"Tool credential grant '{BoundToken(grant.Name)}' is unavailable.");
                }
                if (!string.IsNullOrEmpty(grant.Placeholder)
                    && !placeholders.Add(grant.Placeholder!))
                {
                    throw Refuse(
                        "host.invalid-request",
                        "Tool credential placeholders must be distinct.");
                }
                if (!string.IsNullOrEmpty(grant.Placeholder))
                    unresolved.Add(grant.Placeholder!);
                continue;
            }
            if (!placeholders.Add(grant.Placeholder!))
            {
                throw Refuse(
                    "host.invalid-request",
                    "Tool credential placeholders must be distinct.");
            }
            replacements.Add(new KeyValuePair<string, string>(
                grant.Placeholder!,
                binding!.Value!));
        }

        if (replacements.Count == 0 && unresolved.Count == 0)
            return validated;

        foreach (var placeholder in unresolved)
        {
            if (ContainsPlaceholder(validated.Arguments, placeholder)
                || validated.Environment.Values.Any(value =>
                    value.Contains(placeholder, StringComparison.Ordinal)))
            {
                throw Refuse(
                    "host.grant-denied",
                    "A tool credential placeholder has no host secret.");
            }
        }

        if (replacements.Count == 0)
            return validated;

        var ordered = replacements
            .OrderByDescending(pair => pair.Key.Length)
            .ToArray();
        var arguments = new List<string>(validated.Arguments.Count);
        foreach (var argument in validated.Arguments)
            arguments.Add(ReplacePlaceholders(argument, ordered));
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in validated.Environment)
            environment[key] = ReplacePlaceholders(value, ordered);
        var censor = new Dictionary<string, string>(validated.Censor, StringComparer.Ordinal);
        foreach (var (_, value) in ordered)
            censor[value] = "[secret]";
        var substituted = new ProcessSessionSpec(
            validated.Executable,
            arguments,
            validated.WorkingDirectory,
            environment)
        {
            Censor = censor,
            ScrubSensitiveEnvironment = validated.ScrubSensitiveEnvironment,
        };
        return ValidateProcessSessionSpec(substituted);
    }

    private GuestLaunchCredentialBinding? FindCredentialBinding(string usage, string? name)
    {
        if (name is null)
            return null;
        foreach (var binding in _launchCredentials)
        {
            if (string.Equals(binding.Usage, usage, StringComparison.Ordinal)
                && string.Equals(binding.Name, name, StringComparison.Ordinal))
            {
                return binding;
            }
        }
        return null;
    }

    private static bool ContainsPlaceholder(
        IReadOnlyList<string> values,
        string placeholder)
    {
        foreach (var value in values)
        {
            if (value.Contains(placeholder, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string ReplacePlaceholders(
        string template,
        IReadOnlyList<KeyValuePair<string, string>> replacements)
    {
        if (replacements.Count == 0)
            return template;
        var result = new StringBuilder(template.Length);
        for (var offset = 0; offset < template.Length;)
        {
            var replaced = false;
            foreach (var (placeholder, value) in replacements)
            {
                if (placeholder.Length == 0
                    || !template.AsSpan(offset).StartsWith(
                        placeholder,
                        StringComparison.Ordinal))
                {
                    continue;
                }
                result.Append(value);
                offset += placeholder.Length;
                replaced = true;
                break;
            }
            if (!replaced)
                result.Append(template[offset++]);
        }
        return result.ToString();
    }

    private static string ResolveSafePath(string path)
    {
        if (!GuestSandboxRules.TryResolveNoSymlink(path, out var full))
        {
            throw new HostCallRefusal(
                "host.grant-denied",
                "Host path contains a symbolic link or is not an absolute safe path.");
        }
        return full;
    }

    private static bool IsDangerousProcessEnvironment(string key) =>
        GuestPluginExportValidation.IsDangerousProcessEnvironment(key);

    private static void EnsureProcessQueryBounds(ProcessQuerySpec query)
    {
        if (query.Names is null || query.Names.Count > 128)
            throw Refuse("host.invalid-request", "Process query names are missing or too many.");
        foreach (var name in query.Names)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || GuestJson.HasControl(name))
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
                if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || GuestJson.HasControl(name))
                    throw Refuse("host.invalid-request", "Process query contains an invalid process name.");
            }

            foreach (var argument in match.Arguments)
            {
                if (argument is null || argument.Length > 4096 || GuestJson.HasControl(argument))
                    throw Refuse("host.invalid-request", "Process query contains an invalid argument.");
            }
        }
    }

    private async Task<SandboxHostCallOutcome> InspectJavaHomeAsync(
        string arguments,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var input = ReadArguments<JavaHomeInspectInput>(arguments);
        if (input.MinimumMajor is <= 0 or > 1000)
            throw Refuse("host.invalid-request", "Java minimum major is out of range.");
        var probe = RequireService<IJavaRuntimeProbe>();
        try
        {
            var info = await GuestJavaHomeInspection.InspectAsync(
                    input.Home ?? string.Empty,
                    input.MinimumMajor,
                    ResolvedReadRoots(),
                    ResolvedWritableRoots(),
                    probe,
                    consent,
                    ct)
                .ConfigureAwait(false);
            return OptionalReply(info);
        }
        catch (GuestHostRefusal refusal)
        {
            throw Refuse(refusal.Code, refusal.Message);
        }
    }

    private async Task<SandboxHostCallOutcome> ImportStageDirectoryAsync(
        string arguments,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var input = ReadStrictArguments<ImportStagingInput>(arguments);
        try
        {
            var staged = await GuestImportStaging.StageDirectoryAsync(
                    input.SourcePath ?? string.Empty,
                    input.DestinationRoot ?? string.Empty,
                    ResolvedReadRoots(),
                    ResolvedWritableRoots(),
                    consent,
                    ct)
                .ConfigureAwait(false);
            return Reply(staged);
        }
        catch (GuestHostRefusal refusal)
        {
            throw Refuse(refusal.Code, refusal.Message);
        }
    }

    private async Task<SandboxHostCallOutcome> SelectedFileStageInputAsync(
        string arguments,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var input = ReadStrictArguments<SelectedFileStageInput>(arguments);
        try
        {
            var staged = await GuestSelectedFileAccess.StageInputAsync(
                    input.SourcePath ?? string.Empty,
                    input.DestinationRoot ?? string.Empty,
                    ResolvedReadRoots(),
                    ResolvedWritableRoots(),
                    consent,
                    ct)
                .ConfigureAwait(false);
            return Reply(staged);
        }
        catch (GuestHostRefusal refusal)
        {
            throw Refuse(refusal.Code, refusal.Message);
        }
    }

    private async Task<SandboxHostCallOutcome> SelectedFileExportOutputAsync(
        string arguments,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var input = ReadStrictArguments<SelectedFileExportInput>(arguments);
        try
        {
            var exported = await GuestSelectedFileAccess.ExportOutputAsync(
                    input.SourcePath ?? string.Empty,
                    input.DestinationPath ?? string.Empty,
                    input.Replace,
                    ResolvedWritableRoots(),
                    consent,
                    ct)
                .ConfigureAwait(false);
            return Reply(exported);
        }
        catch (GuestHostRefusal refusal)
        {
            throw Refuse(refusal.Code, refusal.Message);
        }
    }

    private IReadOnlyList<string> ResolvedReadRoots()
    {
        var roots = new List<string>();
        foreach (var (name, root) in _resolvedRoots)
        {
            if (IsReadRootGrant(name) && !string.IsNullOrWhiteSpace(root))
                roots.Add(root);
        }
        foreach (var (name, paths) in _resolvedAdditionalRoots)
        {
            if (!IsReadRootGrant(name) || paths is null)
                continue;
            foreach (var root in paths)
            {
                if (!string.IsNullOrWhiteSpace(root))
                    roots.Add(root);
            }
        }
        return roots;
    }

    private bool IsReadRootGrant(string name) =>
        FindRootGrant(name) is { } grant
        && string.Equals(grant.Access, "read", StringComparison.Ordinal);

    private SandboxRootGrant? FindRootGrant(string name)
    {
        foreach (var grant in _grants.Roots)
        {
            if (string.Equals(grant.Name, name, StringComparison.Ordinal))
                return grant;
        }
        return null;
    }

    [Flags]
    private enum ResolvedRootMatch
    {
        None = 0,
        Read = 1,
        Write = 2,
        ProcessRole = 4,
        ExcludeGrantRoot = 8,
    }

    private IReadOnlyList<string> ResolvedWritableRoots()
    {
        var roots = new List<string>();
        foreach (var root in _resolvedWritableRoots.Values.Concat(_extraWritableRoots))
        {
            if (!string.IsNullOrWhiteSpace(root) && !roots.Contains(root, StringComparer.Ordinal))
                roots.Add(root);
        }
        return roots;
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
        if (!GuestSandboxRules.TryResolveNoSymlink(path, out var full))
            return false;
        if (!directory && !File.Exists(full))
            return false;
        if (directory && !Directory.Exists(full))
            return false;

        return IsUnderResolvedGrantRoot(full, ResolvedRootMatch.Read, allowedRoles);
    }

    private bool IsUnderGrantedProcessExecutableRoot(string path)
    {
        if (!GuestSandboxRules.TryResolveNoSymlink(path, out var full) || !File.Exists(full))
            return false;
        return IsUnderResolvedGrantRoot(
                full,
                ResolvedRootMatch.Read | ResolvedRootMatch.Write | ResolvedRootMatch.ProcessRole)
            || IsUnderResolvedWritableRoot(full);
    }

    private bool IsUnderGrantedProcessWorkingRoot(string path)
    {
        if (!GuestSandboxRules.TryResolveNoSymlink(path, out var full) || !Directory.Exists(full))
            return false;
        return IsUnderResolvedGrantRoot(full, ResolvedRootMatch.Read | ResolvedRootMatch.Write)
            || IsUnderResolvedWritableRoot(full);
    }

    private bool IsUnderResolvedGrantRoot(
        string full,
        ResolvedRootMatch match,
        IReadOnlyCollection<string>? allowedRoles = null)
    {
        foreach (var (name, root) in _resolvedRoots)
        {
            var grant = FindRootGrant(name);
            if (MatchesResolvedRootGrant(grant, match, allowedRoles)
                && IsUnderResolvedRoot(root, full, match))
            {
                return true;
            }
        }
        foreach (var (name, paths) in _resolvedAdditionalRoots)
        {
            var grant = FindRootGrant(name);
            if (!MatchesResolvedRootGrant(grant, match, allowedRoles) || paths is null)
                continue;
            foreach (var root in paths)
            {
                if (IsUnderResolvedRoot(root, full, match))
                    return true;
            }
        }
        return false;
    }

    private static bool MatchesResolvedRootGrant(
        SandboxRootGrant? grant,
        ResolvedRootMatch match,
        IReadOnlyCollection<string>? allowedRoles)
    {
        if (grant is null)
            return false;
        if ((match & ResolvedRootMatch.ProcessRole) != 0
            && grant.Role is not ("game" or "runtime"))
        {
            return false;
        }
        if (allowedRoles is not null && !allowedRoles.Contains(grant.Role))
            return false;
        return ((match & ResolvedRootMatch.Read) != 0
                && string.Equals(grant.Access, "read", StringComparison.Ordinal))
            || ((match & ResolvedRootMatch.Write) != 0
                && string.Equals(grant.Access, "write", StringComparison.Ordinal));
    }

    private static bool IsUnderResolvedRoot(
        string? root,
        string full,
        ResolvedRootMatch match)
    {
        if (string.IsNullOrWhiteSpace(root)
            || !GuestSandboxRules.TryResolveNoSymlink(root, out var fullRoot)
            || !Directory.Exists(fullRoot))
        {
            return false;
        }
        if ((match & ResolvedRootMatch.ExcludeGrantRoot) != 0
            && string.Equals(fullRoot, full, StringComparison.Ordinal))
        {
            return false;
        }
        return GuestSandboxRules.IsContainedUnder(fullRoot, full);
    }

    private bool IsUnderResolvedWritableRoot(string full)
    {
        foreach (var root in _resolvedWritableRoots.Values.Concat(_extraWritableRoots))
        {
            if (!GuestSandboxRules.TryResolveNoSymlink(root, out var fullRoot)
                || !Directory.Exists(fullRoot))
            {
                continue;
            }
            if (GuestSandboxRules.IsContainedUnder(fullRoot, full))
                return true;
        }
        return false;
    }

    private async Task<SandboxHostCallOutcome> PlayStatsCurrentAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<OptionalGameInput>(arguments);
        ValidateOptionalEntityId(input.GameId, "gameId");
        if (input.GameId is not null)
            EnsureOwnedGame(input.GameId);
        var stats = RequireService<IPlayStats>();
        var current = await stats.CurrentAsync(input.GameId, ct).ConfigureAwait(false);
        if (input.GameId is null && current is not null && !OwnsGame(current.GameId))
            current = null;
        return OptionalReply(current);
    }

    private async Task<SandboxHostCallOutcome> PlayStatsRunningAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var stats = RequireService<IPlayStats>();
        var running = await stats.RunningAsync(ct).ConfigureAwait(false);
        return Reply(running.Where(session => OwnsGame(session.GameId)).ToArray());
    }

    private async Task<SandboxHostCallOutcome> PlayStatsRunningForAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<RunningForInput>(arguments);
        EnsureOwnedGame(input.GameId);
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
        var session = await stats.GetSessionAsync(input.SessionId, ct).ConfigureAwait(false);
        return OptionalReply(session is not null && OwnsGame(session.GameId) ? session : null);
    }

    private async Task<SandboxHostCallOutcome> PlayStatsSessionsAsync(
        string arguments,
        CancellationToken ct)
    {
        var query = ReadArguments<PlaySessionQuery>(arguments);
        if (!string.IsNullOrWhiteSpace(query.GameId))
            EnsureOwnedGame(query.GameId);
        if (query.Limit is <= 0 or > 1000)
            throw Refuse("host.invalid-request", "Play-session query limit is out of range.");
        var stats = RequireService<IPlayStats>();
        var limit = query.Limit;
        var result = await stats.SessionsAsync(
                query with { GameId = null, Limit = 1000 },
                ct)
            .ConfigureAwait(false);
        var filtered = result.Sessions
            .Where(session => OwnsGame(session.GameId))
            .Take(limit)
            .ToArray();
        return Reply(new PlaySessionList(filtered));
    }

    private async Task<SandboxHostCallOutcome> PlayStatsGameAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<GameIdInput>(arguments);
        EnsureOwnedGame(input.GameId);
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
        var games = await stats.ListGamesAsync(ct).ConfigureAwait(false);
        return Reply(games.Where(game => OwnsGame(game.GameId)).ToArray());
    }

    private async Task<SandboxHostCallOutcome> PlayStatsSummaryAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var stats = RequireService<IPlayStats>();
        var summary = await stats.SummaryAsync(ct).ConfigureAwait(false);
        var games = summary.Games.Where(game => OwnsGame(game.GameId)).ToArray();
        var running = summary.Running.Where(session => OwnsGame(session.GameId)).ToArray();
        return Reply(summary with
        {
            TotalSeconds = games.Sum(game => game.TotalSeconds),
            TodaySeconds = 0,
            WeekSeconds = 0,
            MonthSeconds = 0,
            GameCount = games.Length,
            SessionCount = games.Sum(game => game.SessionCount),
            Games = games,
            Running = running,
        });
    }

    private async Task<SandboxHostCallOutcome> SettingsListAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var settings = RequireService<ISettingsService>();
        var list = await settings.ListAsync(ct).ConfigureAwait(false);
        var allowed = list.Settings
            .Where(setting => string.Equals(
                setting.Key,
                ProductSettingKeys.TrustMode,
                StringComparison.Ordinal))
            .ToArray();
        return Reply(new LauncherSettingsList(allowed));
    }

    private async Task<SandboxHostCallOutcome> SettingsGetAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<SettingsKeyInput>(arguments);
        RequireText(input.Key, "key", 128);
        if (!string.Equals(input.Key, ProductSettingKeys.TrustMode, StringComparison.Ordinal))
            throw Refuse("host.grant-denied", "The guest may read only the public trust-mode setting.");
        var settings = RequireService<ISettingsService>();
        return Reply(await settings.GetAsync(input.Key, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> LaunchOutputLatestAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<RunningForInput>(arguments);
        EnsureOwnedGame(input.GameId);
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
        var allowed = await AllowedAccountIdsAsync(ct).ConfigureAwait(false);
        if (!allowed.Contains(input.AccountId))
            return OptionalReply<Account>(null);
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
        var resolved = await directory.ResolveAsync(input.Reference, ct).ConfigureAwait(false);
        var allowed = await AllowedAccountIdsAsync(ct).ConfigureAwait(false);
        return OptionalReply(resolved is not null && allowed.Contains(resolved.Id) ? resolved : null);
    }

    private async Task<SandboxHostCallOutcome> AccountListAsync(
        string arguments,
        CancellationToken ct)
    {
        _ = ReadArguments<EmptyInput>(arguments);
        var directory = RequireService<IAccountDirectory>();
        var allowed = await AllowedAccountIdsAsync(ct).ConfigureAwait(false);
        var accounts = await directory.ListAsync(ct).ConfigureAwait(false);
        return Reply(accounts.Where(account => allowed.Contains(account.Id)).ToArray());
    }

    private async Task<SandboxHostCallOutcome> AccountSelectedAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<ConsumerInput>(arguments);
        var consumerId = input.ConsumerId ?? string.Empty;
        RequireText(consumerId, "consumerId", 256);
        if (!AllowedAccountConsumers().Contains(consumerId))
            return OptionalReply<Account>(null);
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
        if (!AllowedAccountConsumers().Contains(consumerId))
            return OptionalReply<AccountBinding>(null);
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
        var consumers = AllowedAccountConsumers();
        var bindings = await directory.ListBindingsAsync(ct).ConfigureAwait(false);
        return Reply(bindings.Where(binding => consumers.Contains(binding.ConsumerId)).ToArray());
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

    private async Task<SandboxHostCallOutcome> AccountSessionSelectedAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<AccountSessionSelectionInput>(arguments);
        RequireText(input.Capability, "capability", 128);
        string? preferred = null;
        if (!string.IsNullOrWhiteSpace(input.PreferredConsumerId))
        {
            RequireText(input.PreferredConsumerId, "preferredConsumerId", 256);
            if (!AllowedAccountConsumers().Contains(input.PreferredConsumerId))
            {
                throw Refuse(
                    "host.grant-denied",
                    "The preferred account consumer is not owned by this guest module.");
            }
            preferred = input.PreferredConsumerId;
        }

        var broker = RequireService<IAccountSessionBroker>();
        var account = await broker
            .GetSelectedForCapabilityAsync(input.Capability, preferred, ct)
            .ConfigureAwait(false);
        if (account is not null && !string.IsNullOrWhiteSpace(account.Id))
        {
            lock (_accountSelectionGate)
                _capabilitySelectedAccounts.Add(account.Id);
        }
        return OptionalReply(account);
    }

    private Task<Account> RequireAuthorizedAccountAsync(
        Account? supplied,
        CancellationToken ct)
    {
        if (supplied is null)
            throw Refuse("host.invalid-request", "Account identity is invalid.");
        return RequireAuthorizedAccountByIdAsync(supplied.Id, ct);
    }

    private async Task<Account> RequireAuthorizedAccountByIdAsync(
        string? accountId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accountId)
            || accountId.Length > 512
            || GuestJson.HasControl(accountId))
        {
            throw Refuse("host.invalid-request", "Account identity is invalid.");
        }

        var directory = RequireService<IAccountDirectory>();
        var account = await directory.GetAsync(accountId, ct).ConfigureAwait(false);
        if (account is null)
            throw Refuse("host.grant-denied", "The account is not available to this guest.");
        var allowed = await AllowedAccountIdsAsync(ct).ConfigureAwait(false);
        if (!allowed.Contains(account.Id))
        {
            lock (_accountSelectionGate)
            {
                if (!_capabilitySelectedAccounts.Contains(account.Id))
                {
                    throw Refuse(
                        "host.grant-denied",
                        "The account is not selected for this guest or its capabilities.");
                }
            }
        }

        return account;
    }

    private AccountSessionFileProjection RequireSessionFileProjection()
    {
        lock (_sessionFileGate)
        {
            if (_sessionFileProjection is not null)
                return _sessionFileProjection;
            var broker = RequireService<IAccountSessionBroker>();
            var moduleKey = Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes(_moduleId)));
            var directory = Path.GetFullPath(Path.Combine(
                Path.GetTempPath(),
                "rl-guest-sessions",
                moduleKey[..24]));
            foreach (var root in ResolvedReadRoots().Concat(ResolvedWritableRoots()))
            {
                if (IsLexicallyUnder(root, directory) || IsLexicallyUnder(directory, root))
                {
                    throw Refuse(
                        "host.grant-denied",
                        "The host session directory overlaps a guest-accessible root.");
                }
            }

            _sessionFileProjection = new AccountSessionFileProjection(broker, directory);
            return _sessionFileProjection;
        }
    }

    private static bool IsLexicallyUnder(string root, string path)
    {
        try
        {
            var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (string.Equals(fullRoot, fullPath, comparison))
                return true;
            var relative = Path.GetRelativePath(fullRoot, fullPath);
            return relative != ".."
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !Path.IsPathRooted(relative);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private async Task<SandboxHostCallOutcome> AccountSessionFileReserveAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadStrictArguments<AccountSessionFileReserveInput>(arguments);
        if (input.Request is null)
            throw Refuse("host.invalid-request", "The session file projection request is missing.");
        try
        {
            AccountSessionFileFormat.ValidateRequest(input.Request);
        }
        catch (ArgumentException exception)
        {
            throw Refuse("host.invalid-request", Bound(exception.Message));
        }

        var account = await RequireAuthorizedAccountAsync(input.Account, ct).ConfigureAwait(false);
        var projection = RequireSessionFileProjection();
        try
        {
            var reservation = await projection
                .ReserveAsync(account, input.Request, ct)
                .ConfigureAwait(false);
            return Reply(reservation);
        }
        catch (AccountProviderException exception)
        {
            throw Refuse("host.operation-failed", Bound(exception.Message));
        }
        catch (ArgumentException exception)
        {
            throw Refuse("host.invalid-request", Bound(exception.Message));
        }
    }

    private async Task<SandboxHostCallOutcome> AccountSessionFileMaterializeAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadStrictArguments<AccountSessionFileMaterializeInput>(arguments);
        if (input.Reservation is null
            || string.IsNullOrWhiteSpace(input.Reservation.Path)
            || input.Reservation.Path.Length > 4096
            || GuestJson.HasControl(input.Reservation.Path)
            || !Path.IsPathFullyQualified(input.Reservation.Path))
        {
            throw Refuse("host.invalid-request", "Session file reservation is invalid.");
        }

        var account = await RequireAuthorizedAccountAsync(input.Account, ct).ConfigureAwait(false);
        var projection = RequireSessionFileProjection();
        try
        {
            var lease = await projection
                .MaterializeAsync(account, input.Reservation, ct)
                .ConfigureAwait(false);
            lock (_sessionFileGate)
            {
                while (_sessionFileLeaseOrder.Count >= MaxHttpContinuations)
                {
                    var oldest = _sessionFileLeaseOrder[0];
                    _sessionFileLeaseOrder.RemoveAt(0);
                    _sessionFileLeaseTimes.Remove(oldest);
                    if (_sessionFileLeases.Remove(oldest, out var evicted))
                        _ = evicted.DisposeAsync();
                }
                _sessionFileLeases[lease.Id] = lease;
                _sessionFileLeaseTimes[lease.Id] = DateTimeOffset.UtcNow;
                _sessionFileLeaseOrder.Add(lease.Id);
            }
            return Reply(new AccountSessionFileMaterializedOutput(lease.Id, lease.Path));
        }
        catch (AccountProviderException exception)
        {
            throw Refuse("host.operation-failed", Bound(exception.Message));
        }
        catch (ArgumentException exception)
        {
            throw Refuse("host.invalid-request", Bound(exception.Message));
        }
    }

    private async Task<SandboxHostCallOutcome> AccountSessionFileDeleteAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<AccountSessionFileLeaseIdInput>(arguments);
        RequireText(input.Id, "id", 128);
        AccountSessionFileLease? lease = null;
        lock (_sessionFileGate)
        {
            if (_sessionFileLeases.Remove(input.Id, out var found))
                lease = found;
            _sessionFileLeaseOrder.Remove(input.Id);
            _sessionFileLeaseTimes.Remove(input.Id);
        }
        if (lease is not null)
            await lease.DisposeAsync().ConfigureAwait(false);
        return ReplyElement(null);
    }

    private async Task<SandboxHostCallOutcome> AccountSessionFileReleaseAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<AccountSessionFileReservationInput>(arguments);
        if (input.Reservation is null
            || string.IsNullOrWhiteSpace(input.Reservation.Path)
            || input.Reservation.Path.Length > 4096
            || GuestJson.HasControl(input.Reservation.Path))
        {
            throw Refuse("host.invalid-request", "Session file reservation is invalid.");
        }

        AccountSessionFileProjection? projection;
        lock (_sessionFileGate)
            projection = _sessionFileProjection;
        if (projection is not null)
            await projection.ReleaseAsync(input.Reservation, ct).ConfigureAwait(false);
        return ReplyElement(null);
    }

    private async Task<SandboxHostCallOutcome> PromptConfirmAsync(
        string arguments,
        CancellationToken ct)
    {
        var prompt = RequirePrompt();
        var input = ReadArguments<PromptConfirmInput>(arguments);
        RequireText(input.Question, "question", 4096);
        var answer = await prompt.ConfirmAsync(
                PromptOriginPrefix() + input.Question,
                defaultValue: false,
                ct)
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
            await prompt.AskAsync(PromptOriginPrefix() + input.Label, null, ct)
                .ConfigureAwait(false));
    }

    private Task<SandboxHostCallOutcome> PromptSecretAsync(
        string arguments,
        CancellationToken ct) =>
        throw Refuse(
            "host.grant-denied",
            "Guest modules cannot collect secrets through the host prompt; secrets stay host-owned.");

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
            || input.Options.Any(option => option is null || option.Length > 4096 || GuestJson.HasControl(option)))
        {
            throw Refuse("host.invalid-request", "Prompt options are invalid.");
        }

        var selected = await prompt.SelectAsync(
                PromptOriginPrefix() + input.Label,
                input.Options,
                ct)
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
            || input.Lines.Any(line => line is null || line.Length > 4096 || GuestJson.HasControl(line)))
        {
            throw Refuse("host.invalid-request", "Prompt lines are invalid.");
        }

        await prompt.ShowAsync(PromptOriginPrefix() + input.Title, input.Lines, ct)
            .ConfigureAwait(false);
        return ReplyElement(null);
    }

    private string PromptOriginPrefix() => $"[Sandboxed module '{_moduleId}'] ";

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

    private bool OwnsGame(string? gameId) =>
        gameId is not null && _ownedGameIds.Contains(gameId);

    private void EnsureOwnedGame(string? gameId)
    {
        RequireText(gameId, "gameId", 256);
        if (!OwnsGame(gameId))
        {
            throw Refuse(
                "host.grant-denied",
                "The game does not belong to this module.");
        }
    }

    private HashSet<string> AllowedAccountConsumers()
    {
        var consumers = new HashSet<string>(StringComparer.Ordinal);
        if (_ownedGameIds.Count == 0)
            return consumers;
        consumers.Add("default");
        foreach (var gameId in _ownedGameIds)
        {
            consumers.Add(gameId);
            if (gameId.StartsWith("eco:", StringComparison.Ordinal))
                consumers.Add(gameId["eco:".Length..]);
        }
        return consumers;
    }

    private async Task<HashSet<string>> AllowedAccountIdsAsync(CancellationToken ct)
    {
        var consumers = AllowedAccountConsumers();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (consumers.Count == 0)
            return ids;
        var directory = RequireService<IAccountDirectory>();
        var bindings = await directory.ListBindingsAsync(ct).ConfigureAwait(false);
        foreach (var binding in bindings ?? [])
        {
            if (binding is not null
                && consumers.Contains(binding.ConsumerId)
                && !string.IsNullOrWhiteSpace(binding.AccountId))
            {
                ids.Add(binding.AccountId);
            }
        }
        foreach (var consumer in consumers)
        {
            var selected = await directory.GetSelectedAsync(consumer, ct).ConfigureAwait(false);
            if (selected is not null && !string.IsNullOrWhiteSpace(selected.Id))
                ids.Add(selected.Id);
        }
        return ids;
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
            if (GuestJson.FindDuplicateProperty(document.RootElement) is not null)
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

    private T ReadStrictArguments<T>(string arguments) where T : class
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
            if (GuestJson.FindDuplicateProperty(document.RootElement) is not null)
                throw Refuse("host.invalid-request", "Host call arguments repeat a property.");

            try
            {
                var value = document.RootElement.Deserialize<T>(GuestJson.StrictOptions);
                return value
                    ?? throw Refuse("host.invalid-request", "Host call arguments are incomplete.");
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                throw Refuse("host.invalid-request", "Host call arguments have an invalid shape.");
            }
        }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record LaunchWorkflowInput(ApplicationLaunchRequest? Request);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountLaunchWorkflowInput(
        ApplicationLaunchRequest? Request,
        AccountLaunchMaterialRequest? Materials);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ReconciliationTargetInput(ReconciliationTarget? Target);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ReconciliationApplyInput(ReconciliationApplyRequest? Request);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ReconciliationStageInput(
        ReconciliationTarget? Target,
        string? ArchivePath,
        IReadOnlyList<Re.Vocab.Core.PlannedStep>? Steps);

    private async Task<SandboxHostCallOutcome> LaunchWorkflowAsync(
        string arguments,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var input = ReadStrictArguments<LaunchWorkflowInput>(arguments);
        var request = input.Request
            ?? throw Refuse("host.invalid-request", "Launch request is missing.");
        ValidateLaunchRequest(request);
        RequireLaunchConsent(request, consent);
        var materials = LaunchCredentialMaterials();
        var workflow = RequireService<ILaunchWorkflow>();
        var result = materials.Count == 0
            ? await workflow.LaunchAsync(request, ct).ConfigureAwait(false)
            : await workflow.LaunchAsync(request, materials, ct).ConfigureAwait(false);
        return Reply(result);
    }

    private async Task<SandboxHostCallOutcome> AccountLaunchWorkflowAsync(
        string arguments,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var input = ReadStrictArguments<AccountLaunchWorkflowInput>(arguments);
        var request = input.Request
            ?? throw Refuse("host.invalid-request", "Launch request is missing.");
        var materials = input.Materials
            ?? throw Refuse("host.invalid-request", "Account material request is missing.");
        ValidateLaunchRequest(request);
        try
        {
            AccountLaunchMaterials.ValidateRequest(materials);
        }
        catch (ArgumentException exception)
        {
            throw Refuse("host.invalid-request", Bound(exception.Message));
        }

        if (!_declaredCapabilities.Contains(materials.Capability))
        {
            throw Refuse(
                "host.grant-denied",
                "The module manifest does not declare the requested account capability.");
        }

        var account = await RequireAuthorizedAccountByIdAsync(materials.AccountId, ct)
            .ConfigureAwait(false);
        var broker = RequireService<IAccountSessionBroker>();
        if (!broker.Supports(account, materials.Capability))
        {
            throw Refuse(
                "host.grant-denied",
                "The account provider does not support the requested capability.");
        }

        RequireLaunchConsent(request, consent);
        var launchMaterials = LaunchCredentialMaterials();
        AccountLaunchMaterialLease? lease = null;
        try
        {
            try
            {
                lease = await AccountLaunchMaterials
                    .AcquireAsync(broker, account, materials, ct)
                    .ConfigureAwait(false);
            }
            catch (AccountProviderException exception)
            {
                throw Refuse(
                    "host.operation-failed",
                    $"Account material acquisition failed ({BoundToken(exception.Code)}).");
            }
            catch (ArgumentException exception)
            {
                throw Refuse("host.invalid-request", Bound(exception.Message));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                throw Refuse("host.operation-failed", "Account material acquisition failed.");
            }

            var mergedMaterials = MergeLaunchMaterials(launchMaterials, lease.Materials);
            var workflow = RequireService<ILaunchWorkflow>();
            ApplicationLaunchResult result;
            try
            {
                result = await workflow.LaunchAsync(request, mergedMaterials, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                throw Refuse("host.operation-failed", "The account-bound launch failed.");
            }
            return Reply(new AccountLaunchResult(result, lease.VisibleValues));
        }
        finally
        {
            if (lease is not null)
                await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void ValidateLaunchRequest(ApplicationLaunchRequest request)
    {
        EnsureLaunchTargetAllowed(request.Target);
        if (request.Executable is { } executable
            && (executable.Length > 4096 || GuestJson.HasControl(executable)))
        {
            throw Refuse("host.invalid-request", "Launch executable is invalid.");
        }
        if (request.Arguments is { } launchArguments)
        {
            if (launchArguments.Count > 256)
                throw Refuse("host.invalid-request", "Launch request carries too many arguments.");
            foreach (var argument in launchArguments)
            {
                if (argument is null
                    || argument.Length > 4096
                    || GuestJson.HasControl(argument))
                {
                    throw Refuse("host.invalid-request", "A launch argument is invalid.");
                }
            }
        }
    }

    private void RequireLaunchConsent(
        ApplicationLaunchRequest request,
        GuestDispatchConsent? consent)
    {
        if (request.AllowLaunch
            && (consent is null || !consent.TryConsumeLaunch()))
        {
            throw Refuse(
                "host.grant-denied",
                "Guest modules cannot start host processes without host process consent; the host command must grant it.");
        }
    }

    private async Task<SandboxHostCallOutcome> ExternalHandoffAsync(
        string arguments,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var request = ReadStrictArguments<ExternalHandoffRequest>(arguments);
        var validated = ValidateExternalHandoffRequest(request);
        if (consent is null || !consent.TryConsumeExternalHandoff())
        {
            throw Refuse(
                "host.grant-denied",
                "Guest modules cannot hand off store apps or external URIs without host process consent; the host command must grant it.");
        }

        var handoff = RequireService<IExternalHandoff>();
        var result = await handoff.HandoffAsync(validated, ct).ConfigureAwait(false);
        return Reply(result);
    }

    private ExternalHandoffRequest ValidateExternalHandoffRequest(ExternalHandoffRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Target)
            || request.Target.Length > 4096
            || GuestJson.HasControl(request.Target))
        {
            throw Refuse("host.invalid-request", "External handoff target is missing or invalid.");
        }
        if (request.Name is not null)
            RequireText(request.Name, "launchable name", 48);
        if (request.Arguments is { } requestArguments)
        {
            if (requestArguments.Count > 256)
            {
                throw Refuse(
                    "host.invalid-request",
                    "External handoff request carries too many arguments.");
            }
            foreach (var argument in requestArguments)
            {
                if (argument is null
                    || argument.Length > 4096
                    || GuestJson.HasControl(argument))
                {
                    throw Refuse("host.invalid-request", "An external handoff argument is invalid.");
                }
            }
        }
        if (request.Scheme is { Length: > 0 } requestedScheme
            && (!IsValidExternalScheme(requestedScheme)
                || !string.Equals(
                    requestedScheme,
                    requestedScheme.ToLowerInvariant(),
                    StringComparison.Ordinal)))
        {
            throw Refuse("host.invalid-request", "External handoff scheme is invalid.");
        }
        if (request.Scheme is { Length: 0 })
            throw Refuse("host.invalid-request", "External handoff scheme is empty.");

        if (LooksLikeExternalUri(request.Target, request.Scheme))
            return ValidateExternalUriHandoff(request);

        return ValidateStoreAppHandoff(request);
    }

    private ExternalHandoffRequest ValidateExternalUriHandoff(ExternalHandoffRequest request)
    {
        if (!Uri.TryCreate(request.Target, UriKind.Absolute, out var uri)
            || !uri.IsAbsoluteUri)
        {
            throw Refuse("host.invalid-request", "External handoff URI is not absolute.");
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        if (!IsValidExternalScheme(scheme) || IsBlockedExternalScheme(scheme))
        {
            throw Refuse("host.invalid-request", "External handoff URI scheme is not supported.");
        }
        if (uri.IsFile
            || uri.IsLoopback
            || IsLocalhostOrIpLiteral(uri)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw Refuse(
                "host.invalid-request",
                "External handoff URI must not target a local or IP address, file, or user info.");
        }
        if (request.Scheme is { Length: > 0 } requestedScheme
            && !string.Equals(requestedScheme, scheme, StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse(
                "host.invalid-request",
                "External handoff URI scheme does not match the requested scheme.");
        }
        if (request.Arguments is { Count: > 0 })
        {
            throw Refuse(
                "host.invalid-request",
                "A URI handoff does not accept arguments.");
        }

        var matched = _grants.Launchables.Any(grant =>
            !string.IsNullOrWhiteSpace(grant.Name)
            && string.Equals(grant.Target, ExternalHandoffTargets.ExternalUri, StringComparison.Ordinal)
            && (request.Name is null
                || string.Equals(grant.Name, request.Name, StringComparison.Ordinal))
            && grant.Schemes is { Count: > 0 }
            && grant.Schemes.All(IsValidExternalScheme)
            && grant.Schemes.Contains(scheme, StringComparer.Ordinal));
        if (!matched)
        {
            throw Refuse(
                "host.grant-denied",
                "The external URI scheme is not declared by this module's launchable grants.");
        }

        return request with { Scheme = scheme };
    }

    // Store clients are not arbitrary process roots. Match the complete host-generated
    // invocation on both preview and start, never a basename or guest-provided prefix.
    internal bool IsStoreCommand(string executable, IReadOnlyList<string> arguments,
        string? workingArea = null, string? name = null)
    {
        if (!Path.IsPathFullyQualified(executable)
            || !GuestSandboxRules.TryResolveNoSymlink(executable, out var full)
            || full != executable || !File.Exists(full) || IsUnderResolvedWritableRoot(full))
            return false;
        var stores = _services.Find<StoreIntegrationRegistry>();
        foreach (var grant in _grants.Launchables)
        {
            if (grant.Target != ExternalHandoffTargets.StoreApp || grant.AppId is not { } id
                || name is not null && grant.Name != name
                || stores?.Find(grant.Store) is not { } store
                || store.FindApp(id) is not { Installed: true, InstallDirectory: { } directory } app
                || app.Kind != grant.Store || app.Id != id
                || workingArea is not null && workingArea != directory)
                continue;
            var command = store.BuildLaunchCommand(new StoreLaunchRequest(id, grant.Arguments));
            if (command.Program == full && command.Arguments.SequenceEqual(arguments, StringComparer.Ordinal))
                return true;
        }
        return false;
    }

    private ExternalHandoffRequest ValidateStoreAppHandoff(ExternalHandoffRequest request)
    {
        if (request.Scheme is not null)
            throw Refuse("host.invalid-request", "A store-app handoff does not accept a URI scheme.");

        var matched = false;
        var normalizedTarget = request.Target;
        if (Path.IsPathFullyQualified(request.Target))
        {
            if (HasDotPathSegment(request.Target)
                || !GuestSandboxRules.TryResolveNoSymlink(request.Target, out var full)
                || !File.Exists(full))
            {
                throw Refuse("host.invalid-request", "Store-app handoff executable path is invalid.");
            }
            if (IsUnderResolvedWritableRoot(full))
            {
                throw Refuse(
                    "host.grant-denied",
                    "Store-app handoff executable may not live in a guest-writable root.");
            }
            if (IsStoreCommand(full, request.Arguments ?? [], name: request.Name))
                return request;
            if (!IsUnderGrantedReadRoot(full))
            {
                throw Refuse(
                    "host.grant-denied",
                    "Store-app handoff executable must be inside a declared read-only root grant.");
            }

            normalizedTarget = full;
            matched = _grants.Launchables.Any(grant =>
                !string.IsNullOrWhiteSpace(grant.Name)
                && string.Equals(grant.Target, ExternalHandoffTargets.StoreApp, StringComparison.Ordinal)
                && (grant.Schemes is null || grant.Schemes.Count == 0)
                && (request.Name is null
                    || string.Equals(grant.Name, request.Name, StringComparison.Ordinal)));
        }
        else
        {
            // A bare executable name is only a declared launchable token; the host service may
            // resolve it exclusively through a host-owned allowlist and never searches PATH.
            if (!IsSimpleExternalToken(request.Target))
            {
                throw Refuse(
                    "host.invalid-request",
                    "Store-app handoff target must be an absolute executable path or declared name.");
            }
            if (request.Name is not null
                && !string.Equals(request.Name, request.Target, StringComparison.Ordinal))
            {
                throw Refuse(
                    "host.grant-denied",
                    "Store-app handoff name does not match its declared launchable grant.");
            }
            matched = _grants.Launchables.Any(grant =>
                !string.IsNullOrWhiteSpace(grant.Name)
                && string.Equals(grant.Name, request.Target, StringComparison.Ordinal)
                && string.Equals(grant.Target, ExternalHandoffTargets.StoreApp, StringComparison.Ordinal)
                && (grant.Schemes is null || grant.Schemes.Count == 0));
        }

        if (!matched)
        {
            throw Refuse(
                "host.grant-denied",
                "The store-app handoff target is not declared by this module's launchable grants.");
        }

        return request with { Target = normalizedTarget };
    }

    private static bool LooksLikeExternalUri(string target, string? scheme)
    {
        if (scheme is { Length: > 0 })
            return true;
        if (Path.IsPathFullyQualified(target) || target.StartsWith('/') || target.StartsWith('\\'))
            return false;
        if (target.Length >= 3
            && char.IsAsciiLetter(target[0])
            && target[1] == ':'
            && (target[2] == '/' || target[2] == '\\'))
        {
            return false;
        }
        return target.Contains("://", StringComparison.Ordinal)
            || (target.Length >= 2 && char.IsAsciiLetter(target[0]) && target[1] == ':');
    }

    private static bool IsLocalhostOrIpLiteral(Uri uri)
    {
        var host = uri.Host;
        if (string.IsNullOrEmpty(host))
            return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var candidate = host.StartsWith('[') && host.EndsWith(']')
            ? host[1..^1]
            : host;
        return System.Net.IPAddress.TryParse(candidate, out _);
    }

    private static bool IsBlockedExternalScheme(string scheme) =>
        scheme is "file" or "http" or "https" or "javascript" or "data" or "smb" or "ftp"
            or "ws" or "wss" or "mailto";

    private static bool IsValidExternalScheme(string scheme)
    {
        if (scheme.Length is < 1 or > 32)
            return false;
        if (scheme[0] is < 'a' or > 'z')
            return false;
        foreach (var character in scheme)
        {
            if (!((character is >= 'a' and <= 'z')
                || (character is >= '0' and <= '9')
                || character is '+' or '.' or '-'))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsSimpleExternalToken(string value)
    {
        if (value.Length is < 1 or > 48)
            return false;
        if (value[0] is < 'a' or > 'z')
            return false;
        foreach (var character in value)
        {
            if (!((character is >= 'a' and <= 'z')
                || (character is >= '0' and <= '9')
                || character == '-'))
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasDotPathSegment(string path)
    {
        foreach (var segment in path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
                return true;
        }
        return false;
    }

    private async Task<SandboxHostCallOutcome> ReconciliationPlanAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<ReconciliationTargetInput>(arguments);
        var target = input.Target
            ?? throw Refuse("host.invalid-request", "Reconciliation target is missing.");
        EnsureReconciliationTargetAllowed(target);
        var workflow = RequireService<IReconciliationWorkflow>();
        return Reply(await workflow.PlanAsync(target, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> ReconciliationApplyAsync(
        string arguments,
        bool repair,
        CancellationToken ct)
    {
        var input = ReadArguments<ReconciliationApplyInput>(arguments);
        var request = input.Request
            ?? throw Refuse("host.invalid-request", "Reconciliation request is missing.");
        EnsureReconciliationTargetAllowed(request.Target);
        if (request.ApprovedIrreversibleStages is null)
            throw Refuse("host.invalid-request", "Reconciliation approved stages are missing.");
        if (request.Sources is null || request.Sources.Prefixes is null)
            throw Refuse("host.invalid-request", "Reconciliation source consent is missing.");
        var workflow = RequireService<IReconciliationWorkflow>();
        var result = repair
            ? await workflow.RepairAsync(request, ct).ConfigureAwait(false)
            : await workflow.InstallAsync(request, ct).ConfigureAwait(false);
        return Reply(result);
    }

    private async Task<SandboxHostCallOutcome> ReconciliationStageOverridesAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<ReconciliationStageInput>(arguments);
        var target = input.Target
            ?? throw Refuse("host.invalid-request", "Reconciliation target is missing.");
        EnsureReconciliationTargetAllowed(target);
        if (string.IsNullOrWhiteSpace(input.ArchivePath)
            || input.ArchivePath.Length > 4096
            || GuestJson.HasControl(input.ArchivePath)
            || !Path.IsPathFullyQualified(input.ArchivePath))
        {
            throw Refuse("host.invalid-request", "Reconciliation archive path is invalid.");
        }
        var archivePath = ResolveSafePath(input.ArchivePath!);
        if (!File.Exists(archivePath) || !IsUnderGrantedReadOrWriteRoot(archivePath))
        {
            throw Refuse(
                "host.grant-denied",
                "Reconciliation archive must be inside a granted root.");
        }
        if (input.Steps is null || input.Steps.Count > 64)
            throw Refuse("host.invalid-request", "Reconciliation steps are missing or exceed the bound.");
        EnsureReconciliationStepsAllowed(input.Steps);
        var workflow = RequireService<IReconciliationWorkflow>();
        var result = await workflow.StageOverridesAsync(target, archivePath, input.Steps, ct)
            .ConfigureAwait(false);
        return Reply(result);
    }

    private async Task<SandboxHostCallOutcome> ReconciliationInspectAsync(
        string arguments,
        CancellationToken ct)
    {
        var input = ReadArguments<ReconciliationTargetInput>(arguments);
        var target = input.Target
            ?? throw Refuse("host.invalid-request", "Reconciliation target is missing.");
        EnsureReconciliationTargetAllowed(target);
        var workflow = RequireService<IReconciliationWorkflow>();
        return Reply(await workflow.InspectAsync(target, ct).ConfigureAwait(false));
    }

    private async Task<SandboxHostCallOutcome> LaunchableProcessStartAsync(
        string? resourceId,
        string arguments,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(resourceId)
            || resourceId.Length > 64
            || GuestJson.HasControl(resourceId)
            || !_processStarters.TryRemove(resourceId, out var starter))
        {
            throw Refuse("host.invalid-request", "Process starter token is invalid or expired.");
        }

        var spec = ReadStrictArguments<ProcessSpec>(arguments);
        if (GuestPluginExportValidation.ValidateProcessSpec(spec) is { } specError)
            throw Refuse("host.invalid-request", specError);
        var outcome = await starter.StartAsync(spec, ct).ConfigureAwait(false);
        return Reply(outcome);
    }

    private void EnsureLaunchTargetAllowed(LaunchTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        EnsureOwnedTarget(target.Subject, target.Kind);
    }

    private void EnsureReconciliationTargetAllowed(ReconciliationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        EnsureOwnedTarget(target.Subject, target.Kind);
    }

    private void EnsureOwnedTarget(string subject, string? kind)
    {
        RequireText(subject, "target subject", 512);
        if (kind is not null)
            RequireText(kind, "target kind", 256);
        if (_ownedGameIds.Count == 0)
        {
            throw Refuse(
                "host.grant-denied",
                "The module declares no game targets it may launch or reconcile.");
        }

        foreach (var gameId in _ownedGameIds)
        {
            if (string.Equals(subject, gameId, StringComparison.Ordinal)
                || subject.StartsWith(gameId + "@", StringComparison.Ordinal)
                || (kind is not null
                    && kind.StartsWith(gameId + "/", StringComparison.Ordinal)))
            {
                return;
            }
        }

        throw Refuse(
            "host.grant-denied",
            "The target does not belong to this module's declared games.");
    }

    private void EnsureReconciliationStepsAllowed(IReadOnlyList<Re.Vocab.Core.PlannedStep> steps)
    {
        var seenStepIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            if (step is null || step.Step is null || step.Expected is null)
                throw Refuse("host.invalid-request", "Reconciliation step is incomplete.");
            var stepId = step.Step.Id.Value;
            if (string.IsNullOrWhiteSpace(stepId)
                || stepId.Length > 4096
                || GuestJson.HasControl(stepId)
                || !seenStepIds.Add(stepId))
            {
                throw Refuse(
                    "host.invalid-request",
                    "Reconciliation step identity is invalid or duplicated.");
            }
            if (!string.IsNullOrEmpty(step.Step.Root))
            {
                throw Refuse(
                    "host.grant-denied",
                    "Guest reconciliation steps may not select a host realm root.");
            }
            if (step.Step.Body.Bytes.Length != 0)
            {
                throw Refuse(
                    "host.grant-denied",
                    "Guest reconciliation steps may not carry inline host bytes.");
            }
            if (step.Step.Effects is not { Count: 2 } effects
                || effects[0].Write == effects[1].Write)
            {
                throw Refuse(
                    "host.invalid-request",
                    "Guest reconciliation steps must declare one archive read and one filesystem write.");
            }

            var source = effects[0].Write ? effects[1] : effects[0];
            var write = effects[0].Write ? effects[0] : effects[1];
            if (!string.Equals(source.Kind, "file", StringComparison.Ordinal)
                || source.Write
                || source.ExactBytes is not >= 0
                || !IsSafeArchiveEntry(source.Target))
            {
                throw Refuse(
                    "host.invalid-request",
                    "Reconciliation step archive source is invalid.");
            }
            if (!string.Equals(write.Kind, "fs", StringComparison.Ordinal)
                || !write.Write
                || string.IsNullOrWhiteSpace(write.Target)
                || write.Target.Length > 4096
                || GuestJson.HasControl(write.Target)
                || !Path.IsPathFullyQualified(write.Target))
            {
                throw Refuse(
                    "host.invalid-request",
                    "Reconciliation step has an invalid filesystem target.");
            }

            var resolved = ResolveSafePath(write.Target);
            if (!IsUnderGrantedWritableRoot(resolved))
            {
                throw Refuse(
                    "host.grant-denied",
                    "Reconciliation step target is outside a granted writable root.");
            }
            if (step.Expected.Count != 1
                || !step.Expected.TryGetValue(write.Target, out var promise)
                || string.IsNullOrWhiteSpace(promise)
                || !Re.Kernel.BlobId.TryParse(promise, out _))
            {
                throw Refuse(
                    "host.invalid-request",
                    "Reconciliation step promise is missing or invalid.");
            }
        }
    }

    private static bool IsSafeArchiveEntry(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)
            || target.Length > 4096
            || GuestJson.HasControl(target)
            || Path.IsPathRooted(target))
        {
            return false;
        }

        foreach (var segment in target.Split(['/', '\\'], StringSplitOptions.None))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
        }
        return true;
    }

    private bool IsUnderGrantedWritableRoot(string path)
    {
        if (!GuestSandboxRules.TryResolveNoSymlink(path, out var full))
            return false;
        return IsUnderResolvedGrantRoot(
            full,
            ResolvedRootMatch.Write | ResolvedRootMatch.ExcludeGrantRoot);
    }

    private bool IsUnderGrantedReadOrWriteRoot(string path)
    {
        if (!GuestSandboxRules.TryResolveNoSymlink(path, out var full))
            return false;
        return IsUnderResolvedGrantRoot(full, ResolvedRootMatch.Read | ResolvedRootMatch.Write);
    }

    private static void RequireText(string? value, string label, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || GuestJson.HasControl(value))
        {
            throw Refuse("host.invalid-request", $"Argument '{label}' is invalid.");
        }
    }

    private static void ValidateBoundedText(string? value, string label)
    {
        if (value is not null && (value.Length > 4096 || GuestJson.HasControl(value)))
            throw Refuse("host.invalid-request", $"Argument '{label}' is invalid.");
    }

    private static void ValidateOptionalText(string? value, string label, int maxLength)
    {
        if (value is not null && (value.Length > maxLength || GuestJson.HasControl(value)))
            throw Refuse("host.invalid-request", $"Argument '{label}' is invalid.");
    }

    private static string BoundToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
            return string.Empty;
        return token.Length <= 96 && !GuestJson.HasControl(token) ? token : "invalid";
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
        string? BodyBase64 = null,
        bool Streaming = false);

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
    public sealed record JavaHomeInspectInput(string? Home, int MinimumMajor);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ImportStagingInput(string? SourcePath, string? DestinationRoot);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SelectedFileStageInput(string? SourcePath, string? DestinationRoot);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SelectedFileExportInput(
        string? SourcePath,
        string? DestinationPath,
        bool Replace = false);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountSessionSelectionInput(
        string Capability,
        string? PreferredConsumerId = null);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountSessionFileReserveInput(
        Account? Account,
        AccountSessionFileRequest? Request);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountSessionFileMaterializeInput(
        Account? Account,
        AccountSessionFileReservation? Reservation);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountSessionFileLeaseIdInput(string Id);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record AccountSessionFileReservationInput(
        AccountSessionFileReservation? Reservation);

    public sealed record AccountSessionFileMaterializedOutput(string Id, string Path);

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
