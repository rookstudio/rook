using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Doctor;
using Re.Cli.Commands.Product;
using Re.Host;
using Re.Module.Accounts;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Cli.Tests.Product;

public sealed class ProductCommandSurfaceTests
{
    [Fact]
    public async Task Catalog_ExposesProductGroupsWithoutInternalVocabulary()
    {
        var fixture = await CreateAsync();

        var catalog = await fixture.App.Registry.GetCatalogAsync();
        var roots = catalog.Roots.Select(root => root.Name).ToList();

        roots.Should().Contain(["account", "minecraft", "doctor"]);
        catalog.Diagnostics.Should().BeEmpty();
        fixture.Host.CommandIds(ProductPlugin.Id).Should().HaveCount(37);

        var help = await fixture.RunAsync("--help");
        help.Written.ToLowerInvariant().Should().Contain("minecraft")
            .And.NotContain("kind")
            .And.NotContain("subject")
            .And.NotContain("capability");
    }

    [Fact]
    public async Task Play_DispatchesGuidedInputToInstanceOperations()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync(
            "minecraft", "play", "Main", "--game-version", "1.20.1",
            "--offline-name", "Alex", "--yes");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("instance.play");
        fixture.Operations.LastInput.Should().BeEquivalentTo(
            new PlayInput("Main", "1.20.1", null, null, "Alex", null, null, false, true));
    }

    [Fact]
    public async Task InstanceCreate_DispatchesTypedInputToApplicationService()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync(
            "minecraft", "instance", "create", "Survival", "--game-version", "1.20.1", "--loader", "fabric");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("instance.create");
        fixture.Operations.LastInput.Should().BeEquivalentTo(
            new InstanceCreateInput("Survival", "1.20.1", LoaderKind.Fabric, null, null));
        result.Written.Should().Contain("instance.create");
    }

    [Fact]
    public async Task InstanceLaunch_DispatchesAccountAndExplicitProcessConsent()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync(
            "minecraft", "instance", "launch", "survival", "--account", "offline:alex", "--allow-launch");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("instance.launch");
        fixture.Operations.LastInput.Should().BeEquivalentTo(
            new InstanceLaunchInput("survival", "offline:alex", AllowLaunch: true));
    }

    [Fact]
    public async Task AccountRefresh_DispatchesTypedAccountIdentifier()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync("account", "refresh", "microsoft:profile");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("account.refresh");
        fixture.Operations.LastInput.Should().BeEquivalentTo(
            new AccountRefreshInput("microsoft:profile"));
    }

    [Fact]
    public async Task JavaSelect_DispatchesTypedInstanceAndRuntime()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync("minecraft", "java", "select", "demo", "/chosen/java");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("java.select");
        fixture.Operations.LastInput.Should().BeEquivalentTo(
            new JavaSelectInput("demo", "/chosen/java"));
    }

    [Fact]
    public async Task JavaDoctor_DispatchesTypedInstanceOption()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync("minecraft", "java", "doctor", "--instance", "demo");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("java.doctor");
        fixture.Operations.LastInput.Should().BeEquivalentTo(
            new JavaDoctorInput("demo"));
    }

    [Fact]
    public async Task JavaList_DispatchesTypedRequest()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync("minecraft", "java", "list");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("java.list");
        fixture.Operations.LastInput.Should().BeOfType<JavaListInput>();
    }

    [Fact]
    public async Task JavaInstall_DispatchesTypedMajorAndSourceConsent()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync("minecraft", "java", "install", "17", "--allow-sources", "all");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("java.install");
        fixture.Operations.LastInput.Should().BeEquivalentTo(
            new JavaInstallInput(17, "all"));
    }

    [Fact]
    public async Task Doctor_DispatchesTypedRequestAndRendersHealthyResult()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync("doctor");

        result.Exit.Should().Be(0);
        fixture.Operations.LastOperation.Should().Be("doctor");
        fixture.Operations.LastInput.Should().Be(new DoctorRequest());
        result.Written.Should().Contain("healthy");
    }

    [Fact]
    public async Task FailedUseCase_ProducesFailureExitAfterRenderingDiagnostic()
    {
        var fixture = await CreateAsync();
        fixture.Operations.Next = ProductCommandResult.Failure("managed runtime is unavailable");

        var result = await fixture.RunAsync("minecraft", "java", "doctor");

        result.Exit.Should().Be(1);
        result.Written.Should().Contain("managed runtime is unavailable");
    }

    [Fact]
    public async Task MachineOutput_CarriesTheTypedPayloadAndItsSchema()
    {
        var fixture = await CreateAsync();
        fixture.Operations.Next = new ProductCommandResult(
            true,
            [new ResultField("Operation", "java.list")],
            new { Kind = "typed", Value = 42 });

        var result = await fixture.RunAsync("--json", "minecraft", "java", "list");

        result.Exit.Should().Be(0, result.Written + result.Error);
        using var document = JsonDocument.Parse(result.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("schemaVersion").GetInt32().Should().Be(LauncherContract.Version);
        data.GetProperty("payload").GetProperty("kind").GetString().Should().Be("typed");
        data.GetProperty("payload").GetProperty("value").GetInt32().Should().Be(42);
    }

    [Fact]
    public async Task MachineOutput_OmitsThePayloadWhenACommandHasNoTypedShape()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync("--json", "minecraft", "java", "list");

        result.Exit.Should().Be(0, result.Written + result.Error);
        using var document = JsonDocument.Parse(result.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        data.TryGetProperty("payload", out _).Should().BeFalse();
    }

    [Fact]
    public async Task MachineOutput_ContainsNoSecretProperties()
    {
        var fixture = await CreateAsync();

        var result = await fixture.RunAsync("--json", "account", "login", "offline", "--name", "Alex");

        result.Exit.Should().Be(0);
        result.Written.ToLowerInvariant().Should().NotContain("accesstoken")
            .And.NotContain("refreshtoken")
            .And.NotContain("secretref")
            .And.NotContain("credential");
        fixture.Operations.LastInput.Should().BeEquivalentTo(new AccountLoginInput("offline", "Alex"));
    }

    private static async Task<Fixture> CreateAsync()
    {
        var operations = new FakeOperations();
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(ProductPlugin.Id, new ProductPlugin(operations), TrustLevel.Trusted);
        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl-test",
            StandardOutput = output,
            StandardError = error,
            Terminal = TerminalCapabilities.Plain,
        });
        return new Fixture(app, host, operations, output, error);
    }

    private sealed class ProductPlugin(FakeOperations operations) : IPlugin
    {
        public static readonly PluginId Id = new("test.product");

        public void Configure(IPluginBuilder builder)
        {
            builder.Export<IAccountOperations>(_ => operations);
            builder.Export<IInstanceOperations>(_ => operations);
            builder.Export<IVersionOperations>(_ => operations);
            builder.Export<IJavaOperations>(_ => operations);
            builder.Export<IModOperations>(_ => operations);
            builder.Export<IPackOperations>(_ => operations);
            builder.Export<IProductDoctor>(_ => operations);
            builder.AddAccountCommands();
            builder.AddPlayCommand();
            builder.AddInstanceCommands();
            builder.AddVersionCommands();
            builder.AddJavaCommands();
            builder.AddModCommands();
            builder.AddPackCommands();
            builder.AddDoctorCommand();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeOperations :
        IAccountOperations,
        IInstanceOperations,
        IVersionOperations,
        IJavaOperations,
        IModOperations,
        IPackOperations,
        IProductDoctor
    {
        public string? LastOperation { get; private set; }

        public object? LastInput { get; private set; }

        public ProductCommandResult? Next { get; set; }

        public Task<ProductCommandResult> ExecuteAsync(
            string operation, object input, IExecutionContext context, CancellationToken ct)
        {
            LastOperation = operation;
            LastInput = input;
            return Task.FromResult(
                Next ?? ProductCommandResult.Success("Operation", operation));
        }

        public Task<DoctorReport> InspectAsync(
            DoctorRequest request,
            CancellationToken ct = default)
        {
            LastOperation = "doctor";
            LastInput = request;
            return Task.FromResult(new DoctorReport(
            [
                new DoctorDiagnostic(
                    DoctorArea.ProductState,
                    "fixture",
                    "product-state-ok",
                    DoctorSeverity.Information,
                    null,
                    DoctorRepairDisposition.None),
            ], false));
        }
    }

    private sealed record Fixture(
        CommandLineApplication App,
        PluginHost Host,
        FakeOperations Operations,
        StringWriter Output,
        StringWriter Error)
    {
        public async Task<Captured> RunAsync(params string[] args)
        {
            Output.GetStringBuilder().Clear();
            Error.GetStringBuilder().Clear();
            var previous = AnsiConsole.Console;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(Output),
            });
            try
            {
                var exit = await App.RunAsync(args);
                return new Captured(Output.ToString(), exit, Error.ToString());
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }
    }

    private sealed record Captured(string Written, int Exit, string Error);
}
