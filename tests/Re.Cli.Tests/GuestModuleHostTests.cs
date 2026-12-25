using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.LauncherHost;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

public sealed class GuestModuleHostTests
{
    private static readonly JsonSerializerOptions Json = CreateJson();

    [Fact]
    public async Task RegistryModuleWithSandboxGrantsRunsThroughGuestShimAndRealGuestRuntime()
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-host-").FullName;
        try
        {
            var moduleRoot = Path.Combine(root, "modules");
            var moduleDirectory = Path.Combine(moduleRoot, "fixture");
            Directory.CreateDirectory(moduleDirectory);
            var fixtureAssembly = Path.Combine(
                AppContext.BaseDirectory,
                "Re.Sandbox.Guest.Fixture.dll");
            File.Exists(fixtureAssembly).Should().BeTrue(
                "the guest fixture module reference must copy its assembly to the test output");
            File.Copy(
                fixtureAssembly,
                Path.Combine(moduleDirectory, "Re.Sandbox.Guest.Fixture.dll"));
            File.WriteAllText(Path.Combine(moduleDirectory, "module.json"), """
                {
                  "schemaVersion": 5,
                  "kind": "game",
                  "contributes": {
                    "games": [
                      { "id": "eco:fixture", "name": "Fixture Game", "roots": ["fixture"] },
                      { "id": "eco:fixture-extra", "name": "Fixture Extra", "roots": ["fixture"] }
                    ]
                  },
                  "distribution": "registry",
                  "version": "1.0.0",
                  "id": "fixture",
                  "assembly": "Re.Sandbox.Guest.Fixture.dll",
                  "entry": "Re.Sandbox.Guest.Fixture.FixtureModule",
                  "minHostApi": 5,
                  "settings": ["fixture.greeting", "RL_FIXTURE_TOKEN", "RL_FIXTURE_GAME", "RL_LAUNCH_TOKEN", "RL_TOOL_TOKEN"],
                  "packageFormat": 2
                }
                """);
            File.WriteAllText(Path.Combine(moduleDirectory, "sandbox.grants.json"), """
                {
                  "schemaVersion": 1,
                  "state": [{ "name": "data", "maxBytes": 1048576 }],
                  "cache": [{ "name": "scratch", "maxBytes": 1048576 }],
                  "roots": [
                    { "name": "fixture-game", "role": "game", "access": "write" },
                    { "name": "kernel-store", "role": "content-store", "access": "write" }
                  ],
                  "origins": [{ "name": "fixture-api", "host": "api.example.com", "pathPrefix": "/v1" }],
                  "credentials": [{
                    "name": "fixture-token",
                    "origins": ["fixture-api"],
                    "usage": "http",
                    "header": "Authorization",
                    "prefix": "Bearer ",
                    "setting": "RL_FIXTURE_TOKEN"
                  }, {
                    "name": "fixture-launch-token",
                    "origins": ["fixture-api"],
                    "usage": "launch",
                    "setting": "RL_LAUNCH_TOKEN",
                    "placeholder": "${fixture_launch_token}"
                  }, {
                    "name": "fixture-tool-token",
                    "origins": ["fixture-api"],
                    "usage": "tool",
                    "setting": "RL_TOOL_TOKEN",
                    "placeholder": "${fixture_tool_token}"
                  }]
                }
                """);

            var data = Path.Combine(root, "data");
            var config = Path.Combine(root, "config");
            var cache = Path.Combine(root, "cache");
            var runtime = Path.Combine(root, "runtime");
            var workspace = Directory.CreateDirectory(Path.Combine(root, "workspace")).FullName;
            var storeRoot = Directory.CreateDirectory(Path.Combine(workspace, "store")).FullName;
            var additionalStoreRoot = Directory.CreateDirectory(
                Path.Combine(root, "store-additional")).FullName;
            var gameRoot = Directory.CreateDirectory(Path.Combine(root, "game-root")).FullName;
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(config);
            Directory.CreateDirectory(cache);
            Directory.CreateDirectory(runtime);
            var paths = new ProductPaths(data, config, cache, runtime);
            var services = new ModuleServices();
            services.Provide(new DynamicCommandSourceRegistry());
            services.Provide(new ModuleOptions(
                true,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fixture.greeting"] = "hello",
                    ["fixture.undeclared"] = "hidden",
                    ["RL_FIXTURE_TOKEN"] = "fixture-secret-value",
                    ["RL_FIXTURE_GAME"] = gameRoot,
                    ["RL_LAUNCH_TOKEN"] = "launch-secret-value",
                    ["RL_TOOL_TOKEN"] = "tool-secret-value",
                }));
            services.Provide(new KernelWorkspace(workspace)
            {
                AdditionalStoreRoots = [additionalStoreRoot],
            });
            services.Provide<IPlatformEnvironment>(new FakePlatformEnvironment());
            services.Provide<IPlatformPaths>(new FakePlatformPaths(root));
            services.Provide<IHostInfo>(new FakeHostInfo(paths, root));
            services.Provide<IGameLaunchGate>(new StubLaunchGate());
            services.Provide<IGameUpdateGate>(new StubUpdateGate());
            services.Provide<IContentUpdateGate>(new StubContentUpdateGate());
            services.Provide<IExternalPlaySessions>(new StubExternalPlays());
            services.Provide<IExternalHandoff>(new StubExternalHandoff());
            services.Provide<ISelectedFileAccess>(new StubSelectedFileAccess());
            services.Provide<IProcessQuery>(new StubProcessQuery());
            services.Provide<IAccountDirectory>(new StubAccountDirectory());
            services.Provide<IAccountSessionBroker>(new StubAccountSessionBroker());
            services.Provide<IJavaRuntimeProbe>(new StubJavaProbe());

