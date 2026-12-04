using System.Net;
using System.Net.Http.Headers;
using Re.Accounts;
using Re.Application;
using Re.Platform;
using Re.Platform.Local;
using Re.Module.Sdk;
using Re.Testing;

namespace Re.Module.Testing;

/// <summary>A deterministic <see cref="HttpMessageHandler"/> for module tests. Routes are matched
/// by exact URI or by a predicate; every request is recorded so a test can assert the protocol,
/// headers and method without a network.</summary>
public sealed class TestHttpHandler : HttpMessageHandler
{
    private readonly List<HttpRequestMessage> _requests = [];
    private readonly List<Func<HttpRequestMessage, HttpResponseMessage?>> _routes = [];

    /// <summary>Requests observed so far, in order.</summary>
    public IReadOnlyList<HttpRequestMessage> Requests => _requests.ToArray();

    /// <summary>Adds a route returning a response for a matching request.</summary>
    public TestHttpHandler Map(
        Func<HttpRequestMessage, bool> match,
        Func<HttpRequestMessage, HttpResponseMessage> response)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(response);
        _routes.Add(request => match(request) ? response(request) : null);
        return this;
    }

    /// <summary>Adds a route for one absolute URI and method.</summary>
    public TestHttpHandler Map(
        string uri,
        string content,
        HttpStatusCode status = HttpStatusCode.OK,
        string? contentType = null,
        string method = "GET")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        return Map(
            request => request.Method.Method.Equals(method, StringComparison.OrdinalIgnoreCase)
                && request.RequestUri == new Uri(uri, UriKind.Absolute),
            _ =>
            {
                var response = new HttpResponseMessage(status)
                {
                    Content = new StringContent(content),
                };
                if (contentType is { Length: > 0 })
                    response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                return response;
            });
    }

    /// <summary>Creates a client over this handler.</summary>
    public HttpClient CreateClient(Uri? baseAddress = null) =>
        new(this) { BaseAddress = baseAddress };

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _requests.Add(request);
        foreach (var route in _routes)
            if (route(request) is { } response)
                return Task.FromResult(response);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent($"no test route for {request.Method} {request.RequestUri}"),
        });
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            foreach (var request in _requests)
                request.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>An in-memory account stack: repository, provider registry, credential vault and the
/// provider-neutral service. A module test can add a provider or seed an account without a real
/// keyring or product store.</summary>
public sealed class TestAccounts
{
    /// <summary>Creates an empty account stack.</summary>
    public TestAccounts()
    {
        Store = new InMemoryStore();
        Repository = new AccountRepository(Store);
        Providers = new AccountProviderRegistry();
        Vault = new InMemorySecretVault();
        Service = new AccountService(Repository, Providers, () => Vault);
    }

    /// <summary>The backing store.</summary>
    public InMemoryStore Store { get; }
    /// <summary>The account metadata repository.</summary>
    public AccountRepository Repository { get; }
    /// <summary>The provider registry.</summary>
    public AccountProviderRegistry Providers { get; }
    /// <summary>The credential vault.</summary>
    public InMemorySecretVault Vault { get; }
    /// <summary>The account service and registrar.</summary>
    public AccountService Service { get; }

    /// <summary>Publishes the standard account seams into a module service bag.</summary>
    public void ProvideTo(ModuleServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Provide<AccountRepository>(Repository);
        services.Provide<IAccountDirectory>(Repository);
        services.Provide<AccountService>(Service);
        services.Provide<IAccountSessionBroker>(Service);
        services.Provide<IAccountRegistrar>(Service);
        services.Provide(Providers);
    }
}

/// <summary>A game-neutral progress sink that records every snapshot.</summary>
public sealed class RecordingGameProgress : IProgress<GameProgress>
{
    private readonly object _gate = new();
    private readonly List<GameProgress> _events = [];

    /// <summary>All snapshots, in reporting order.</summary>
    public IReadOnlyList<GameProgress> Events
    {
        get
        {
            lock (_gate)
                return _events.ToArray();
        }
    }

    /// <inheritdoc />
    public void Report(GameProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
            _events.Add(value);
    }
}

/// <summary>A real process-session host under a per-test temp root. It is intentionally not a fake:
/// a module that starts a process in a test exercises the same capture and stop path as production.
/// Dispose stops every still-running session.</summary>
public sealed class TestProcessSessions : IProcessSessions, IAsyncDisposable
{
    private readonly LocalProcessSessions _inner;

    /// <summary>Creates the host over a directory owned by the caller.</summary>
    public TestProcessSessions(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _inner = new LocalProcessSessions(root);
    }

    /// <inheritdoc />
    public Task<IProcessSession> StartAsync(
        ProcessSessionSpec spec, CancellationToken ct = default) =>
        _inner.StartAsync(spec, ct);

    /// <inheritdoc />
    public IReadOnlyList<IProcessSession> List() => _inner.List();

    /// <inheritdoc />
    public IProcessSession? Find(string id) => _inner.Find(id);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}
