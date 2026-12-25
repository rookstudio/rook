using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class ErrorMappingAndGuardTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Domain_error_codes_pass_through_redacted_as_sealed_api_exception()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            await connection.SendErrorAsync(
                correlation,
                new ApiError(
                    ApiErrorCodes.StaleCursor,
                    "The cursor is stale. token=secret-token",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["token"] = "secret-token",
                        ["expectedRevision"] = "5",
                    },
                    [new ApiDiagnostic("query.stale-cursor", ApiSeverity.Warning, "refresh")]),
                ct);
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.QueryOperationsAsync(new OperationsQuery()));

        error.GetType().Should().Be(typeof(ApiException));
        typeof(ApiException).IsSealed.Should().BeTrue();
        error.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);
        error.Message.Should().NotContain("secret-token");
        error.Error.Details!["token"].Should().Be("***");
        error.Error.Details!["expectedRevision"].Should().Be("5");
        error.Error.Diagnostics.Should().ContainSingle()
            .Which.Code.Should().Be("query.stale-cursor");
    }

    [Fact]
    public async Task Unavailable_endpoint_maps_to_typed_unavailable()
    {
        await using var daemon = new TestDaemon { Accepting = false };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync());

        error.GetType().Should().Be(typeof(ApiException));
        error.Error.Code.Should().Be(DaemonErrorCodes.Unavailable);
        error.Message.Should().NotContain(TestDaemon.TestToken);
    }

    [Fact]
    public async Task Unexpected_reply_type_maps_to_protocol_mismatch()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = (connection, call, correlation, ct) =>
            connection.SendReplyAsync(
                correlation, ClientTestData.SettingReply("theme", "dark"), ct);
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync());

        error.Error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
    }

    [Fact]
    public async Task Garbage_frame_after_handshake_maps_to_protocol_error_and_reconnects_later()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (connection.Id == 1)
            {
                await connection.WriteRawAsync(
                    Encoding.ASCII.GetBytes("GARBAGE-NOT-A-TYPED-DAEMON-FRAME"), ct);
                connection.Close();
                return;
            }
            if (call is GetSettingsCall)
            {
                await connection.SendReplyAsync(
                    correlation, ClientTestData.SettingsReply(), ct);
            }
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync());
        error.Error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);

        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);
        settings.CatalogGeneration.Should().Be("catalog-1");
        daemon.ConnectCount.Should().Be(2);
    }

    [Fact]
    public void Client_sources_are_aot_safe_and_free_of_forbidden_shapes()
    {
        var sources = ClientSources();
        sources.Should().NotBeEmpty();
        string[] forbidden =
        [
            "JsonElement",
            "JsonSerializerOptions",
            "JsonSerializer.",
            "payloadJson",
            "dataJson",
            "resultJson",
            "payload_json",
            "data_json",
            "Argv",
            "RunCommand",
            "StartCommand",
            "CommandEnvelope",
            "DaemonGateway",
            "DaemonServer",
            "OperationSessionHost",
            "OperationEventHub",
            "OperationLedger",
            "CommandSessionHost",
            "DaemonRecovery",
            "DaemonBackground",
            "LegacyDaemonWireHost",
            "IDaemonLauncher",
            "DaemonStartupLock",
            "Newtonsoft",
            "Spectre",
            "Avalonia",
            "Console.Write",
            "Debug.Write",
            "Trace.Write",
        ];
        foreach (var file in sources)
        {
            var name = Path.GetFileName(file);
            var text = File.ReadAllText(file);
            foreach (var token in forbidden)
            {
                text.Should().NotContain(token, "{0} must not contain {1}", name, token);
            }
            Regex.IsMatch(text, @"\b(?:argv|RunCommand|StartCommand)\b", RegexOptions.IgnoreCase)
                .Should().BeFalse("{0} must not carry argv command shapes", name);
            Regex.IsMatch(text, @":\s*ApiException\b").Should().BeFalse(
                "{0} must not subclass the sealed ApiException", name);
            Regex.IsMatch(text, @"class\s+ApiException\b").Should().BeFalse(
                "{0} must not define ApiException", name);
            Regex.IsMatch(text, @"^\s*(?:public|internal|private|protected)\s+[^\r\n;=]*?\b\w+Json\s*(?:\{|=>|;|,|\))",
                    RegexOptions.Multiline)
                .Should().BeFalse("{0} must not declare a *Json payload property", name);
            if (!string.Equals(name, "DaemonProcessLauncher.cs", StringComparison.Ordinal))
            {
                text.Should().NotContain("Process.Start");
                text.Should().NotContain("ProcessStartInfo");
            }
        }
    }

    [Fact]
    public void Every_daemon_call_type_is_classified_for_resync_guard()
    {
        var callTypes = typeof(DaemonCall).Assembly.GetTypes()
            .Where(type => typeof(DaemonCall).IsAssignableFrom(type)
                && type is { IsClass: true, IsAbstract: false })
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToArray();
        callTypes.Should().HaveCountGreaterThan(20);

        var mutating = new List<string>();
        foreach (var type in callTypes)
        {
            var call = (DaemonCall)RuntimeHelpers.GetUninitializedObject(type);
            Action classify = () => DaemonCallClassification.IsMutating(call);
            classify.Should().NotThrow(
                $"{type.Name} must be classified as mutating or read-only in DaemonCallClassification");
            if (DaemonCallClassification.IsMutating(call))
                mutating.Add(type.Name);
        }

        mutating.Should().BeEquivalentTo(new[]
        {
            nameof(SelectTargetCall),
            nameof(CreateTargetCall),
            nameof(DeleteTargetCall),
            nameof(CreateCheckpointCall),
            nameof(RestoreCheckpointCall),
            nameof(LaunchCall),
            nameof(ApplyContentCall),
            nameof(ApplyDeploymentCall),
            nameof(IngestDeploymentCall),
            nameof(PurgeDeploymentCall),
            nameof(ApplyPackCall),
            nameof(PinPackCall),
            nameof(RollbackPackCall),
            nameof(CheckContentUpdateCall),
            nameof(ApplyContentUpdateCall),
            nameof(StartLoginCall),
            nameof(RefreshAccountCall),
            nameof(RemoveAccountCall),
            nameof(SetContentEnabledCall),
            nameof(ReorderContentCall),
            nameof(SortContentCall),
            nameof(SetContentUpdatePolicyCall),
            nameof(SetAccountBindingCall),
            nameof(SetSettingCall),
            nameof(RenameLocalIdentityCall),
            nameof(InstallModuleCall),
            nameof(GrantModuleUnsandboxedCall),
            nameof(RevokeModuleUnsandboxedCall),
            nameof(EditSurfaceCall),
            nameof(InstallSurfacePackageCall),
            nameof(SubmitSurfaceFormCall),
            nameof(SubmitSurfaceExchangeCall),
        });
    }

    [Fact]
    public void Client_project_is_aot_compatible_and_references_only_protocol_and_product()
    {
        var projectPath = Path.Combine(
            RepoRoot(), "src", "Re.Daemon.Client", "Re.Daemon.Client.csproj");
        var project = File.ReadAllText(projectPath);
        project.Should().Contain("<IsAotCompatible>true</IsAotCompatible>");
        project.Should().Contain("<InternalsVisibleTo Include=\"Re.Daemon.Tests\" />");
        project.Should().NotContain("PackageReference");

        var references = project
            .Split('\n')
            .Where(line => line.Contains("ProjectReference", StringComparison.Ordinal))
            .ToArray();
        references.Should().HaveCount(2);
        references.Should().Contain(line => line.Contains("Re.Daemon.Protocol.csproj"));
        references.Should().Contain(line => line.Contains("Re.Product.csproj"));
        foreach (var forbidden in new[]
                 {
                     "Re.Application", "Re.Cli", "Re.Host", "Re.Kernel", "Re.LauncherHost",
                     "Re.Modules", "Re.Accounts", "Re.Module.Contracts", "Re.Abi",
                     "Re.Contracts", "Re.Vocab", "Avalonia", "Spectre",
                 })
        {
            references.Should().NotContain(
                line => line.Contains(forbidden, StringComparison.Ordinal), forbidden);
        }

        var solution = File.ReadAllText(Path.Combine(RepoRoot(), "rook.slnx"));
        solution.Should().Contain(
            "<Project Path=\"src/Re.Daemon.Client/Re.Daemon.Client.csproj\" />");
    }

    private static string[] ClientSources() =>
        Directory.GetFiles(
                Path.Combine(RepoRoot(), "src", "Re.Daemon.Client"),
                "*.cs",
                SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