            var dispatcher = new InProcessGuestDispatcher();
            var guestHost = new GuestModuleHost(
                dispatcher,
                services,
                paths,
                grantConsent: new AllowAllGrantConsent());
            using var loaded = LauncherModuleLoader.Load(
                moduleRoot,
                services,
                authority: null,
                trustPolicy: ModuleTrustPolicy.Permissive,
                snapshotCacheRoot: null,
                guestHost: guestHost);

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle();
            loaded.Modules[0].Module.Should().BeOfType<GuestModuleShim>();
            loaded.Modules[0].Module.GetType().Assembly.GetName().Name
                .Should().NotBe("Re.Sandbox.Guest.Fixture");
            loaded.Errors.Should().BeEmpty();

            loaded.Games.Should().HaveCount(2);
            loaded.Games.Select(game => game.Id)
                .Should().BeEquivalentTo(["eco:fixture", "eco:fixture-extra"]);
            var game = loaded.Games.Single(entry => entry.Id == "eco:fixture");
            loaded.GameOwners.Should().ContainKey(game);
            loaded.GameOwners[game].Value.Should().Be("fixture.plugin");
            var status = await game.InspectAsync();
            status.Id.Should().Be("eco:fixture");
            status.DisplayName.Should().Be("Fixture Game");
            status.Ready.Should().BeTrue();
            status.Summary.Should().Be("ready:hello");
            status.SelectedInstanceId.Should().Be("default");
            status.Facts["setting"].Should().Be("hello");

            loaded.Plugins.Should().ContainSingle();
            loaded.Plugins[0].Id.Value.Should().Be("fixture.plugin");

            var source = loaded.AdmittedDynamicSources.Should().ContainSingle().Subject;
            source.CommandRoot.Should().Be("re.product");
            var declarations = await source.GetCommandsAsync();
            declarations.Select(declaration => declaration.Id.Value)
                .Should().Contain("re.product/fixture.echo")
                .And.Contain("re.product/fixture.bind");

