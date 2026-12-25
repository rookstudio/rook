using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

public sealed class GuestRegistrationTransferTests
{
    private static readonly ModuleManifest Manifest = new()
    {
        Id = "transfer-module",
        Assembly = "Transfer.dll",
        Entry = "Transfer.Entry",
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
    };

    [Fact]
    public async Task SessionRegistration_TransfersRichRegistrationOverCompressedEnvelopeAndChunks()
    {
        var compressible = Snapshot([.. Enumerable.Range(0, 96).Select(index =>
            new CommandDeclaration(
                new CommandId($"transfer.plugin/command{index}"),
                $"Summary {index}",
                Stability.Stable,
                [],
                Description: new string('r', 1200)))]);
        var compressibleDispatcher = new TransferDispatcher(compressible);
        var compressibleSession = CreateSession(compressibleDispatcher);
        var compressibleResult = await compressibleSession.RegisterAsync(default);
        compressibleDispatcher.UsedInline.Should().BeTrue();
        compressibleDispatcher.UsedChunks.Should().BeFalse();
        compressibleDispatcher.HostCallArguments.Should().BeEmpty();
        compressibleResult.Snapshot.Plugins.Should().ContainSingle()
            .Which.Commands.Should().HaveCount(96);

        var random = new Random(42);
        var incompressible = Snapshot([.. Enumerable.Range(0, 96).Select(index =>
        {
            var payload = new byte[900];
            random.NextBytes(payload);
            return new CommandDeclaration(
                new CommandId($"transfer.plugin/command{index}"),
                $"Summary {index}",
                Stability.Stable,
                [],
                Description: Convert.ToBase64String(payload));
        })]);
        var dispatcher = new TransferDispatcher(incompressible);
        var session = CreateSession(dispatcher);
        var result = await session.RegisterAsync(default);
        dispatcher.UsedInline.Should().BeFalse();
        dispatcher.UsedChunks.Should().BeTrue();
        dispatcher.HostCallArguments.Should().NotBeEmpty();
        dispatcher.HostCallArguments.Should().OnlyContain(
            arguments => Encoding.UTF8.GetByteCount(arguments) <= GuestHostReplyCodec.MaxRequestBytes);
        dispatcher.Operations.Should().Contain(GuestRegistrationTransport.ChunkOperation);
        result.Snapshot.Plugins.Should().ContainSingle()
            .Which.Commands.Should().HaveCount(96);
        result.Snapshot.Plugins[0].Commands[0].Description
            .Should().Be(incompressible.Plugins[0].Commands[0].Description);
        result.Snapshot.Plugins[0].Commands[^1].Description
            .Should().Be(incompressible.Plugins[0].Commands[^1].Description);
    }

    [Fact]
    public async Task RegistrationTransport_RejectsValueBeyondRegistrationBound()
    {
        var transport = new CountingTransport();
        var bytes = new byte[GuestRegistrationTransport.MaxRegistrationBytes + 1];
        var failure = await FluentActions.Awaiting(
                () => GuestRegistrationTransport.StageAsync(transport, bytes).AsTask())
            .Should().ThrowAsync<GuestHostCallException>();
        failure.Which.ErrorCode.Should().Be("result.too-large");
        transport.Calls.Should().Be(0);
    }

    private static GuestRegistrationSnapshot Snapshot(IReadOnlyList<CommandDeclaration> commands) =>
        new(
            Manifest.Id,
            [],
            [],
            [new GuestPluginSnapshot("transfer.plugin", PluginState.Active, TrustLevel.Signed, commands)],
            [],
            []);

    private static GuestModuleSession CreateSession(TransferDispatcher dispatcher)
    {
        var state = Path.Combine(Path.GetTempPath(), "rook-transfer-state-" + Guid.NewGuid().ToString("N"));
        var cache = Path.Combine(Path.GetTempPath(), "rook-transfer-cache-" + Guid.NewGuid().ToString("N"));
        var bootstrap = new GuestBootstrapConfig
        {
            ModuleId = Manifest.Id,
            ModulePath = AppContext.BaseDirectory,
            Assembly = Manifest.Assembly,
            Entry = Manifest.Entry,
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
        var grants = new ModuleSandboxGrants(
            [],
            [],
            [new SandboxRootGrant("tmp", "runtime", "read")],
            [],
            [],
            [],
            [],
            []);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tmp"] = "/tmp",
        };
        var launch = new SandboxGuestModule(
            Manifest.Id,
            AppContext.BaseDirectory,
            Manifest.Assembly,
            Manifest.Entry,
            grants,
            resolvedRoots,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ImmutableArray<string>.Empty);
        var services = new ModuleServices();
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
        return new GuestModuleSession(Manifest, bootstrap, launch, dispatcher, "Signed", bridge);
    }

    private sealed class TransferDispatcher(GuestRegistrationSnapshot snapshot)
        : ISandboxModuleDispatcher
    {
        public List<string> Operations { get; } = [];

        public List<string> HostCallArguments { get; } = [];

        public bool UsedInline { get; private set; }

        public bool UsedChunks { get; private set; }

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            Operations.Add(request.Operation);
            if (request.HostCallHandler is null)
                return SandboxModuleDispatchResult.Refused("host.calls-missing", "no host calls");

            var value = JsonSerializer.SerializeToElement(
                new { registration = snapshot, statuses = Array.Empty<object>() },
                GuestModuleSession.JsonOptions);
            if (GuestRegistrationTransport.TryEncodeInline(
                    value,
                    out var inlineReply,
                    out var bytes))
            {
                UsedInline = true;
                return SandboxModuleDispatchResult.Completed(inlineReply);
            }
            if (bytes is null)
            {
                return SandboxModuleDispatchResult.Refused(
                    "result.too-large",
                    "Registration result exceeds the bounded registration size.");
            }

            UsedChunks = true;
            var transport = new DispatcherTransport(
                request.HostCallHandler,
                ct,
                Operations,
                HostCallArguments);
            var staged = await GuestRegistrationTransport.StageAsync(transport, bytes, ct)
                .ConfigureAwait(false);
            var marker = JsonSerializer.SerializeToElement(staged, GuestModuleSession.JsonOptions);
            return SandboxModuleDispatchResult.Completed(
                GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, marker)));
        }
    }

    private sealed class DispatcherTransport(
        SandboxHostCallHandler handler,
        CancellationToken operationToken,
        List<string> operationsLog,
        List<string> argumentsLog) : IGuestHostTransport
    {
        public async ValueTask<string> CallAsync(
            string operation,
            string? resourceId,
            string arguments,
            CancellationToken ct = default)
        {
            operationsLog.Add(operation);
            argumentsLog.Add(arguments);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(operationToken, ct);
            var outcome = await handler(
                    new SandboxHostCallRequest(operation, resourceId, arguments),
                    linked.Token)
                .ConfigureAwait(false);
            if (outcome.Succeeded)
                return outcome.Value ?? "{\"ok\":true}";
            return GuestHostReplyCodec.Serialize(new GuestHostCallReply(
                false,
                null,
                outcome.Code ?? "host.call-failed",
                outcome.Message ?? "Host call failed."));
        }
    }

    private sealed class CountingTransport : IGuestHostTransport
    {
        public int Calls { get; private set; }

        public ValueTask<string> CallAsync(
            string operation,
            string? resourceId,
            string arguments,
            CancellationToken ct = default)
        {
            Calls++;
            return ValueTask.FromResult(
                GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, "unexpected", "unexpected")));
        }
    }
}
