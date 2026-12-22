using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Host;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Sharing;
using Re.Sandbox.Guest;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class GuestExtensionPointBridgeTests
{
    private const string FixtureAssembly = "Re.Sandbox.Guest.Fixture.dll";
    private const string ModuleId = "fixture-extension-points";
    private const string ModuleEntry = "Re.Sandbox.Guest.Fixture.ExtensionPointFixtureModule";
    private const string GuestPoint = "fixture/extensions@1";
    private const string HostPoint = "fixture/host-point@1";

    [Fact]
    public async Task HostReplay_ResolvesGuestContractPointAndInvokesFreshWorkers()
    {
        using var temp = new TempDirectory();
        var dispatcher = new InProcessExtensionDispatcher();
        var (host, _, registration, _, _) = await BuildHostAsync(temp, dispatcher);

        registration.Snapshot.Plugins.Should().ContainSingle();
        var guestPoint = host.ExtensionContracts.Resolve(new ExtensionPointId(GuestPoint));
        guestPoint.Contract.Should().Be(
            new ExtensionPointContract(new ExtensionPointId(GuestPoint), "fixture/extension-contract@1", 1, "sha256-fixture"));
        guestPoint.Operations.Should().Equal("plan", "echo", "fail", "invalid", "oversize");
        guestPoint.Status.Should().Be(ExtensionPointStatus.Ready);
        guestPoint.Contributions.Should().HaveCount(2);
        guestPoint.Contributions[0].Source.Should().Be(new PluginId("fixture.extensions"));
        guestPoint.Contributions[0].Meta.Id.Should().Be("guest-planner");
        guestPoint.Contributions[0].Meta.Priority.Should().Be(10);
        guestPoint.Contributions[0].ContributionId.Should().Be(
            ExtensionContractRules.ContributionId(new PluginId("fixture.extensions"), "guest-planner"));
        guestPoint.Contributions[0].Descriptor.Should()
            .Be("""{"name":"fixture.guest-planner","kind":"planner"}""");
        guestPoint.Contributions[1].Meta.Id.Should().Be("guest-secondary");

        var planner = guestPoint.Contributions[0].ContributionId;
        var first = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(GuestPoint),
            planner,
            "plan",
            JsonSerializer.SerializeToUtf8Bytes(new { value = 5 }));
        first.Ok.Should().BeTrue();
        using (var document = JsonDocument.Parse(first.Value))
        {
            document.RootElement.GetProperty("operation").GetString().Should().Be("plan");
            document.RootElement.GetProperty("value").GetInt32().Should().Be(10);
            document.RootElement.GetProperty("invocation").GetInt32().Should().Be(1);
        }

        var second = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(GuestPoint),
            planner,
            "plan",
            JsonSerializer.SerializeToUtf8Bytes(new { value = 6 }));
        second.Ok.Should().BeTrue();
        using (var document = JsonDocument.Parse(second.Value))
        {
            document.RootElement.GetProperty("value").GetInt32().Should().Be(12);
            document.RootElement.GetProperty("invocation").GetInt32()
                .Should().Be(1, "each provider operation runs in a fresh worker reconstructed from the snapshot");
        }
        dispatcher.Specs.Count(spec => spec == "extension-operation").Should().Be(2);

        var dispatches = dispatcher.Specs.Count;
        var malformed = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(GuestPoint),
            planner,
            "plan",
            Encoding.UTF8.GetBytes("{bad"));
        malformed.Ok.Should().BeFalse();
        malformed.ErrorCode.Should().Be("extension.request-invalid");
        dispatcher.Specs.Count.Should().Be(dispatches, "the host refuses malformed input before dispatch");

        var unknown = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(GuestPoint),
            "fixture.extensions/missing",
            "plan",
            JsonSerializer.SerializeToUtf8Bytes(new { value = 1 }));
        unknown.Ok.Should().BeFalse();
        unknown.ErrorCode.Should().Be("extension.contribution-unknown");

        var failed = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(GuestPoint), planner, "fail", JsonSerializer.SerializeToUtf8Bytes(new { }));
        failed.Ok.Should().BeFalse();
        failed.ErrorCode.Should().Be("fixture.operation-failed");

        var invalid = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(GuestPoint), planner, "invalid", JsonSerializer.SerializeToUtf8Bytes(new { }));
        invalid.Ok.Should().BeFalse();
        invalid.ErrorCode.Should().Be("extension.reply-invalid");

        var oversize = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(GuestPoint), planner, "oversize", JsonSerializer.SerializeToUtf8Bytes(new { }));
        oversize.Ok.Should().BeFalse();
        oversize.ErrorCode.Should().Be("extension.reply-too-large");
    }

    [Fact]
    public async Task HostPoint_AcceptsGuestContributionAndInProcessConsumerInvokesIt()
    {
        using var temp = new TempDirectory();
        var dispatcher = new InProcessExtensionDispatcher();
        var (host, _, _, _, _) = await BuildHostAsync(temp, dispatcher);

        var point = host.ExtensionContracts.Resolve(new ExtensionPointId(HostPoint));
        point.Status.Should().Be(ExtensionPointStatus.Ready);
        point.Contributions.Select(contribution => contribution.Meta.Id)
            .Should().Equal("in-process-provider", "guest-provider");
        point.Contributions[0].Source.Should().Be(new PluginId("host.provider"));
        point.Contributions[1].Source.Should().Be(new PluginId("fixture.extensions"));
        point.Contributions[1].ContributionId.Should().Be(
            ExtensionContractRules.ContributionId(new PluginId("fixture.extensions"), "guest-provider"));

        var inProcess = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(HostPoint),
            point.Contributions[0].ContributionId,
            "value",
            JsonSerializer.SerializeToUtf8Bytes(new { value = 3 }));
        inProcess.Ok.Should().BeTrue();
        using (var document = JsonDocument.Parse(inProcess.Value))
            document.RootElement.GetProperty("provider").GetString().Should().Be("in-process");
        dispatcher.Specs.Should().NotContain("extension-operation");

        var guest = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(HostPoint),
            point.Contributions[1].ContributionId,
            "value",
            JsonSerializer.SerializeToUtf8Bytes(new { value = 7 }));
        guest.Ok.Should().BeTrue();
        using (var document = JsonDocument.Parse(guest.Value))
        {
            document.RootElement.GetProperty("operation").GetString().Should().Be("value");
            document.RootElement.GetProperty("value").GetInt32().Should().Be(14);
            document.RootElement.GetProperty("invocation").GetInt32().Should().Be(1);
        }
        dispatcher.Specs.Count(spec => spec == "extension-operation").Should().Be(1);

        var guestAgain = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(HostPoint),
            point.Contributions[1].ContributionId,
            "value",
            JsonSerializer.SerializeToUtf8Bytes(new { value = 8 }));
        guestAgain.Ok.Should().BeTrue();
        using (var document = JsonDocument.Parse(guestAgain.Value))
            document.RootElement.GetProperty("invocation").GetInt32().Should().Be(1);
        dispatcher.Specs.Count(spec => spec == "extension-operation").Should().Be(2);
    }

    [Fact]
    public async Task GuestCommand_UsesHostBrokerToInvokeInProcessAndGuestProviders()
    {
        using var temp = new TempDirectory();
        var dispatcher = new InProcessExtensionDispatcher();
        var (host, services, _, _, _) = await BuildHostAsync(temp, dispatcher);
        var source = services.Require<DynamicCommandSourceRegistry>().Sources
            .Should().ContainSingle().Subject;

        var guestResult = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-extensions.probe",
            new Dictionary<string, object?>
            {
                ["point"] = GuestPoint,
                ["contribution"] = "",
                ["operation"] = "plan",
                ["value"] = 4,
            },
            [],
            MachineReadable: true));
        var guestProduct = guestResult.Should().BeOfType<ProductCommandResult>().Subject;
        guestProduct.Succeeded.Should().BeTrue(guestProduct.Error?.Message);
        guestProduct.Fields.Should().Contain(field =>
            field.Label == "Response" && field.Value!.Contains("\"value\":8", StringComparison.Ordinal));

        var inProcessResult = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-extensions.probe",
            new Dictionary<string, object?>
            {
                ["point"] = HostPoint,
                ["contribution"] = "host.provider/in-process-provider",
                ["operation"] = "value",
                ["value"] = 3,
            },
            [],
            MachineReadable: true));
        var inProcessProduct = inProcessResult.Should().BeOfType<ProductCommandResult>().Subject;
        inProcessProduct.Succeeded.Should().BeTrue(inProcessProduct.Error?.Message);
        inProcessProduct.Fields.Should().Contain(field =>
            field.Label == "Response" && field.Value!.Contains("in-process", StringComparison.Ordinal));

        var guestProviderResult = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-extensions.probe",
            new Dictionary<string, object?>
            {
                ["point"] = HostPoint,
                ["contribution"] = "fixture.extensions/guest-provider",
                ["operation"] = "value",
                ["value"] = 9,
            },
            [],
            MachineReadable: true));
        var guestProviderProduct = guestProviderResult.Should().BeOfType<ProductCommandResult>().Subject;
        guestProviderProduct.Succeeded.Should().BeTrue(guestProviderProduct.Error?.Message);
        guestProviderProduct.Fields.Should().Contain(field =>
            field.Label == "Response" && field.Value!.Contains("\"value\":18", StringComparison.Ordinal));

        var crossPoint = await source.ExecuteAsync(new DynamicCommandInvocation(
            "re.product/fixture-extensions.probe",
            new Dictionary<string, object?>
            {
                ["point"] = GuestPoint,
                ["contribution"] = "fixture.extensions/guest-provider",
                ["operation"] = "plan",
                ["value"] = 1,
            },
            [],
            MachineReadable: true));
        var crossProduct = crossPoint.Should().BeOfType<ProductCommandResult>().Subject;
        crossProduct.Succeeded.Should().BeFalse();
        crossProduct.Error!.Code.Should().Be("extension.contribution-unknown");

        host.ExtensionContracts.Resolve(new ExtensionPointId(HostPoint)).Status
            .Should().Be(ExtensionPointStatus.Ready);
    }

    [Fact]
    public async Task GuestConsumer_InProcessProviderHandler_RunsWithCallerOperationScope()
    {
        using var temp = new TempDirectory();
        var readRoot = Path.Combine(temp.Root, "read");
        var writeRoot = Path.Combine(temp.Root, "write");
        var stateRoot = Path.Combine(temp.Root, "state-scope");
        var outsideRoot = Path.Combine(temp.Root, "outside");
        Directory.CreateDirectory(readRoot);
        Directory.CreateDirectory(writeRoot);
        Directory.CreateDirectory(stateRoot);
        Directory.CreateDirectory(outsideRoot);
        var readFile = Path.Combine(readRoot, "read.txt");
        File.WriteAllText(readFile, "read");
        var outsideFile = Path.Combine(outsideRoot, "outside.txt");
        File.WriteAllText(outsideFile, "outside");
        var escapeLink = Path.Combine(readRoot, "escape.txt");
        File.CreateSymbolicLink(escapeLink, outsideFile);

        var grants = new ModuleSandboxGrants(
            [],
            [],
            [
                new SandboxRootGrant("read", "runtime", "read"),
                new SandboxRootGrant("write", "runtime", "write"),
            ],
            [],
            [],
            [],
            [],
            []);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["read"] = readRoot,
            ["write"] = writeRoot,
        };
        var resolvedWritableRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["state"] = stateRoot,
        };
        var dispatcher = new InProcessExtensionDispatcher();
        var (host, services, _, _, _) = await BuildHostAsync(
            temp,
            dispatcher,
            new HostPointProviderPlugin(),
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            ImmutableArray.Create(stateRoot));
        var source = services.Require<DynamicCommandSourceRegistry>().Sources
            .Should().ContainSingle().Subject;

        async Task<ProductCommandResult> RunAsync(string operation, string? path = null)
        {
            var values = new Dictionary<string, object?>
            {
                ["point"] = HostPoint,
                ["contribution"] = "host.provider/in-process-provider",
                ["operation"] = operation,
                ["value"] = 1,
            };
            if (path is not null)
                values["path"] = path;
            var result = await source.ExecuteAsync(new DynamicCommandInvocation(
                "re.product/fixture-extensions.probe",
                values,
                [],
                MachineReadable: true));
            return result.Should().BeOfType<ProductCommandResult>().Subject;
        }

        var readable = await RunAsync("readable-file", readFile);
        readable.Succeeded.Should().BeTrue(readable.Error?.Message);
        using (var document = JsonDocument.Parse(ResponseJson(readable)))
        {
            document.RootElement.GetProperty("scopePresent").GetBoolean().Should().BeTrue();
            document.RootElement.GetProperty("resolved").GetString()
                .Should().Be(Path.GetFullPath(readFile));
        }
        ExtensionOperationScope.Current.Should().BeNull();

        var outside = await RunAsync("readable-file", outsideFile);
        outside.Succeeded.Should().BeFalse();
        outside.Error!.Code.Should().Be("fixture.scope-denied");
        ExtensionOperationScope.Current.Should().BeNull();

        var escaped = await RunAsync("readable-file", escapeLink);
        escaped.Succeeded.Should().BeFalse();
        escaped.Error!.Code.Should().Be("fixture.scope-denied");

        var stateTarget = Path.Combine(stateRoot, "nested", "state.bin");
        var stateWrite = await RunAsync("writable-file", stateTarget);
        stateWrite.Succeeded.Should().BeTrue(stateWrite.Error?.Message);
        using (var document = JsonDocument.Parse(ResponseJson(stateWrite)))
        {
            document.RootElement.GetProperty("scopePresent").GetBoolean().Should().BeTrue();
            document.RootElement.GetProperty("resolved").GetString()
                .Should().Be(Path.GetFullPath(stateTarget));
        }
        Directory.Exists(Path.GetDirectoryName(stateTarget)!).Should().BeFalse(
            "resolving a writable target must not create directories");

        var writeTarget = Path.Combine(writeRoot, "new", "out.txt");
        var writeResult = await RunAsync("writable-file", writeTarget);
        writeResult.Succeeded.Should().BeTrue(writeResult.Error?.Message);
        using (var document = JsonDocument.Parse(ResponseJson(writeResult)))
        {
            document.RootElement.GetProperty("resolved").GetString()
                .Should().Be(Path.GetFullPath(writeTarget));
        }

        var readOnlyTarget = Path.Combine(readRoot, "refused.txt");
        var readOnlyWrite = await RunAsync("writable-file", readOnlyTarget);
        readOnlyWrite.Succeeded.Should().BeFalse();
        readOnlyWrite.Error!.Code.Should().Be("fixture.scope-denied");

        var outer = new GuestExtensionOperationPathScope([readRoot], [writeRoot]);
        using (ExtensionOperationScope.Enter(outer))
        {
            ExtensionOperationScope.Current.Should().BeSameAs(outer);
            var nested = await RunAsync("readable-file", readFile);
            nested.Succeeded.Should().BeTrue(nested.Error?.Message);
            ExtensionOperationScope.Current.Should().BeSameAs(outer);
        }
        ExtensionOperationScope.Current.Should().BeNull();

        host.ExtensionContracts.Resolve(new ExtensionPointId(HostPoint)).Status
            .Should().Be(ExtensionPointStatus.Ready);
    }

    [Fact]
    public async Task InProcessConsumer_InvokesProviderWithNullOperationScope()
    {
        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(
            new PluginId("host.owner"),
            new HostContractOwnerPlugin(),
            TrustLevel.Trusted);
        host.AddPlugin(
            new PluginId("host.provider"),
            new HostPointProviderPlugin(),
            TrustLevel.Trusted);
        await host.BuildAsync();

        var reply = await host.ExtensionContracts.InvokeAsync(
            new ExtensionPointId(HostPoint),
            "host.provider/in-process-provider",
            "current",
            JsonSerializer.SerializeToUtf8Bytes(new { path = "/tmp/trusted" }));
        reply.Ok.Should().BeTrue();
        using var document = JsonDocument.Parse(reply.Value);
        document.RootElement.GetProperty("scopePresent").GetBoolean().Should().BeFalse();
        ExtensionOperationScope.Current.Should().BeNull();
    }

    private static string ResponseJson(ProductCommandResult result) =>
        result.Fields.Should().ContainSingle(field => field.Label == "Response").Subject.Value!;

    private static Task<(
        PluginHost Host,
        ModuleServices Services,
        GuestRegistrationResult Registration,
        GuestModuleSession Session,
        GuestModuleShim Shim)> BuildHostAsync(
        TempDirectory temp,
        InProcessExtensionDispatcher dispatcher) =>
        BuildHostAsync(
            temp,
            dispatcher,
            new HostPointProviderPlugin(),
            ModuleSandboxGrants.Empty,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            ImmutableArray<string>.Empty);

    private static async Task<(
        PluginHost Host,
        ModuleServices Services,
        GuestRegistrationResult Registration,
        GuestModuleSession Session,
        GuestModuleShim Shim)> BuildHostAsync(
        TempDirectory temp,
        InProcessExtensionDispatcher dispatcher,
        HostPointProviderPlugin provider,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots,
        ImmutableArray<string> hostWritableRoots)
    {
        var manifest = new ModuleManifest
        {
            Id = ModuleId,
            Assembly = FixtureAssembly,
            Entry = ModuleEntry,
            Version = "1.0.0",
            SchemaVersion = ModuleManifest.CurrentSchemaVersion,
            Kind = ModuleKinds.Extension,
            Contributes = new ModuleContributions(CommandRoots: ["fixture-extensions"]),
        };
        var services = new ModuleServices();
        services.Provide(new DynamicCommandSourceRegistry());
        var session = CreateSession(
            manifest,
            temp.Root,
            dispatcher,
            services,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            hostWritableRoots);
        var registration = await session.RegisterAsync(CancellationToken.None);
        var shim = new GuestModuleShim(manifest, session, registration);

        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        host.AddPlugin(
            new PluginId("host.owner"),
            new HostContractOwnerPlugin(),
            TrustLevel.Trusted);
        host.AddPlugin(
            new PluginId("host.provider"),
            provider,
            TrustLevel.Trusted);

        var capture = new CapturingModuleConfiguration(services);
        shim.Configure(capture);
        var origin = new ModuleOrigin(
            manifest.Id,
            manifest.Version,
            manifest.SchemaVersion,
            "fixture-generation",
            temp.Root,
            "Signed");
        foreach (var (id, plugin) in capture.Plugins)
            host.AddPlugin(id, plugin, TrustLevel.Signed, origin);
        await host.BuildAsync();
        return (host, services, registration, session, shim);
    }

    private sealed class HostContractOwnerPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    new ExtensionPointContract(
                        new ExtensionPointId(HostPoint),
                        "fixture/host-contract@1",
                        Version: 1,
                        Digest: "sha256-host"),
                    [
                        "value",
                        "echo",
                        "current",
                        "readable-file",
                        "readable-directory",
                        "writable-file",
                        "writable-directory",
                    ]),
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.Priority,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.Serializable));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class HostPointProviderPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.Contribute(
                new ExtensionPointId(HostPoint),
                new ExtensionContractContribution(
                    """{"name":"fixture.in-process-provider"}""",
                    (operation, request, ct) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        using var document = JsonDocument.Parse(request);
                        if (IsScopeProbe(operation))
                            return ValueTask.FromResult(ProbeScope(operation, document.RootElement));
                        var value = document.RootElement.TryGetProperty("value", out var element)
                            && element.TryGetInt32(out var parsed)
                                ? parsed
                                : 0;
                        return ValueTask.FromResult(ExtensionOperationReply.Success(
                            JsonSerializer.SerializeToUtf8Bytes(new
                            {
                                provider = "in-process",
                                operation,
                                value,
                            })));
                    }),
                new ContributionMeta(Priority: 20, Description: "In-process provider")
                {
                    Id = "in-process-provider",
                });

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

        private static bool IsScopeProbe(string operation) =>
            operation is "current"
                or "readable-file"
                or "readable-directory"
                or "writable-file"
                or "writable-directory";

        private static ExtensionOperationReply ProbeScope(string operation, JsonElement request)
        {
            var scope = ExtensionOperationScope.Current;
            if (string.Equals(operation, "current", StringComparison.Ordinal))
            {
                return ExtensionOperationReply.Success(
                    JsonSerializer.SerializeToUtf8Bytes(new { scopePresent = scope is not null }));
            }
            if (scope is null)
            {
                return ExtensionOperationReply.Failure(
                    "fixture.scope-missing", "No operation scope is active.");
            }
            var path = request.ValueKind == JsonValueKind.Object
                && request.TryGetProperty("path", out var pathElement)
                && pathElement.ValueKind == JsonValueKind.String
                    ? pathElement.GetString()
                    : null;
            if (string.IsNullOrEmpty(path))
            {
                return ExtensionOperationReply.Failure(
                    "fixture.scope-invalid", "The scope probe path is missing.");
            }
            string resolved;
            try
            {
                resolved = operation switch
                {
                    "readable-file" => scope.ResolveReadableFile(path),
                    "readable-directory" => scope.ResolveReadableDirectory(path),
                    "writable-file" => scope.ResolveWritableFile(path),
                    "writable-directory" => scope.ResolveWritableDirectory(path),
                    _ => throw new InvalidOperationException("unknown scope probe"),
                };
            }
            catch (UnauthorizedAccessException exception)
            {
                return ExtensionOperationReply.Failure(
                    "fixture.scope-denied", exception.Message);
            }
            catch (InvalidOperationException)
            {
                return ExtensionOperationReply.Failure(
                    "fixture.scope-invalid", "The scope probe operation is unknown.");
            }
            return ExtensionOperationReply.Success(JsonSerializer.SerializeToUtf8Bytes(new
            {
                scopePresent = true,
                resolved,
            }));
        }
    }

    private sealed class InProcessExtensionDispatcher : ISandboxModuleDispatcher
    {
        private readonly object _gate = new();
        private readonly List<string> _specs = [];

        internal IReadOnlyList<string> Specs
        {
            get
            {
                lock (_gate)
                    return [.. _specs];
            }
        }

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.Guest is null)
                return SandboxModuleDispatchResult.Refused("guest.missing", "no guest launch");
            if (request.HostCallHandler is null)
                return SandboxModuleDispatchResult.Refused("host.calls-missing", "no host calls");

            var transport = new Transport(request.HostCallHandler, ct);
            var bootstrapEnvelope = await transport.CallAsync("guest.bootstrap", null, "{}", ct);
            var bootstrapReply = GuestHostReplyCodec.Parse(bootstrapEnvelope);
            if (!bootstrapReply.Ok || bootstrapReply.Value is not { } bootstrapValue)
            {
                return SandboxModuleDispatchResult.Completed(ErrorEnvelope(
                    bootstrapReply.ErrorCode ?? "bootstrap.failed",
                    bootstrapReply.ErrorMessage ?? "bootstrap failed"));
            }

            GuestModuleRuntime runtime;
            try
            {
                runtime = await GuestModuleRuntime.StartAsync(
                    bootstrapValue.GetRawText(),
                    transport,
                    ct);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return SandboxModuleDispatchResult.Completed(ErrorEnvelope(
                    "bootstrap.failed",
                    exception.Message));
            }
            await using (runtime)
            {
                var invokeEnvelope = await transport.CallAsync("guest.invoke", null, "{}", ct);
                var invokeReply = GuestHostReplyCodec.Parse(invokeEnvelope);
                if (!invokeReply.Ok || invokeReply.Value is not { } spec)
                {
                    return SandboxModuleDispatchResult.Completed(ErrorEnvelope(
                        invokeReply.ErrorCode ?? "invoke.failed",
                        invokeReply.ErrorMessage ?? "invoke failed"));
                }
                if (!spec.TryGetProperty("kind", out var kindElement)
                    || kindElement.ValueKind != JsonValueKind.String)
                {
                    return SandboxModuleDispatchResult.Completed(
                        ErrorEnvelope("request.invalid", "invocation kind missing"));
                }
                var kind = kindElement.GetString()!;
                lock (_gate)
                    _specs.Add(kind);
                switch (kind)
                {
                    case "register":
                    {
                        var snapshotJson = runtime.GetRegistrationSnapshotJson();
                        using var snapshotDocument = JsonDocument.Parse(snapshotJson);
                        var snapshot = snapshotDocument.RootElement.Clone();
                        var value = JsonSerializer.SerializeToElement(
                            new Dictionary<string, object?>
                            {
                                ["registration"] = snapshot,
                                ["statuses"] = Array.Empty<object>(),
                            },
                            GuestModuleSession.JsonOptions);
                        return SandboxModuleDispatchResult.Completed(
                            GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value)));
                    }
                    case "extension-operation":
                    case "command":
                    {
                        if (!spec.TryGetProperty("request", out var requestElement)
                            || requestElement.ValueKind != JsonValueKind.Object)
                        {
                            return SandboxModuleDispatchResult.Completed(ErrorEnvelope(
                                "request.invalid", "invocation request missing"));
                        }
                        var terminal = kind == "extension-operation"
                            ? await runtime.InvokeExtensionOperationJsonAsync(
                                requestElement.GetRawText(), ct)
                            : await runtime.InvokeCommandJsonAsync(requestElement.GetRawText(), ct);
                        return SandboxModuleDispatchResult.Completed(terminal);
                    }
                    default:
                        return SandboxModuleDispatchResult.Refused(
                            "request.invalid", $"unknown guest invocation kind '{kind}'");
                }
            }
        }

        private static string ErrorEnvelope(string code, string message) =>
            GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, code, message));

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
                ct.ThrowIfCancellationRequested();
                operationToken.ThrowIfCancellationRequested();
                var outcome = await handler(
                    new SandboxHostCallRequest(operation, resourceId, arguments), ct);
                if (!outcome.Succeeded)
                    throw new InvalidOperationException(
                        $"host call '{operation}' failed: {outcome.Code} {outcome.Message}");
                return outcome.Value
                    ?? throw new InvalidOperationException(
                        $"host call '{operation}' returned no reply envelope");
            }
        }
    }

    private static ModuleManifest Manifest(string id, string entry) => new()
    {
        Id = id,
        Assembly = FixtureAssembly,
        Entry = entry,
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
        Kind = ModuleKinds.Extension,
        Contributes = new ModuleContributions(CommandRoots: ["fixture-extensions"]),
    };

    private static GuestBootstrapConfig Bootstrap(string root, string moduleId, string entry)
    {
        var state = Path.Combine(root, "state");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(cache);
        return new GuestBootstrapConfig
        {
            ModuleId = moduleId,
            ModulePath = AppContext.BaseDirectory,
            Assembly = FixtureAssembly,
            Entry = entry,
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
        string root,
        ISandboxModuleDispatcher dispatcher,
        ModuleServices services,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        IReadOnlyDictionary<string, string> resolvedWritableRoots,
        ImmutableArray<string> hostWritableRoots)
    {
        var bootstrap = Bootstrap(root, manifest.Id, manifest.Entry);
        var launch = new SandboxGuestModule(
            manifest.Id,
            AppContext.BaseDirectory,
            manifest.Assembly,
            manifest.Entry,
            grants,
            resolvedRoots,
            resolvedWritableRoots,
            hostWritableRoots);
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
        return new GuestModuleSession(manifest, bootstrap, launch, dispatcher, "Signed", bridge);
    }

    private sealed class CapturingModuleConfiguration(ModuleServices services)
        : IModuleConfiguration
    {
        public ModuleServices Services { get; } = services;

        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];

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

        public void AddPlugin(PluginId id, IPlugin plugin) => Plugins.Add((id, plugin));

        public void AddDoctorProbe(IDoctorProbe probe)
        {
        }

        public void AddDaemonHandler(
            string kind,
            Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
        {
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory() =>
            Root = Directory.CreateTempSubdirectory("rook-extension-bridge-").FullName;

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
}