            var echo = await source.ExecuteAsync(new DynamicCommandInvocation(
                "re.product/fixture.echo",
                new Dictionary<string, object?>
                {
                    ["message"] = "hello",
                    ["fail"] = false,
                    ["undeclared"] = false,
                },
                [],
                MachineReadable: false));
            var echoResult = echo.Should().BeOfType<ProductCommandResult>().Subject;
            echoResult.Succeeded.Should().BeTrue();
            echoResult.Fields.Should().Contain(field =>
                field.Label == "Message" && field.Value == "hello");
            echoResult.Fields.Should().Contain(field =>
                field.Label == "Setting" && field.Value == "hello");
            var echoPayload = echoResult.Payload.Should().BeOfType<JsonElement>().Subject;
            echoPayload.GetProperty("message").GetString().Should().Be("hello");
            echoPayload.GetProperty("setting").GetString().Should().Be("hello");
            echoPayload.GetProperty("configurationCount").GetInt32().Should().Be(2);

            var bind = await source.ExecuteAsync(new DynamicCommandInvocation(
                "re.product/fixture.bind",
                new Dictionary<string, object?>
                {
                    ["target"] = "custom",
                    ["game-dir"] = "/games/foo",
                    ["allow-launch"] = true,
                    ["mode"] = "safe",
                    ["plugin"] = "fixture.plugin",
                    ["count"] = 7,
                },
                ["--raw", "x=y"],
                MachineReadable: false));
            var bindResult = bind.Should().BeOfType<ProductCommandResult>().Subject;
            bindResult.Succeeded.Should().BeTrue();
            var bindPayload = bindResult.Payload.Should().BeOfType<JsonElement>().Subject;
            bindPayload.GetProperty("target").GetString().Should().Be("custom");
            bindPayload.GetProperty("gameDirectory").GetString().Should().Be("/games/foo");
            bindPayload.GetProperty("allowLaunch").GetBoolean().Should().BeTrue();
            bindPayload.GetProperty("mode").GetString().Should().Be("Safe");
            bindPayload.GetProperty("plugin").GetString().Should().Be("fixture.plugin");
            bindPayload.GetProperty("count").GetInt32().Should().Be(7);
            bindPayload.GetProperty("raw").EnumerateArray()
                .Select(item => item.GetString())
                .Should().Equal("--raw", "x=y");

            var failed = await source.ExecuteAsync(new DynamicCommandInvocation(
                "re.product/fixture.throw",
                new Dictionary<string, object?>(),
                [],
                MachineReadable: false));
            var failedResult = failed.Should().BeOfType<ProductCommandResult>().Subject;
            failedResult.Succeeded.Should().BeFalse();
            failedResult.Error.Should().NotBeNull();
            failedResult.Error!.Code.Should().NotBeNullOrWhiteSpace();

