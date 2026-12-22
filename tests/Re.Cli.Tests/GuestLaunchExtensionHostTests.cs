using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel.Contracts;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

public sealed class GuestLaunchExtensionHostTests
{
    private const string FixtureAssembly = "Re.Sandbox.Guest.Fixture.dll";
    private const string ModuleId = "fixture-launch-extension";
    private const string Entry = "Re.Sandbox.Guest.Fixture.LaunchExtensionFixtureModule";
    private const string ExtensionId = "fixture.launch-extension";

    private static readonly ModuleManifest Manifest = new()
    {
        Id = ModuleId,
        Assembly = FixtureAssembly,
        Entry = Entry,
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
    };

    [Fact]
    public async Task ShimRegistersHostProxyAndMediatesExtendAndPrepareThroughFreshWorkers()
    {
        using var temp = new TempRoot();
        var state = Path.Combine(temp.Root, "state");
        Directory.CreateDirectory(state);
        var services = new ModuleServices();
        services.Provide(new DynamicCommandSourceRegistry());
        var dispatcher = new InProcessGuestDispatcher();
        var session = CreateSession(Manifest, temp, dispatcher, services);
        var registration = await session.RegisterAsync(CancellationToken.None);

        var descriptor = registration.Snapshot.LaunchExtensions.Should().ContainSingle().Subject;
        descriptor.Index.Should().Be(0);
        descriptor.Id.Should().Be(ExtensionId);

        var builder = new CapturingModuleConfiguration(services);
        var shim = new GuestModuleShim(Manifest, session, registration);
        shim.Configure(builder);

        var extension = builder.LaunchExtensions.Should().ContainSingle().Subject;
        extension.Should().BeOfType<GuestLaunchExtensionProxy>();
        extension.Id.Should().Be(ExtensionId);
        dispatcher.DispatchCount.Should().Be(1);

        var context = Context();
        var description = Description(state);
        var extended = await extension.ExtendAsync(context, description, CancellationToken.None);

        extended.Arguments.Should().Contain([
            "target:eco:fixture",
            "kind:eco",
            "subject:eco:fixture/one",
            "game:eco:fixture",
            "offline:False",
            "--requested",
        ]);
        extended.Caveat.Should().Be("base | fixture extended");
        extended.Executable.Should().Be(Path.Combine(state, "game"));
        dispatcher.DispatchCount.Should().Be(2);
        dispatcher.Operations.Should().Equal(
            SandboxGuestOperations.Register,
            SandboxGuestOperations.Status);
        dispatcher.LastSpec!.Value.GetProperty("kind").GetString().Should().Be("launch-extension");
        var extendRequest = dispatcher.LastSpec.Value.GetProperty("request");
        extendRequest.GetProperty("index").GetInt32().Should().Be(0);
        extendRequest.GetProperty("method").GetString().Should().Be("extend");

        await extension.PrepareAsync(context, extended, CancellationToken.None);
        dispatcher.DispatchCount.Should().Be(3);
        dispatcher.Operations.Should().Equal(
            SandboxGuestOperations.Register,
            SandboxGuestOperations.Status,
            SandboxGuestOperations.Status);
        dispatcher.LastSpec!.Value.GetProperty("kind").GetString().Should().Be("launch-extension");
        dispatcher.LastSpec.Value.GetProperty("request").GetProperty("method").GetString()
            .Should().Be("prepare");

        var failure = await FluentActions.Awaiting(() => extension.ExtendAsync(
                Context("throw-extend"),
                description,
                CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        failure.Which.Code.Should().Be("launch-extension.failed");
        failure.Which.Message.Should().Contain("fixture extend boom");

        var beforeInvalid = dispatcher.DispatchCount;
        foreach (var call in new Func<Task>[]
                 {
                     () => session.ExtendLaunchExtensionAsync(
                         -1,
                         context,
                         description,
                         CancellationToken.None),
                     () => session.ExtendLaunchExtensionAsync(
                         GuestContributionLimits.MaxLaunchExtensions,
                         context,
                         description,
                         CancellationToken.None),
                     () => session.ExtendLaunchExtensionAsync(
                         0,
                         new LaunchExtensionContext(
                             new LaunchExtensionTarget("bad\nsubject", "eco"),
                             new EntityRef("eco:fixture", "one"),
                             new LaunchRequest(),
                             "eco:fixture"),
                         description,
                         CancellationToken.None),
                     () => session.ExtendLaunchExtensionAsync(
                         0,
                         context,
                         description with { Executable = string.Empty },
                         CancellationToken.None),
                 })
        {
            var invalid = await FluentActions.Awaiting(call).Should().ThrowAsync<GuestModuleFailure>();
            invalid.Which.Code.Should().Be("request.invalid");
        }
        dispatcher.DispatchCount.Should().Be(beforeInvalid);

        var moduleSet = new LauncherModuleSet();
        moduleSet.Modules.Add(new LoadedModule(shim, []));
        var placement = new ModuleOperationDispatcher(
            ModulePlacementMap.FromModules(moduleSet),
            new NoSandboxModuleDispatcher());
        FluentActions.Invoking(() => placement.AuthorizeContribution(extension, "launch.plan"))
            .Should().NotThrow();
    }

    [Fact]
    public async Task RegistrationAndShimRejectInvalidLaunchExtensionCollections()
    {
        var invalid = new List<GuestRegistrationSnapshot>
        {
            Snapshot(new GuestLaunchExtensionSummary(1, ExtensionId)),
            Snapshot(
                new GuestLaunchExtensionSummary(0, ExtensionId),
                new GuestLaunchExtensionSummary(1, ExtensionId)),
            Snapshot(new GuestLaunchExtensionSummary(0, " ")),
            Snapshot(new GuestLaunchExtensionSummary(0, "bad\nid")),
            SnapshotWith(launchExtensionsExplicitNull: false, new GuestLaunchExtensionSummary[] { null! }),
            SnapshotWith(
                launchExtensionsExplicitNull: false,
                [.. Enumerable.Range(0, GuestContributionLimits.MaxLaunchExtensions + 1)
                    .Select(index => new GuestLaunchExtensionSummary(index, $"ext.{index}"))]),
            SnapshotWith(launchExtensionsExplicitNull: true),
        };

        foreach (var snapshot in invalid)
        {
            using var temp = new TempRoot();
            var services = new ModuleServices();
            services.Provide(new DynamicCommandSourceRegistry());
            var session = CreateSession(
                Manifest,
                temp,
                new RegistrationDispatcher(snapshot),
                services);
            var registrationFailure = await FluentActions.Awaiting(
                    () => session.RegisterAsync(CancellationToken.None))
                .Should().ThrowAsync<GuestModuleFailure>();
            registrationFailure.Which.Code.Should().Be("registration.invalid");

            var shim = new GuestModuleShim(
                Manifest,
                session,
                new GuestRegistrationResult(snapshot, new Dictionary<string, GameStatus>()));
            var builder = new CapturingModuleConfiguration(services);
            FluentActions.Invoking(() => shim.Configure(builder))
                .Should().Throw<InvalidOperationException>();
        }
    }

    [Fact]
    public async Task SessionValidatesMalformedWorkerExtensionResults()
    {
        using var temp = new TempRoot();
        var state = Path.Combine(temp.Root, "state");
        Directory.CreateDirectory(state);
        var context = Context();
        var description = Description(state);

        var invalidDescription = FailureDispatcher.Success(
            JsonSerializer.SerializeToElement(new
            {
                executable = string.Empty,
                arguments = Array.Empty<string>(),
                workingArea = state,
                areas = new Dictionary<string, string>(),
                secrets = new Dictionary<string, string>(),
                ownership = ProcessOwnership.Platform.ToString(),
                caveat = (string?)null,
            }));
        var invalidSession = CreateSession(Manifest, temp, invalidDescription, null);
        var invalid = await FluentActions.Awaiting(() => invalidSession.ExtendLaunchExtensionAsync(
                0,
                context,
                description,
                CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        invalid.Which.Code.Should().Be("guest.invalid-result");

        var extraMember = FailureDispatcher.Success(
            JsonSerializer.SerializeToElement(new
            {
                executable = Path.Combine(state, "game"),
                arguments = Array.Empty<string>(),
                workingArea = state,
                areas = new Dictionary<string, string>(),
                secrets = new Dictionary<string, string>(),
                ownership = ProcessOwnership.Platform.ToString(),
                caveat = (string?)null,
                id = "other-extension",
            }));
        var extraSession = CreateSession(Manifest, temp, extraMember, null);
        var extra = await FluentActions.Awaiting(() => extraSession.ExtendLaunchExtensionAsync(
                0,
                context,
                description,
                CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        extra.Which.Code.Should().Be("guest.invalid-result");

        var falsePrepare = CreateSession(Manifest, temp, FailureDispatcher.Success(
            JsonSerializer.SerializeToElement(false)), null);
        var prepare = await FluentActions.Awaiting(() => falsePrepare.PrepareLaunchExtensionAsync(
                0,
                context,
                description,
                CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        prepare.Which.Code.Should().Be("guest.invalid-result");

        var notFound = CreateSession(Manifest, temp, FailureDispatcher.Failure(
            "launch-extension.not-found",
            "Launch extension 0 is not registered."), null);
        var notFoundFailure = await FluentActions.Awaiting(() => notFound.ExtendLaunchExtensionAsync(
                0,
                context,
                description,
                CancellationToken.None))
            .Should().ThrowAsync<GuestModuleFailure>();
        notFoundFailure.Which.Code.Should().Be("launch-extension.not-found");
    }

    private static LaunchExtensionContext Context(string subjectId = "one") =>
        new(
            new LaunchExtensionTarget("eco:fixture", "eco"),
            new EntityRef("eco:fixture", subjectId),
            new LaunchRequest(Arguments: ["--requested"]),
            "eco:fixture");

    private static LaunchDescription Description(string root) =>
        new(
            Path.Combine(root, "game"),
            ["--start"],
            root,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            "base");

    private static GuestRegistrationSnapshot Snapshot(
        params GuestLaunchExtensionSummary[] extensions) =>
        SnapshotWith(launchExtensionsExplicitNull: false, extensions);

    private static GuestRegistrationSnapshot SnapshotWith(
        bool launchExtensionsExplicitNull,
        params GuestLaunchExtensionSummary[] extensions) =>
        new(
            ModuleId,
            [],
            [],
            [],
            [],
            [])
        {
            LaunchExtensions = launchExtensionsExplicitNull ? null! : extensions,
        };

    private static GuestBootstrapConfig Bootstrap(TempRoot temp)
    {
        var state = Path.Combine(temp.Root, "state");
        var cache = Path.Combine(temp.Root, "cache");
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(cache);
        return new GuestBootstrapConfig
        {
            ModuleId = ModuleId,
            ModulePath = AppContext.BaseDirectory,
            Assembly = FixtureAssembly,
            Entry = Entry,
            StateRoot = state,
            CacheRoot = cache,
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
    }

    private static GuestModuleSession CreateSession(
        ModuleManifest manifest,
        TempRoot temp,
        ISandboxModuleDispatcher dispatcher,
        ModuleServices? services)
    {
        var state = Path.Combine(temp.Root, "state");
        var cache = Path.Combine(temp.Root, "cache");
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(cache);
        var grants = new ModuleSandboxGrants(
            [new SandboxStorageGrant("state", 1 << 20)],
            [],
            [new SandboxRootGrant("var", "runtime", "read")],
            [],
            [],
            [],
            [],
            []);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["var"] = "/var",
        };
        var resolvedWritableRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["state"] = state,
        };
        var launch = new SandboxGuestModule(
            manifest.Id,
            AppContext.BaseDirectory,
            manifest.Assembly,
            manifest.Entry,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            [state]);
        services ??= new ModuleServices();
        if (services.Find<DynamicCommandSourceRegistry>() is null)
            services.Provide(new DynamicCommandSourceRegistry());
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false,
            moduleId: manifest.Id,
            resolvedWritableRoots: resolvedWritableRoots,
            writableRoots: [state]);
        return new GuestModuleSession(
            manifest,
            Bootstrap(temp),
            launch,
            dispatcher,
            "Signed",
            bridge);
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Root = Directory.CreateTempSubdirectory("rook-guest-launch-extension-").FullName;
        }

        public string Root { get; }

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

    private sealed class CapturingModuleConfiguration(ModuleServices services) : IModuleConfiguration
    {
        public ModuleServices Services { get; } = services;

        public List<ILaunchExtension> LaunchExtensions { get; } = [];

        public void AddGame(IGameStatus game)
        {
        }

        public void AddAccountProvider(IAccountProvider provider)
        {
        }

        public void AddShareGame(IShareGame game)
        {
        }

        public void AddContentSortProvider(IContentSortProvider provider)
        {
        }

        public void AddLaunchExtension(ILaunchExtension extension) =>
            LaunchExtensions.Add(extension);

        public void AddPlugin(PluginId id, IPlugin plugin)
        {
        }

        public void AddDoctorProbe(IDoctorProbe probe)
        {
        }

        public void Attach(PluginId plugin, IPluginAttachment attachment)
        {
        }

        public void AddDaemonHandler(
            string kind,
            Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
        {
        }
    }

    private sealed class RegistrationDispatcher(GuestRegistrationSnapshot snapshot)
        : ISandboxModuleDispatcher
    {
        public Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            var value = JsonSerializer.SerializeToElement(
                new Dictionary<string, object?>
                {
                    ["registration"] = snapshot,
                    ["statuses"] = Array.Empty<object>(),
                },
                GuestModuleSession.JsonOptions);
            return Task.FromResult(SandboxModuleDispatchResult.Completed(
                GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value))));
        }
    }

    private sealed class FailureDispatcher(GuestHostCallReply reply) : ISandboxModuleDispatcher
    {
        public static FailureDispatcher Success(JsonElement value) =>
            new(new GuestHostCallReply(true, value));

        public static FailureDispatcher Failure(string code, string message) =>
            new(new GuestHostCallReply(false, null, code, message));

        public Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct) =>
            Task.FromResult(SandboxModuleDispatchResult.Completed(
                GuestHostReplyCodec.Serialize(reply)));
    }

    /// <summary>Runs the real guest runtime in-process for each dispatch while preserving the
    /// framed host-call protocol.</summary>
    private sealed class InProcessGuestDispatcher : ISandboxModuleDispatcher
    {
        private readonly List<string> _operations = [];

        public int DispatchCount { get; private set; }

        public IReadOnlyList<string> Operations => _operations;

        public JsonElement? LastSpec { get; private set; }

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            DispatchCount++;
            _operations.Add(request.Operation);
            if (request.Guest is null)
                return SandboxModuleDispatchResult.Refused("guest.missing", "no guest launch");
            if (request.HostCallHandler is null)
                return SandboxModuleDispatchResult.Refused("host.calls-missing", "no host calls");

            var transport = new Transport(request.HostCallHandler, ct);
            var bootstrapEnvelope = await transport.CallAsync("guest.bootstrap", null, "{}", ct);
            var bootstrapReply = GuestHostReplyCodec.Parse(bootstrapEnvelope);
            if (!bootstrapReply.Ok || bootstrapReply.Value is not { } bootstrapValue)
            {
                return SandboxModuleDispatchResult.Refused(
                    bootstrapReply.ErrorCode ?? "bootstrap.failed",
                    bootstrapReply.ErrorMessage ?? "bootstrap failed");
            }

            await using var runtime = await GuestModuleRuntime.StartAsync(
                bootstrapValue.GetRawText(),
                transport,
                ct);
            var invokeEnvelope = await transport.CallAsync("guest.invoke", null, "{}", ct);
            var invokeReply = GuestHostReplyCodec.Parse(invokeEnvelope);
            if (!invokeReply.Ok || invokeReply.Value is not { } spec)
            {
                return SandboxModuleDispatchResult.Refused(
                    invokeReply.ErrorCode ?? "invoke.failed",
                    invokeReply.ErrorMessage ?? "invoke failed");
            }
            LastSpec = spec.Clone();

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
                        statuses.Add(JsonSerializer.SerializeToElement(
                            status,
                            GuestModuleSession.JsonOptions));
                    }

                    var value = JsonSerializer.SerializeToElement(
                        new Dictionary<string, object?>
                        {
                            ["registration"] = snapshot,
                            ["statuses"] = statuses,
                        },
                        GuestModuleSession.JsonOptions);
                    return SandboxModuleDispatchResult.Completed(
                        GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value)));
                }
                case "launch-extension":
                    return SandboxModuleDispatchResult.Completed(
                        await runtime.InvokeLaunchExtensionJsonAsync(
                            spec.GetProperty("request").GetRawText(),
                            ct));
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
