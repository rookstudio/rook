using System.Text.Json;
using FluentAssertions;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

public sealed class GuestModuleSessionStorageBudgetTests
{
    private static readonly ModuleManifest Manifest = new()
    {
        Id = "budget-module",
        Assembly = "Budget.dll",
        Entry = "Budget.Entry",
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
    };

    [Fact]
    public async Task PeriodicWatchdog_CancelsDispatchAndReportsStorageLimit()
    {
        using var temp = new TempRoot();
        var dispatcher = new ScriptedDispatcher(async (_, ct) =>
        {
            File.WriteAllBytes(Path.Combine(temp.State, "grow.bin"), new byte[64]);
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            return SandboxModuleDispatchResult.Completed("{}");
        });
        var session = CreateSession(
            temp,
            dispatcher,
            stateLimit: 16,
            cacheLimit: 0,
            TimeSpan.FromMilliseconds(10));

        var failure = await FluentActions.Awaiting(
                () => session.RegisterAsync(CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().ThrowAsync<GuestModuleFailure>();

        failure.Which.Code.Should().Be("sandbox.storage-limit");
        failure.Which.Message.Should().Contain("state storage");
        dispatcher.CancellationObserved.Should().BeTrue();
    }

    [Fact]
    public async Task HostCallBoundary_RechecksCacheBudgetBeforeServingCall()
    {
        using var temp = new TempRoot();
        var dispatcher = new ScriptedDispatcher(async (request, ct) =>
        {
            File.WriteAllBytes(Path.Combine(temp.Cache, "grow.bin"), new byte[64]);
            await request.HostCallHandler!(
                    new SandboxHostCallRequest("guest.invoke", null, "{}"),
                    ct)
                .ConfigureAwait(false);
            return SandboxModuleDispatchResult.Completed("{}");
        });
        var session = CreateSession(
            temp,
            dispatcher,
            stateLimit: 0,
            cacheLimit: 16,
            TimeSpan.FromMinutes(5));

        var failure = await FluentActions.Awaiting(
                () => session.RegisterAsync(CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().ThrowAsync<GuestModuleFailure>();

        failure.Which.Code.Should().Be("sandbox.storage-limit");
        failure.Which.Message.Should().Contain("cache storage");
        dispatcher.CancellationObserved.Should().BeTrue();
    }

    [Fact]
    public async Task PostDispatchFinalGate_StillRejectsCompletedOverBudgetDispatch()
    {
        using var temp = new TempRoot();
        var dispatcher = new ScriptedDispatcher((_, _) =>
        {
            File.WriteAllBytes(Path.Combine(temp.State, "late.bin"), new byte[64]);
            return Task.FromResult(SandboxModuleDispatchResult.Completed("{}"));
        });
        var session = CreateSession(
            temp,
            dispatcher,
            stateLimit: 16,
            cacheLimit: 0,
            TimeSpan.FromMinutes(5));

        var failure = await FluentActions.Awaiting(
                () => session.RegisterAsync(CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().ThrowAsync<GuestModuleFailure>();

        failure.Which.Code.Should().Be("sandbox.storage-limit");
        dispatcher.CancellationObserved.Should().BeFalse();
    }

    [Fact]
    public async Task ProcessSessionWait_CancelsAndReportsStorageLimitWhenProcessGrowsState()
    {
        using var temp = new TempRoot();
        var executable = Path.Combine(temp.State, "launcher");
        File.WriteAllBytes(executable, [1]);
        var sessions = new BlockingProcessSessions(temp.State);
        var services = new ModuleServices();
        services.Provide<IProcessSessions>(sessions);
        var dispatcher = new ScriptedDispatcher(async (request, ct) =>
        {
            var started = await request.HostCallHandler!(
                    new SandboxHostCallRequest(
                        "process-session.start",
                        null,
                        JsonSerializer.Serialize(new
                        {
                            executable,
                            arguments = Array.Empty<string>(),
                            workingDirectory = temp.State,
                            environment = new Dictionary<string, string>(),
                        })),
                    ct)
                .ConfigureAwait(false);
            started.Succeeded.Should().BeTrue(started.Message);
            await request.HostCallHandler!(
                    new SandboxHostCallRequest(
                        "process-session.wait",
                        null,
                        """{"sessionId":"proc-1"}"""),
                    ct)
                .ConfigureAwait(false);
            return SandboxModuleDispatchResult.Completed("{}");
        });
        var session = CreateSession(
            temp,
            dispatcher,
            stateLimit: 16,
            cacheLimit: 0,
            TimeSpan.FromMilliseconds(10),
            services);

        var failure = await FluentActions.Awaiting(
                () => session.InvokeCommandAsync(
                        "re.product/budget.run",
                        "budget.plugin",
                        JsonSerializer.SerializeToElement(new Dictionary<string, object?>()),
                        [],
                        CancellationToken.None,
                        new GuestDispatchConsent())
                    .WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().ThrowAsync<GuestModuleFailure>();

        failure.Which.Code.Should().Be("sandbox.storage-limit");
        failure.Which.Message.Should().Contain("state storage");
        dispatcher.CancellationObserved.Should().BeTrue();
        sessions.Session.WaitCancellationObserved.Should().BeTrue();
    }

    [Fact]
    public async Task ProcessSessionWait_RechecksBudgetAfterWaitReturns()
    {
        using var temp = new TempRoot();
        var executable = Path.Combine(temp.State, "launcher");
        File.WriteAllBytes(executable, [1]);
        var sessions = new BlockingProcessSessions(temp.State, block: false);
        var services = new ModuleServices();
        services.Provide<IProcessSessions>(sessions);
        var dispatcher = new ScriptedDispatcher(async (request, ct) =>
        {
            var started = await request.HostCallHandler!(
                    new SandboxHostCallRequest(
                        "process-session.start",
                        null,
                        JsonSerializer.Serialize(new
                        {
                            executable,
                            arguments = Array.Empty<string>(),
                            workingDirectory = temp.State,
                            environment = new Dictionary<string, string>(),
                        })),
                    ct)
                .ConfigureAwait(false);
            started.Succeeded.Should().BeTrue(started.Message);
            await request.HostCallHandler!(
                    new SandboxHostCallRequest(
                        "process-session.wait",
                        null,
                        """{"sessionId":"proc-1"}"""),
                    ct)
                .ConfigureAwait(false);
            return SandboxModuleDispatchResult.Completed("{}");
        });
        var session = CreateSession(
            temp,
            dispatcher,
            stateLimit: 16,
            cacheLimit: 0,
            TimeSpan.FromMinutes(5),
            services);

        var failure = await FluentActions.Awaiting(
                () => session.InvokeCommandAsync(
                        "re.product/budget.run",
                        "budget.plugin",
                        JsonSerializer.SerializeToElement(new Dictionary<string, object?>()),
                        [],
                        CancellationToken.None,
                        new GuestDispatchConsent())
                    .WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().ThrowAsync<GuestModuleFailure>();

        failure.Which.Code.Should().Be("sandbox.storage-limit");
        failure.Which.Message.Should().Contain("state storage");
        dispatcher.CancellationObserved.Should().BeTrue();
    }

    [Fact]
    public async Task CallerCancellation_RethrowsCancellationAndStopsWatchdog()
    {
        using var temp = new TempRoot();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new ScriptedDispatcher(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            return SandboxModuleDispatchResult.Completed("{}");
        });
        var session = CreateSession(
            temp,
            dispatcher,
            stateLimit: 1024,
            cacheLimit: 0,
            TimeSpan.FromMilliseconds(10));
        using var cancellation = new CancellationTokenSource();
        var dispatch = session.RegisterAsync(cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        cancellation.Cancel();

        await FluentActions.Awaiting(() => dispatch)
            .Should().ThrowAsync<OperationCanceledException>();
        dispatcher.CancellationObserved.Should().BeTrue();
    }

    private static GuestModuleSession CreateSession(
        TempRoot temp,
        ISandboxModuleDispatcher dispatcher,
        long stateLimit,
        long cacheLimit,
        TimeSpan interval,
        ModuleServices? services = null)
    {
        var stateGrants = stateLimit > 0
            ? new[] { new SandboxStorageGrant("state", stateLimit) }
            : [];
        var cacheGrants = cacheLimit > 0
            ? new[] { new SandboxStorageGrant("cache", cacheLimit) }
            : [];
        var grants = new ModuleSandboxGrants(
            stateGrants,
            cacheGrants,
            [],
            [],
            [],
            [],
            [],
            []);
        var resolvedWritableRoots = new Dictionary<string, string>(StringComparer.Ordinal);
        if (stateLimit > 0)
            resolvedWritableRoots["state"] = temp.State;
        if (cacheLimit > 0)
            resolvedWritableRoots["cache"] = temp.Cache;
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal);
        var launch = new SandboxGuestModule(
            Manifest.Id,
            AppContext.BaseDirectory,
            Manifest.Assembly,
            Manifest.Entry,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            [temp.State, temp.Cache]);
        var bootstrap = new GuestBootstrapConfig
        {
            ModuleId = Manifest.Id,
            ModulePath = AppContext.BaseDirectory,
            Assembly = Manifest.Assembly,
            Entry = Manifest.Entry,
            StateRoot = temp.State,
            CacheRoot = temp.Cache,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal),
                DeclaredSettings = [],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = false,
                IsLinux = true,
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal),
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
                UserName = "fixture",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = "/tmp",
                DataHome = "/tmp/data",
                ConfigHome = "/tmp/config",
                CacheHome = "/tmp/cache",
            },
            HostInfo = new GuestHostInfoSnapshot
            {
                Executable = "rl",
                BaseDirectory = AppContext.BaseDirectory,
                ProductData = "/tmp/data",
                ActiveRoot = null,
                DaemonSocket = "/tmp/rook.sock",
                IsDaemon = false,
            },
        };
        services ??= new ModuleServices();
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false,
            moduleId: Manifest.Id,
            resolvedWritableRoots: resolvedWritableRoots,
            writableRoots: [temp.State, temp.Cache],
            confineProcessSession: spec => spec);
        return new GuestModuleSession(
            Manifest,
            bootstrap,
            launch,
            dispatcher,
            "Signed",
            bridge,
            storageBudgetCheckInterval: interval);
    }

    private sealed class ScriptedDispatcher(
        Func<SandboxModuleDispatchRequest, CancellationToken, Task<SandboxModuleDispatchResult>>
            handler) : ISandboxModuleDispatcher
    {
        internal bool CancellationObserved { get; private set; }

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            try
            {
                return await handler(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                CancellationObserved = true;
                throw;
            }
        }
    }

    private sealed class BlockingProcessSessions(string stateRoot, bool block = true)
        : IProcessSessions
    {
        internal BlockingProcessSession Session { get; } = new(stateRoot, block);

        public Task<IProcessSession> StartAsync(
            ProcessSessionSpec spec,
            CancellationToken ct = default) =>
            Task.FromResult<IProcessSession>(Session);

        public IReadOnlyList<IProcessSession> List() => [Session];

        public IProcessSession? Find(string id) =>
            string.Equals(id, Session.Id, StringComparison.Ordinal) ? Session : null;
    }

    private sealed class BlockingProcessSession(string stateRoot, bool block) : IProcessSession
    {
        internal bool WaitCancellationObserved { get; private set; }

        public string Id => "proc-1";

        public int? ProcessId => 42;

        public bool HasExited => false;

        public int? ExitCode => null;

        public string? OutputPath => null;

        public async Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default)
        {
            File.WriteAllBytes(Path.Combine(stateRoot, "process-grow.bin"), new byte[64]);
            if (block)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    WaitCancellationObserved = true;
                    throw;
                }
            }
            return new ProcessSessionResult(true, true, 0, null, TimeSpan.Zero);
        }

        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<string> ReadOutputAsync(
            int maxChars = 64 * 1024,
            CancellationToken ct = default) =>
            Task.FromResult(string.Empty);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Root = Directory.CreateTempSubdirectory("rook-guest-budget-").FullName;
            State = Path.Combine(Root, "state");
            Cache = Path.Combine(Root, "cache");
            Directory.CreateDirectory(State);
            Directory.CreateDirectory(Cache);
        }

        public string Root { get; }

        public string State { get; }

        public string Cache { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