            dispatcher.Operations.Should().Equal(
                SandboxGuestOperations.Register,
                SandboxGuestOperations.Command,
                SandboxGuestOperations.Command,
                SandboxGuestOperations.Command);
            dispatcher.DispatchCount.Should().Be(4);
            dispatcher.LastBootstrap.Should().NotBeNull();
            var bootstrap = dispatcher.LastBootstrap!.Value;
            bootstrap.GetProperty("moduleId").GetString().Should().Be("fixture");
            bootstrap.GetProperty("availableServices").EnumerateArray()
                .Select(item => item.GetString())
                .Should().Contain([
                    "game-launch-gate", "account.directory", "java-runtime-probe",
                    "content-update-gate", "external-handoff", "selected-file"]);
            bootstrap.GetProperty("productPaths").GetProperty("data").GetString()
                .Should().Be(Path.GetDirectoryName(
                    dispatcher.LastLaunch!.HostWritableRoots[0]));
            bootstrap.GetProperty("productPaths").GetProperty("cache").GetString()
                .Should().Be(Path.GetDirectoryName(
                    dispatcher.LastLaunch.HostWritableRoots[1]));
            bootstrap.GetProperty("moduleOptions").GetProperty("declaredSettings")
                .EnumerateArray().Select(item => item.GetString())
                .Should().Equal(
                    "fixture.greeting",
                    "RL_FIXTURE_TOKEN",
                    "RL_FIXTURE_GAME",
                    "RL_LAUNCH_TOKEN",
                    "RL_TOOL_TOKEN");
            bootstrap.GetProperty("moduleOptions").GetProperty("configuration")
                .EnumerateObject().Select(property => property.Name)
                .Should().Equal("fixture.greeting", "RL_FIXTURE_GAME");
            bootstrap.GetProperty("platform").GetProperty("environmentVariables")
                .EnumerateObject().Select(property => property.Name)
                .Should().NotContain("RL_FIXTURE_TOKEN")
                .And.NotContain("RL_LAUNCH_TOKEN")
                .And.NotContain("RL_TOOL_TOKEN");
            var bootstrapJson = bootstrap.GetRawText();
            bootstrapJson.Should().NotContain("fixture-secret-value")
                .And.NotContain("launch-secret-value")
                .And.NotContain("tool-secret-value");
            dispatcher.LastLaunch!.ResolvedRoots["fixture-game"].Should().Be(gameRoot);
            dispatcher.LastLaunch.ResolvedRoots["kernel-store"].Should().Be(storeRoot);
            dispatcher.LastLaunch.ResolvedAdditionalRoots["kernel-store"]
                .Should().Equal(additionalStoreRoot);
            bootstrap.GetProperty("workspace").GetProperty("root").GetString()
                .Should().Be(workspace);
            bootstrap.GetProperty("workspace").GetProperty("additionalStoreRoots")
                .EnumerateArray().Select(item => item.GetString())
                .Should().Equal(additionalStoreRoot);
            bootstrap.GetProperty("moduleOptions").GetProperty("configuration")
                .TryGetProperty("RL_FIXTURE_TOKEN", out _).Should().BeFalse();
            bootstrap.GetProperty("platform").GetProperty("environmentVariables")
                .TryGetProperty("RL_FIXTURE_TOKEN", out _).Should().BeFalse();
            bootstrap.GetRawText().Should().NotContain("fixture-secret-value");
            bootstrap.GetProperty("moduleOptions").GetProperty("configuration")
                .GetProperty("fixture.greeting").GetString().Should().Be("hello");
            dispatcher.LastLaunch.Should().NotBeNull();
            dispatcher.LastLaunch!.HostWritableRoots.Should().HaveCount(2);
            dispatcher.LastLaunch.ResolvedWritableRoots["data"]
                .Should().Be(dispatcher.LastLaunch.HostWritableRoots[0]);
            dispatcher.LastLaunch.ResolvedWritableRoots["scratch"]
                .Should().Be(dispatcher.LastLaunch.HostWritableRoots[1]);
            Directory.Exists(dispatcher.LastLaunch.HostWritableRoots[0]).Should().BeTrue();
            Directory.Exists(dispatcher.LastLaunch.HostWritableRoots[1]).Should().BeTrue();
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void MissingHttpCredentialHostSettingFailsClosedDuringGuestAdmission()
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-credential-").FullName;
        try
        {
            var moduleRoot = Path.Combine(root, "modules");
            var moduleDirectory = Path.Combine(moduleRoot, "fixture");
            Directory.CreateDirectory(moduleDirectory);
            File.Copy(
                Path.Combine(AppContext.BaseDirectory, "Re.Sandbox.Guest.Fixture.dll"),
                Path.Combine(moduleDirectory, "Re.Sandbox.Guest.Fixture.dll"));
            File.WriteAllText(Path.Combine(moduleDirectory, "module.json"), """
                {
                  "schemaVersion": 5,
                  "kind": "game",
                  "contributes": {
                    "games": [
                      { "id": "eco:fixture", "name": "Fixture Game", "roots": ["fixture"] },
                      { "id": "eco:fixture-extra", "name": "Fixture Extra", "roots": ["fixture"] }
                    ]
                  },
                  "distribution": "registry",
                  "version": "1.0.0",
                  "id": "fixture",
                  "assembly": "Re.Sandbox.Guest.Fixture.dll",
                  "entry": "Re.Sandbox.Guest.Fixture.FixtureModule",
                  "minHostApi": 5,
                  "settings": ["fixture.greeting", "RL_FIXTURE_TOKEN"],
                  "packageFormat": 2
                }
                """);
            File.WriteAllText(Path.Combine(moduleDirectory, "sandbox.grants.json"), """
                {
                  "schemaVersion": 1,
                  "origins": [{ "name": "fixture-api", "host": "api.example.com", "pathPrefix": "/v1" }],
                  "credentials": [{
                    "name": "fixture-token",
                    "origins": ["fixture-api"],
                    "usage": "http",
                    "header": "Authorization",
                    "setting": "RL_FIXTURE_TOKEN"
                  }]
                }
                """);

            var data = Path.Combine(root, "data");
            var config = Path.Combine(root, "config");
            var cache = Path.Combine(root, "cache");
            var runtime = Path.Combine(root, "runtime");
            var workspace = Directory.CreateDirectory(Path.Combine(root, "workspace")).FullName;
            foreach (var directory in new[] { data, config, cache, runtime })
                Directory.CreateDirectory(directory);
            var paths = new ProductPaths(data, config, cache, runtime);
            var services = new ModuleServices();
            services.Provide(new DynamicCommandSourceRegistry());
            services.Provide(new ModuleOptions(
                true,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fixture.greeting"] = "hello",
                }));
            services.Provide(new KernelWorkspace(workspace));
            services.Provide<IPlatformEnvironment>(new FakePlatformEnvironment());
            services.Provide<IPlatformPaths>(new FakePlatformPaths(root));
            services.Provide<IHostInfo>(new FakeHostInfo(paths, root));
            services.Provide<IAccountDirectory>(new StubAccountDirectory());
            services.Provide<IAccountSessionBroker>(new StubAccountSessionBroker());

