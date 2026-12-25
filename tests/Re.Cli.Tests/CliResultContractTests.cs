using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Abi;
using Re.Application.Doctor;
using Re.Cli;
using Re.Cli.App;
using Re.Cli.Commands;
using Re.Cli.Commands.Product;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel;
using Re.Product;
using Re.Product.Api;
using Re.Testing;
using Re.Vocab.Core;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Cli.Tests;

/// <summary>Guards for the CLI result boundary: one presenter seam, one output path, no reflection
/// binding or field-label scraping in the adapter, and only the named legacy adapter handling
/// contract-4 module result types.</summary>
public sealed class CliResultContractTests
{
    [Fact]
    public void AdapterHasNoReflectionBindingFieldScrapingOrPayloadInjection()
    {
        var source = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "Re.Cli", "RespectAdapter.cs"));

        foreach (var forbidden in new[]
                 {
                     "GetConstructors", "GetProperties", "Activator", "Type.GetType",
                     "GetProperty(", "Fields[", "TryNextCommand", "RenderMachineResult",
                     "MachineJson", "\"Error code\"", "\"Refusal\"", "\"Finding\"", "\"Reason\"",
                     "payloadType", "schemaVersion", "IPresentableResult", "IRichlyPresentable",
                     "IFetchPresentable", "RichProductResult", "FetchProductResult",
                     "ProductCommandResult", "ProductPresentation",
                 })
        {
            source.Should().NotContain(forbidden, $"RespectAdapter must not contain {forbidden}");
        }

        source.Should().Contain("presenters.Resolve(");
        source.Should().Contain("internal static Task<CommandResult> RenderResultAsync(");
        CountOf(source, "internal static Task<CommandResult> RenderResultAsync(")
            .Should().Be(1, "the adapter has exactly one result output path");
    }

    [Fact]
    public void AllCliFilesStayFreeOfReflectionFieldScrapingAndPayloadInjection()
    {
        var root = Path.Combine(RepoRoot(), "src", "Re.Cli");
        var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
        files.Should().NotBeEmpty();
        foreach (var appFile in Directory.GetFiles(
                     Path.Combine(RepoRoot(), "src", "Re.Cli.App"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(RepoRoot(), appFile).Replace('\\', '/');
            var appSource = File.ReadAllText(appFile);
            foreach (var forbidden in new[]
                     {
                         "GetConstructors", "GetProperties", "Activator", "Type.GetType",
                         ".GetProperty(", "SerializeToNode",
                     })
            {
                appSource.Should().NotContain(forbidden, $"{relative} must not bind by reflection");
            }
        }
        var legacyAllowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "src/Re.Cli/Presentation/LegacyModuleResultPresenter.cs",
            "src/Re.Cli/Commands/Product/DaemonCommands.cs",
        };
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
            var source = File.ReadAllText(file);
            source.Should().NotContain("SerializeToNode", $"{relative} must not serialize through reflection");

            if (!relative.EndsWith("PluginInputBinder.cs", StringComparison.Ordinal))
            {
                foreach (var forbidden in new[]
                         {
                             "GetConstructors", "GetProperties", "Activator", "Type.GetType",
                             ".GetProperty(",
                         })
                {
                    source.Should().NotContain(forbidden, $"{relative} must not bind by reflection");
                }
            }

            foreach (var forbidden in new[]
                     {
                         "Fields[", "TryNextCommand", "RenderMachineResult", "MachineJson",
                         "\"Error code\"", "\"Refusal\"", "\"Finding\"", "payloadType",
                         "schemaVersion",
                     })
            {
                source.Should().NotContain(forbidden, $"{relative} must not scrape fields or inject schema");
            }

            if (legacyAllowed.Contains(relative))
                continue;
            foreach (var forbidden in new[]
                     {
                         "ProductCommandResult", "RichProductResult", "FetchProductResult",
                         "IPresentableResult", "IRichlyPresentable", "IFetchPresentable",
                         "ProductPresentation", "ICommandOutcome",
                     })
            {
                source.Should().NotContain(forbidden, $"{relative} must not use the legacy result family");
            }
        }
    }

    [Fact]
    public void CliJsonUsesSourceGeneratedMetadataWithoutReflectionSerialization()
    {
        var source = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "Re.Cli", "Presentation", "CliPresenter.cs"));
        source.Should().Contain("PayloadJson.ToNode");
        source.Should().NotContain("JsonSerializerOptions");
        source.Should().NotContain("JsonSerializer.SerializeToNode");
        source.Should().NotContain("GetType()");
    }

    [Fact]
    public void BuiltinCommandsUseTypedPresentersNotLegacyPresentation()
    {
        var root = Path.Combine(RepoRoot(), "src", "Re.Cli", "Commands");
        var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
        files.Should().NotBeEmpty();
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
            var source = File.ReadAllText(file);
            foreach (var forbidden in new[]
                     {
                         "IPresentableResult", "IRichlyPresentable", "IFetchPresentable",
                         "RichProductResult", "FetchProductResult", "ProductPresentation",
                         "ResultField", "PresentationView",
                     })
            {
                source.Should().NotContain(forbidden, $"{relative} must not use {forbidden}");
            }

            if (!relative.EndsWith("Commands/Product/DaemonCommands.cs", StringComparison.Ordinal))
            {
                source.Should().NotContain(
                    "ProductCommandResult",
                    $"{relative} must return a typed output instead of a legacy result");
            }
        }
    }

    [Fact]
    public void OldResultTypesOnlyReachTheLegacyModuleResultPresenter()
    {
        var root = Path.Combine(RepoRoot(), "src", "Re.Cli");
        var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
        files.Should().NotBeEmpty();
        foreach (var appFile in Directory.GetFiles(
                     Path.Combine(RepoRoot(), "src", "Re.Cli.App"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(RepoRoot(), appFile).Replace('\\', '/');
            var appSource = File.ReadAllText(appFile);
            foreach (var forbidden in new[]
                     {
                         "GetConstructors", "GetProperties", "Activator", "Type.GetType",
                         ".GetProperty(", "SerializeToNode",
                     })
            {
                appSource.Should().NotContain(forbidden, $"{relative} must not bind by reflection");
            }
        }
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "src/Re.Cli/Presentation/LegacyModuleResultPresenter.cs",
            "src/Re.Cli/Commands/Product/DaemonCommands.cs",
        };
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
            if (allowed.Contains(relative))
                continue;
            var source = File.ReadAllText(file);
            foreach (var forbidden in new[]
                     {
                         "ProductCommandResult", "RichProductResult", "FetchProductResult",
                         "IPresentableResult", "IRichlyPresentable", "IFetchPresentable",
                         "ProductPresentation", "ICommandOutcome",
                     })
            {
                source.Should().NotContain(forbidden, $"{relative} must not use {forbidden}");
            }
        }
    }

    [Fact]
    public void LegacyPresenterMapsPayloadErrorAndDropsFieldsAndProseNext()
    {
        var payload = new { value = 1 };
        var legacy = new RichProductResult(
            false,
            [new ResultField("Error", "ignored label"), new ResultField("Next", "rl echo next")],
            PresentationView.Detail("legacy", []),
            payload)
        {
            Error = new ProductError(
                "test.code",
                "structured refusal",
                Next: "rl echo next",
                Details: new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "v" }),
        };

        var presented = new LegacyModuleResultPresenter().ToResult(legacy);

        presented.Outcome.Should().Be(CliOutcome.Failure);
        presented.Data.Should().BeSameAs(payload);
        presented.NextActions.Should().BeEmpty("prose Next is never parsed into argv");
        presented.Error!.Code.Should().Be("test.code");
        presented.Error.Message.Should().Be("structured refusal");
        presented.Error.Details!["k"].Should().Be("v");

        var fieldsOnly = new ProductCommandResult(false, [new ResultField("Error", "only a label")]);
        var failed = new LegacyModuleResultPresenter().ToResult(fieldsOnly);
        failed.Outcome.Should().Be(CliOutcome.Failure);
        failed.Data.Should().BeNull("fields are never the machine payload");
        failed.Error!.Message.Should().NotContain("only a label",
            "the adapter never scrapes labels out of the fields bag");
    }

    [Fact]
    public void PresenterRegistryResolvesExplicitBuiltinsLegacyAndRecordPresenters()
    {
        var registry = CliPresenterRegistry.CreateDefault();

        registry.Resolve(typeof(PluginListOutput)).Should().BeOfType<PluginListPresenter>();
        registry.Resolve(typeof(PlatformStatusOutput)).Should().BeOfType<PlatformStatusPresenter>();
        registry.Resolve(typeof(DoctorResult)).Should().BeOfType<DoctorPresenter>();
        registry.Resolve(typeof(LauncherCommandCatalog)).Should().BeOfType<CommandCatalogPresenter>();
        registry.Resolve(typeof(ProductCommandResult)).Should().BeSameAs(registry.Legacy);
        registry.Resolve(typeof(RichProductResult)).Should().BeSameAs(registry.Legacy);
        registry.Resolve(typeof(FetchProductResult)).Should().BeSameAs(registry.Legacy);
        registry.Resolve(typeof(PlainRecord)).Should().BeSameAs(registry.Records);
    }

    [Fact]
    public async Task NextActionResolverMapsParametersThroughDeclarationMetadata()
    {
        var harness = await SurfaceFixture.BuildHostAsync(
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        var surface = ReCliApplication.Surface(harness);
        var resolver = NextActionResolver.ForCommands(surface.Commands, surface.DynamicCommands);

        var resolved = resolver.Resolve(new NextAction(
            "test.bind",
            Parameters: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["target"] = "widget",
                ["level"] = "high",
                ["mode"] = "careful",
                ["dry-run"] = "true",
            }));

        resolved.Should().NotBeNull();
        resolved!.Command.Should().Be("bind");
        resolved.CommandId.Should().Be(new Respect.CommandLine.CommandId("test.bind"));
        resolved.Arguments.Should().Equal(
            "widget", "--level", "high", "--mode", "careful", "--dry-run");

        resolver.Resolve(new NextAction("no.such-command")).Should().BeNull();
    }

    [Fact]
    public void ExitCodeMapIsStableForSuccessFailureAndUsage()
    {
        CliExitCodes.Map(CliResult.Success(null)).Should().Be(0);
        CliExitCodes.Map(CliResult.Failure(null, new ApiError("test.failed", "no"))).Should().Be(1);
        CliExitCodes.Map(new CliResult(
            CliOutcome.UsageError, null, [], [])).Should().Be(2);
    }

    [Fact]
    public async Task MachineEnvelopeCarriesTypedDataAndNoLegacyFieldsOrInjectedSchema()
    {
        var harness = await SurfaceFixture.BuildCliAsync(SurfaceFixture.ConfigDir());
        var captured = await harness.RunAsync(["--json", "plugin", "list"]);

        captured.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(captured.Written.Trim());
        var root = document.RootElement;
        root.GetProperty("data").GetProperty("plugins").GetArrayLength().Should().Be(1);
        var dataText = root.GetProperty("data").GetRawText();
        dataText.Should().NotContain("payloadType").And.NotContain("schemaVersion")
            .And.NotContain("\"fields\"").And.NotContain("\"succeeded\"")
            .And.NotContain("\"payload\"");
        root.GetProperty("contractVersion").GetInt32().Should().Be(OutputEnvelope.CurrentVersion);
        root.TryGetProperty("diagnostics", out var diagnostics).Should().BeTrue();
        diagnostics.GetArrayLength().Should().Be(0);
        root.GetProperty("nextCommands").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task SessionMissingPresenterEmitsTypedNextActionAndRendersIt()
    {
        var presenter = new SessionShowPresenter();
        var output = await new SessionShowCommand(new EmptySessions()).HandleAsync(
            new SessionShowInput("missing"), new NoContext(), CancellationToken.None);

        var presented = presenter.ToResult(output);
        presented.NextActions.Should().ContainSingle()
            .Which.Kind.Should().Be("re.cli/session.list");

        var rendered = PresenterTestSupport.Render(
            presenter,
            output,
            nextCommands:
            [
                new Respect.CommandLine.NextCommand
                {
                    Command = "session list",
                    CommandId = new Respect.CommandLine.CommandId("re.cli.session.list"),
                },
            ]).Text;
        rendered.Should().Contain("No process session 'missing'.")
            .And.Contain("rl-test session list");
    }

    [Fact]
    public async Task AdapterMapsTypedErrorToDiagnosticDetailsAndDropsProseNextInEnvelope()
    {
        var payload = new { value = 1 };
        var legacy = new RichProductResult(
            false,
            [new ResultField("Next", "rl echo next")],
            PresentationView.Detail("legacy", []),
            payload)
        {
            Error = new ProductError(
                "test.code",
                "boom",
                Next: "rl echo next",
                Details: new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "v" }),
        };
        var output = new CapturingOutput();
        var context = new CommandContext
        {
            Descriptor = new Respect.CommandLine.CommandDescriptor
            {
                Id = new Respect.CommandLine.CommandId("test.fail"),
                Name = "fail",
            },
            CommandPath = ["fail"],
            Values = EmptyValues.Instance,
            Output = output,
        };
        var declaration = new CommandDeclaration(
            new Re.Abi.CommandId("test.fail"),
            "fail",
            Stability.Stable,
            Array.Empty<ParamDeclaration>());

        var result = await RespectAdapter.RenderResultAsync(
            context,
            new ApplicationOptions { Name = "rl" },
            declaration,
            legacy,
            CliPresenterRegistry.CreateDefault(),
            NextActionResolver.Empty,
            CancellationToken.None);

        result.ExitCode.Should().Be(1);
        result.Data!["value"]!.GetValue<int>().Should().Be(1);
        result.NextCommands.Should().BeEmpty("prose Next is never parsed into argv");
        result.Diagnostics.Should().ContainSingle();
        var diagnostic = result.Diagnostics[0];
        diagnostic.Code.Should().Be("test.code");
        diagnostic.Message.Should().Be("boom");
        diagnostic.Details.Should().NotBeNull();
        diagnostic.Details!.Value.GetProperty("k").GetString().Should().Be("v");
        output.Errors.Should().Contain("rl: error: boom");
    }

    [Fact]
    public async Task DoctorMachineEnvelopeCarriesPayloadAndExitCodes()
    {
        var unhealthy = new DoctorResult(false, true, [
            new DoctorDiagnostic(
                DoctorArea.Ecosystem,
                "sample",
                "check-failed",
                DoctorSeverity.Error,
                "rl sample check",
                DoctorRepairDisposition.ExplicitRecovery)
            {
                Message = "Check [local] data.",
            },
        ]);
        var (failed, _) = await RenderMachineAsync(unhealthy, null, "test.doctor");
        failed.ExitCode.Should().Be(1);
        failed.Diagnostics.Should().ContainSingle(d => d.Code == "doctor.unhealthy");
        failed.Data!["healthy"]!.GetValue<bool>().Should().BeFalse();
        failed.Data!["truncated"]!.GetValue<bool>().Should().BeTrue();
        failed.Data!["diagnostics"]!.AsArray().Should().ContainSingle();

        var (healthy, _) = await RenderMachineAsync(
            new DoctorResult(true, false, []), null, "test.doctor");
        healthy.ExitCode.Should().Be(0);
        healthy.Diagnostics.Should().BeEmpty();
        healthy.Data!["healthy"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public async Task NestedApiErrorDiagnosticsIncludePrimaryAndDeduplicateSameFailure()
    {
        var error = new ApiError(
            "test.primary",
            "primary failed",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "v" },
            [
                new ApiDiagnostic("test.primary", ApiSeverity.Error, "primary failed"),
                new ApiDiagnostic("test.nested", ApiSeverity.Warning, "watch this"),
            ]);
        var presenter = new NestedErrorPresenter(error);

        var (outcome, _) = await RenderMachineAsync(
            new NestedErrorOutput(7), presenter, "test.nested");

        outcome.ExitCode.Should().Be(1);
        outcome.Data!["value"]!.GetValue<int>().Should().Be(7);
        outcome.Diagnostics.Should().HaveCount(2);
        outcome.Diagnostics[0].Code.Should().Be("test.primary");
        outcome.Diagnostics[0].Severity.Should().Be(DiagnosticSeverity.Error);
        outcome.Diagnostics[0].Details!.Value.GetProperty("k").GetString().Should().Be("v");
        outcome.Diagnostics[1].Code.Should().Be("test.nested");
        outcome.Diagnostics[1].Severity.Should().Be(DiagnosticSeverity.Warning);
    }

    [Fact]
    public void MachinePayloadsOmitComputedSucceededHelpers()
    {
        var plan = new PlanApplyOutput(
            "install", "subject", "Complete", 1, 0, [], [], [], []);
        CliJson.ToNode(CliResult.Success(plan))!.ToJsonString()
            .Should().NotContain("succeeded");

        var launch = new LaunchOutput(
            "game", "subject", Approved: false, Started: false, Successful: false,
            ExitCode: null, Error: null, Consent: "consent", Caveat: null, Recovered: []);
        CliJson.ToNode(CliResult.Success(launch))!.ToJsonString()
            .Should().NotContain("succeeded");

        var share = new LauncherShareSyncView([
            new LauncherShareSyncItemView("p1", "Profile", "current", 1, null),
        ]);
        CliJson.ToNode(CliResult.Success(share))!.ToJsonString()
            .Should().NotContain("succeeded");
    }

    [Fact]
    public async Task GameTargetRestoreFailureCarriesTypedErrorAndPayload()
    {
        var source = new Re.Cli.App.GameTargetSource(null!, new FailingCheckpoints());
        var command = new GameTargetRestoreCommand(source);

        var result = await command.HandleAsync(
            new GameTargetRestoreInput("cp-1", Yes: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(GameTargetErrorCodes.CheckpointFailed);
        result.Error.Message.Should().Contain("hash mismatch");
        result.Payload.Should().BeOfType<GameTargetCheckpointRestore>()
            .Which.Failures.Should().ContainSingle("hash mismatch");
    }

    [Fact]
    public void InRepoPayloadTypesUseRegisteredSourceGeneratedMetadata()
    {
        PayloadMetadata.Register(ReCliJsonContext.Default);
        PayloadMetadata.Register(CliAppJsonContext.Default);
        PayloadMetadata.Register(Re.Modules.Management.ModulesJsonContext.Default);
        PayloadMetadata.Register(Re.LauncherHost.LauncherHostJsonContext.Default);
        PayloadMetadata.Register(Re.Module.Accounts.AccountJsonContext.Default);

        var payloadTypes = new HashSet<Type>
        {
            typeof(ContentStoreRebalancePlan),
            typeof(ContentStoreRelocation),
            typeof(ContentStoreRebalance),
            typeof(StorageRelocationPreview),
            typeof(BackupRestoreView),
            typeof(BackupRestoreOutcome),
        };
        var assemblies = new[]
        {
            typeof(ContainCommand).Assembly,
            typeof(CliAppJsonContext).Assembly,
            typeof(Re.Module.Accounts.AccountJsonContext).Assembly,
            typeof(Re.Modules.Management.ModulesJsonContext).Assembly,
            typeof(Re.LauncherHost.LauncherHostJsonContext).Assembly,
            typeof(Re.Module.Sharing.SharingModule).Assembly,
        };
        foreach (var assembly in assemblies)
        {
            foreach (var type in assembly.GetTypes())
            {
                var attribute = type.GetCustomAttribute<PayloadAttribute>();
                if (attribute?.PayloadType is not { } payload)
                    continue;
                if (payload == typeof(void) || payload.ContainsGenericParameters)
                    continue;
                payloadTypes.Add(payload);
            }
        }

        foreach (var type in payloadTypes)
        {
            PayloadJson.HasGeneratedMetadata(type).Should().BeTrue(
                $"{type.FullName} is an in-repo returned payload and must have source-generated metadata");
        }
    }

    [Fact]
    public void OverlappingPayloadsKeepCliNullFieldsInsteadOfApplicationApiOmission()
    {
        var deployment = new ContentDeploymentState("inst:1", null, null, [], [], []);
        var deploymentJson = CliJson.ToNode(CliResult.Success(deployment))!.ToJsonString();
        deploymentJson.Should().Contain("\"revision\":null").And.Contain("\"method\":null");

        var pack = new ContentPackCheck(
            "eco:forest", null, "pack", null, null, false, false, "none", []);
        var packJson = CliJson.ToNode(CliResult.Success(pack))!.ToJsonString();
        packJson.Should().Contain("\"instanceId\":null")
            .And.Contain("\"currentVersion\":null");
    }

    [Fact]
    public async Task MalformedInputBinderIsIsolatedToThatCommand()
    {
        var host = await SurfaceFixture.BuildHostAsync(
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted),
            (new PluginId("test.malformed"), new MalformedPlugin(), TrustLevel.Trusted));

        var surface = ReCliApplication.Surface(host);

        surface.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == DiagnosticCodes.InvalidDescriptor
            && diagnostic.Message.Contains("cannot be bound"));
        surface.Commands.Should().Contain(command => command.CommandId.Value == "test.echo");
        surface.Commands.Should().NotContain(command => command.CommandId.Value == "test.malformed");
    }

    [Fact]
    public void RecorderPresenterRendersTopLevelArrayAsItemsNotRawJson()
    {
        var presenter = new RecordPresenter();
        var (_, rendered) = PresenterTestSupport.Render(
            presenter,
            new[]
            {
                new PlainRecord("alpha"),
                new PlainRecord("beta"),
            });

        rendered.Should().Contain("alpha").And.Contain("beta").And.Contain("Value");
        rendered.Should().NotContain("[");
    }

    private static async Task<(CommandResult Outcome, CapturingOutput Output)> RenderMachineAsync(
        object result, ICliPresenter? presenter, string name)
    {
        var registry = CliPresenterRegistry.CreateDefault();
        if (presenter is not null)
            registry.Register(presenter);
        var output = new CapturingOutput();
        var context = new CommandContext
        {
            Descriptor = new Respect.CommandLine.CommandDescriptor
            {
                Id = new Respect.CommandLine.CommandId(name),
                Name = name,
            },
            CommandPath = [name],
            Values = EmptyValues.Instance,
            Output = output,
        };
        var declaration = new CommandDeclaration(
            new Re.Abi.CommandId(name),
            name,
            Stability.Stable,
            Array.Empty<ParamDeclaration>());
        var outcome = await RespectAdapter.RenderResultAsync(
            context,
            new ApplicationOptions { Name = "rl" },
            declaration,
            result,
            registry,
            NextActionResolver.Empty,
            CancellationToken.None);
        return (outcome, output);
    }

    private sealed record NestedErrorOutput(int Value);

    private sealed class NestedErrorPresenter(ApiError error) : ICliPresenter
    {
        public Type ResultType => typeof(NestedErrorOutput);

        public ICliResult ToResult(object result) =>
            CliResult.Failure((NestedErrorOutput)result, error);

        public void Render(
            IAnsiConsole console,
            object result,
            ICliResult presented,
            CliRenderContext context)
        {
        }
    }

    [Command("test.malformed")]
    private sealed class MalformedCommand : ICommand<MalformedInput, MalformedOutput>
    {
        public Task<MalformedOutput> HandleAsync(
            MalformedInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(new MalformedOutput());
    }

    private sealed class MalformedInput
    {
        [Argument("value")]
        public string Value { get; init; } = string.Empty;

        public MalformedInput(string missing) => _ = missing;
    }

    private sealed record MalformedOutput;

    private sealed class FailingCheckpoints : IGameTargetCheckpoints
    {
        public Task<IReadOnlyList<GameTargetCheckpoint>> ListAsync(
            string? gameId = null, string? targetId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTargetCheckpoint>>([]);

        public Task<GameTargetCheckpoint> CreateAsync(
            string gameId, string targetId, string reason, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<GameTargetCheckpointRestore> RestoreAsync(
            string checkpointId, CancellationToken ct = default) =>
            Task.FromResult(new GameTargetCheckpointRestore(
                checkpointId, 1, 10, [], ["hash mismatch"]));

        public Task<bool> RemoveAsync(string checkpointId, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class MalformedPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<MalformedCommand, MalformedInput, MalformedOutput>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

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

    private sealed class EmptyValues : IParsedValues
    {
        public static EmptyValues Instance { get; } = new();
        public IReadOnlyList<string> Names => [];
        public IReadOnlyList<string> UnparsedTokens => [];
        public bool WasSpecified(string name) => false;
        public ValueSource GetSource(string name) => ValueSource.None;
        public int GetOccurrenceCount(string name) => 0;
        public bool TryGetRawValue(string name, out object? value)
        {
            value = null;
            return false;
        }

        public IReadOnlyList<object?> GetRawValues(string name) => [];
    }

    private sealed class CapturingOutput : IOutput
    {
        public List<string> Errors { get; } = [];
        public JsonNode? Data { get; private set; }
        public bool IsMachineReadable => true;
        public bool SupportsColor => false;
        public int Width => 80;
        public void Write(string text) { }
        public void WriteLine(string text = "") { }
        public void WriteError(string text) => Errors.Add(text);
        public void WriteErrorLine(string text = "") => Errors.Add(text);
        public void WriteDiagnostic(Diagnostic diagnostic) { }
        public void SetData(JsonNode? payload) => Data = payload;
        public void AddData(string key, JsonNode? value) { }
    }

    private sealed record PlainRecord(string Value);

    private sealed class EmptySessions : Re.Platform.IProcessSessions
    {
        public Task<Re.Platform.IProcessSession> StartAsync(
            Re.Platform.ProcessSessionSpec spec, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public IReadOnlyList<Re.Platform.IProcessSession> List() => [];

        public Re.Platform.IProcessSession? Find(string id) => null;
    }

    private sealed class NoContext : Re.Abi.IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