            var guestHost = new GuestModuleHost(
                new InProcessGuestDispatcher(),
                services,
                paths,
                grantConsent: new AllowAllGrantConsent());
            using var loaded = LauncherModuleLoader.Load(
                moduleRoot,
                services,
                authority: null,
                trustPolicy: ModuleTrustPolicy.Permissive,
                snapshotCacheRoot: null,
                guestHost: guestHost);

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error =>
                error.Contains("RL_FIXTURE_TOKEN", StringComparison.Ordinal),
                "a declared binding setting with no host value fails closed");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidKernelStoreAdditionalRootFailsClosedDuringGuestAdmission(bool symlink)
    {
        var root = Directory.CreateTempSubdirectory("rook-guest-kernel-root-").FullName;
        try
        {
            var moduleDirectory = Path.Combine(root, "fixture");
            Directory.CreateDirectory(moduleDirectory);
            File.WriteAllBytes(Path.Combine(moduleDirectory, "Fixture.dll"), [1]);
            File.WriteAllText(Path.Combine(moduleDirectory, "sandbox.grants.json"), """
                {
                  "schemaVersion": 1,
                  "roots": [
                    { "name": "kernel-store", "role": "content-store", "access": "write" }
                  ]
                }
                """);
            var workspace = Path.Combine(root, "workspace");
            Directory.CreateDirectory(Path.Combine(workspace, "store"));
            var additional = Path.Combine(root, "store-additional");
            if (symlink)
            {
                var real = Path.Combine(root, "store-real");
                Directory.CreateDirectory(real);
                try
                {
                    Directory.CreateSymbolicLink(additional, real);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or PlatformNotSupportedException)
                {
                    return;
                }
            }
            var data = Path.Combine(root, "data");
            var config = Path.Combine(root, "config");
            var cache = Path.Combine(root, "cache");
            var runtime = Path.Combine(root, "runtime");
            foreach (var directory in new[] { data, config, cache, runtime })
                Directory.CreateDirectory(directory);
            var paths = new ProductPaths(data, config, cache, runtime);
            var services = new ModuleServices();
            services.Provide(new KernelWorkspace(workspace)
            {
                AdditionalStoreRoots = [additional],
            });
            services.Provide(new ModuleOptions(
                false,
                null,
                new Dictionary<string, string>(StringComparer.Ordinal)));
            services.Provide<IPlatformEnvironment>(new FakePlatformEnvironment());
            services.Provide<IPlatformPaths>(new FakePlatformPaths(root));
            services.Provide<IHostInfo>(new FakeHostInfo(paths, root));
            var host = new GuestModuleHost(
                new UnreachableDispatcher(),
                services,
                paths,
                grantConsent: new AllowAllGrantConsent());
            var manifest = new ModuleManifest
            {
                Id = "fixture",
                Version = "1.0.0",
                Assembly = "Fixture.dll",
                Entry = "Fixture.Entry",
            };

            var act = () => host.CreateGuestModule(
                manifest,
                moduleDirectory,
                Path.Combine(moduleDirectory, "Fixture.dll"),
                new ModuleTrustCheck(null, ModuleVerification.Unsigned),
                "generation-1", []);

            act.Should().Throw<GuestModuleFailure>()
                .Where(exception => exception.Code == "sandbox.grant-denied");
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 64,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class StubLaunchGate : IGameLaunchGate
    {
        public Task<LaunchGateDecision> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default) =>
            Task.FromResult(new LaunchGateDecision(true));
    }

    private sealed class StubUpdateGate : IGameUpdateGate
    {
        public Task<GameUpdateGate> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default) =>
            Task.FromResult(new GameUpdateGate(false, true));
    }

    private sealed class StubContentUpdateGate : IContentUpdateGate
    {
        public Task<ContentUpdateGate> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default) =>
            Task.FromResult(new ContentUpdateGate(false, false));
    }

    private sealed class StubExternalPlays : IExternalPlaySessions
    {
        public Task<PlaySession> BeginAsync(
            ExternalPlayWatch watch,
            CancellationToken ct = default) =>
            Task.FromException<PlaySession>(new NotSupportedException());

        public Task<bool> StopAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class StubExternalHandoff : IExternalHandoff
    {
        public Task<ExternalHandoffResult> HandoffAsync(
            ExternalHandoffRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(new ExternalHandoffResult(false, "stub"));
    }

    private sealed class StubSelectedFileAccess : ISelectedFileAccess
    {
        public Task<StagedSelectedFile> StageInputAsync(
            SelectedFileStageRequest request,
            CancellationToken ct = default) =>
            Task.FromException<StagedSelectedFile>(new NotSupportedException());

        public Task<ExportedSelectedFile> ExportOutputAsync(
            SelectedFileExportRequest request,
            CancellationToken ct = default) =>
            Task.FromException<ExportedSelectedFile>(new NotSupportedException());
    }

    private sealed class StubProcessQuery : IProcessQuery
    {
        public ProcessQueryResult Find(string processName) => new(false, []);
    }

    private sealed class StubAccountDirectory : IAccountDirectory
    {
        public Task<Account?> GetAsync(string accountId, CancellationToken ct = default) =>
            Task.FromResult<Account?>(null);

        public Task<Account?> ResolveAsync(string reference, CancellationToken ct = default) =>
            Task.FromResult<Account?>(null);

        public Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Account>>([]);

        public Task<Account?> GetSelectedAsync(
            string consumerId = "default",
            CancellationToken ct = default) =>
            Task.FromResult<Account?>(null);

        public Task SelectAsync(
            string accountId,
            string consumerId = "default",
            CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<AccountBinding?> GetBindingAsync(
            string consumerId,
            CancellationToken ct = default) =>
            Task.FromResult<AccountBinding?>(null);

        public Task<IReadOnlyList<AccountBinding>> ListBindingsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AccountBinding>>([]);
    }

    private sealed class StubAccountSessionBroker : IAccountSessionBroker
    {
        public Task<AccountSession> AcquireAsync(
            Account account,
            IReadOnlyCollection<string> capabilities,
            CancellationToken ct = default) =>
            Task.FromException<AccountSession>(new NotSupportedException());

        public bool Supports(Account account, string capability) => false;

        public Task<string> ReadAccessTokenAsync(
            AccountSession session,
            CancellationToken ct = default) =>
            Task.FromException<string>(new NotSupportedException());

        public Task<AccountSessionLease> AcquireMaterialAsync(
            Account account,
            string capability,
            IReadOnlyDictionary<string, string>? parameters = null,
            CancellationToken ct = default) =>
            Task.FromException<AccountSessionLease>(new NotSupportedException());
    }

    private sealed class StubJavaProbe : IJavaRuntimeProbe
    {
        public Task<JavaRuntimeInfo> InspectAsync(
            string executable,
            int minimumMajor,
            CancellationToken ct = default) =>
            Task.FromResult(new JavaRuntimeInfo(executable, false, false, null, "stub"));
    }

    private sealed class UnreachableDispatcher : ISandboxModuleDispatcher
    {
        public Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct) =>
            throw new InvalidOperationException(
                "guest admission must fail closed before any sandbox dispatch");
    }

    private sealed class AllowAllGrantConsent : IGuestGrantConsent
    {
        public void EnsureApproved(
            ModuleManifest manifest,
            string snapshotDirectory,
            ModuleSandboxGrants grants,
            IReadOnlyDictionary<string, string> resolvedRoots,
            IReadOnlyDictionary<string, string> resolvedWritableRoots)
        {
        }
    }

    private sealed class FakePlatformEnvironment : IPlatformEnvironment
    {
        public string? GetEnvironmentVariable(string name) => null;

        public string GetFolderPath(Environment.SpecialFolder folder) =>
            folder == Environment.SpecialFolder.UserProfile ? "/home/fixture" : string.Empty;

        public string ExpandEnvironmentVariables(string value) => value;

        public string UserName => "fixture";

        public bool IsWindows => false;

        public bool IsLinux => true;
    }

    private sealed class FakePlatformPaths(string root) : IPlatformPaths
    {
        public string Home { get; } = Path.Combine(root, "home");

        public string DataHome { get; } = Path.Combine(root, "xdg-data");

        public string ConfigHome { get; } = Path.Combine(root, "xdg-config");

        public string CacheHome { get; } = Path.Combine(root, "xdg-cache");
    }

    private sealed class FakeHostInfo(ProductPaths paths, string root) : IHostInfo
    {
        public string Executable => "rl";

        public string BaseDirectory => AppContext.BaseDirectory;

        public string ProductData => paths.Data;

        public string? ActiveRoot => null;

        public string DaemonSocket => Path.Combine(root, "run", "rook.sock");

        public bool IsDaemon => false;
    }

    /// <summary>Simulates a fresh module worker process in-process by wiring the real
    /// <see cref="GuestModuleRuntime"/> to the host-call protocol. It verifies the same channel
    /// envelopes the real sandbox worker uses without requiring privileged helper controls.</summary>
    private sealed class InProcessGuestDispatcher() : ISandboxModuleDispatcher
    {
        private readonly List<string> _operations = [];

        public IReadOnlyList<string> Operations => _operations;

        public int DispatchCount { get; private set; }

        public JsonElement? LastBootstrap { get; private set; }

        public SandboxGuestModule? LastLaunch { get; private set; }

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            DispatchCount++;
            _operations.Add(request.Operation);
            if (request.Guest is null)
                return SandboxModuleDispatchResult.Refused("guest.missing", "no guest launch");
            LastLaunch = request.Guest;
            if (request.HostCallHandler is null)
                return SandboxModuleDispatchResult.Refused("host.calls-missing", "no host calls");

            var transport = new Transport(request.HostCallHandler, ct);
            var bootstrapEnvelope = await transport.CallAsync("guest.bootstrap", null, "{}", ct);
            var bootstrapReply = GuestHostReplyCodec.Parse(bootstrapEnvelope);
            if (!bootstrapReply.Ok || bootstrapReply.Value is not { } bootstrapValue)
                return SandboxModuleDispatchResult.Refused(
                    bootstrapReply.ErrorCode ?? "bootstrap.failed",
                    bootstrapReply.ErrorMessage ?? "bootstrap failed");
            LastBootstrap = bootstrapValue.Clone();

            await using var runtime = await GuestModuleRuntime.StartAsync(
                bootstrapValue.GetRawText(),
                transport,
                ct);
            var invokeEnvelope = await transport.CallAsync("guest.invoke", null, "{}", ct);
            var invokeReply = GuestHostReplyCodec.Parse(invokeEnvelope);
            if (!invokeReply.Ok || invokeReply.Value is not { } spec)
                return SandboxModuleDispatchResult.Refused(
                    invokeReply.ErrorCode ?? "invoke.failed",
                    invokeReply.ErrorMessage ?? "invoke failed");
            var kind = spec.GetProperty("kind").GetString();
            switch (kind)
            {
                case "register":
                {
                    var snapshotJson = runtime.GetRegistrationSnapshotJson();
                    using var snapshotDocument = JsonDocument.Parse(snapshotJson);
                    var snapshot = snapshotDocument.RootElement.Clone();
                    var statuses = new List<JsonElement>();
                    foreach (var game in runtime.GetRegistrationSnapshot().Games)
                    {
                        var status = await runtime.InspectGameAsync(game.Id, ct);
                        statuses.Add(JsonSerializer.SerializeToElement(status, Json));
                    }
                    var value = JsonSerializer.SerializeToElement(
                        new Dictionary<string, object?>
                        {
                            ["registration"] = snapshot,
                            ["statuses"] = statuses,
                        },
                        Json);
                    var reply = GuestHostReplyCodec.Serialize(
                        new GuestHostCallReply(true, value));
                    return SandboxModuleDispatchResult.Completed(reply);
                }
                case "command":
                {
                    var requestJson = spec.GetProperty("request").GetRawText();
                    var result = await runtime.InvokeCommandJsonAsync(requestJson, ct);
                    return SandboxModuleDispatchResult.Completed(result);
                }
                case "status":
                {
                    var requestJson = spec.GetProperty("request").GetRawText();
                    var result = await runtime.InvokeGameStatusJsonAsync(requestJson, ct);
                    return SandboxModuleDispatchResult.Completed(result);
                }
                default:
                    return SandboxModuleDispatchResult.Refused(
                        "request.invalid",
                        $"unknown guest invocation kind '{kind}'");
            }
        }

        private sealed class Transport(
            SandboxHostCallHandler handler,
            CancellationToken operationToken) : IGuestHostTransport
        {
            public async ValueTask<string> CallAsync(
                string operation,
                string? resourceId,
                string arguments,
                CancellationToken ct = default)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    operationToken,
                    ct);
                var outcome = await handler(
                    new SandboxHostCallRequest(operation, resourceId, arguments),
                    linked.Token);
                if (outcome.Succeeded)
                    return outcome.Value ?? "{\"ok\":true}";
                return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                    false,
                    null,
                    string.IsNullOrWhiteSpace(outcome.Code)
                        ? "host.call-failed"
                        : outcome.Code,
                    outcome.Message));
            }
        }
    }
}
