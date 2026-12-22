using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Contracts.Commands;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Sharing;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Module.Testing.Tests;

/// <summary>The test host must exercise the real host, parser and dispatcher over a module's own
/// declarations, not a parallel fake command path.</summary>
public sealed class ModuleTestHostTests
{
    [Fact]
    public async Task LoadsCommandsGamesAndRunsThemThroughTheCli()
    {
        await using var host = await ModuleTestHost.StartAsync(new TestModule());

        host.Commands.Should().ContainSingle()
            .Which.Route.Should().Be("re.product/test.hello");
        host.Games.Should().ContainSingle()
            .Which.Id.Should().Be("eco:test");
        // The same static contribution is seeded into the live registry a surface reads.
        (await host.ListGamesAsync()).Should().ContainSingle()
            .Which.Id.Should().Be("eco:test");
        host.Host.State(new PluginId("re.test")).Should().Be(PluginState.Active);

        var status = await host.Games[0].InspectAsync();

        status.Ready.Should().BeTrue();
        var run = await host.RunAsync("test", "hello", "world");
        run.Succeeded.Should().BeTrue(run.StandardError);
        run.StandardOutput.Should().Contain("Hello, world");
    }

    [Fact]
    public async Task RebuildsOptionsAndPreservesPreSeededServices()
    {
        var services = new ModuleServices();
        var store = new InMemoryStore();
        var paths = new ProductPaths(
            Path.Combine(Path.GetTempPath(), "re-seeded", "data"),
            Path.Combine(Path.GetTempPath(), "re-seeded", "config"),
            Path.Combine(Path.GetTempPath(), "re-seeded", "cache"));
        services.Provide<IStore>(store);
        services.Provide(paths);
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["STALE"] = "stale" }));

        var prompt = new RecordingPrompt();
        var progress = new RecordingProgress();
        await using var host = await ModuleTestHost.StartAsync(
            new TestModule(),
            new ModuleTestHostOptions
            {
                Services = services,
                Prompt = prompt,
                MachineReadable = true,
                PromptBridge = true,
                Progress = progress,
                Configuration = new Dictionary<string, string>
                {
                    ["RELIB_VISIBLE"] = "visible",
                    ["RELIB_HIDDEN"] = "hidden",
                },
                Settings = ["RELIB_VISIBLE"],
            });

        host.Services.Should().BeSameAs(services);
        host.Prompt.Should().BeSameAs(prompt);
        host.Progress.Should().BeSameAs(progress);
        host.Paths.Should().BeSameAs(paths, "an explicit caller-provided service survives");
        services.Require<IStore>().Should().BeSameAs(store);
        services.Find<ISecretVault>().Should().BeNull(
            "a module reaches secrets only through its scoped activation context");
        services.Require<ModuleOptions>().PromptBridge.Should().BeTrue();
        services.Require<ModuleOptions>().MachineReadable.Should().BeTrue();
        services.Require<ModuleOptions>().Setting("RELIB_VISIBLE").Should().Be("visible");
        services.Require<ModuleOptions>().Configuration.Should().NotContainKey("STALE");
        Assert.Throws<InvalidOperationException>(
            () => services.Require<ModuleOptions>().Setting("RELIB_HIDDEN"));
    }

    [Fact]
    public async Task SeedsTheStandardPlatformServices()
    {
        await using var host = await ModuleTestHost.StartAsync(new TestModule());

        host.Paths.Data.Should().Contain("re-module-testing");
        host.Services.Require<ProductPaths>().Should().BeSameAs(host.Paths);
        host.Services.Require<KernelWorkspace>().Should().BeSameAs(host.Workspace);
        host.Services.Require<ReconciliationWorkflow>().Should().BeSameAs(host.Reconciliation);
        host.Services.Require<LaunchWorkflow>().Should().BeSameAs(host.Launch);
        host.Services.Require<TimeProvider>().Should().BeSameAs(host.Time);
        host.Time.Should().BeOfType<TestTimeProvider>();
        host.Services.Require<IPlatformEnvironment>().Should().BeOfType<TestPlatformEnvironment>();
        var hostInfo = host.Services.Require<IHostInfo>();
        hostInfo.Should().BeOfType<TestHostInfo>();
        hostInfo.ProductData.Should().Be(host.Paths.Data);
        hostInfo.ActiveRoot.Should().BeNull("the default test profile is per-user shaped");
        host.Services.Require<IProcessQuery>().Should().BeOfType<TestProcessQuery>();
        host.Services.Require<IJavaRuntimeProbe>().Should().BeOfType<TestJavaRuntimeProbe>();
    }

    [Fact]
    public async Task SeedsTheAccountStack()
    {
        await using var host = await ModuleTestHost.StartAsync(new TestModule());

        host.Services.Require<IAccountDirectory>().Should().BeOfType<AccountRepository>();
        var broker = host.Services.Require<IAccountSessionBroker>();
        var service = host.Services.Require<AccountService>();
        broker.Should().BeSameAs(service);
        host.Services.Require<IAccountRegistrar>().Should().BeSameAs(service);
        host.Services.Find<ISecretVault>().Should().BeNull(
            "credentials stay behind the account seam, not in the module service bag");
    }

    [Fact]
    public async Task AccountSeedingCanBeDisabled()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new TestModule(),
            new ModuleTestHostOptions { SeedAccountServices = false });

        host.Services.Find<IAccountDirectory>().Should().BeNull();
        host.Services.Find<IAccountSessionBroker>().Should().BeNull();
        host.Services.Find<IAccountRegistrar>().Should().BeNull();
    }

    [Fact]
    public async Task ReadsDeclaredSettingsFromAManifestPath()
    {
        using var temp = new TestWorkspace("manifest-settings");
        temp.Write(
            "module.json",
            """
            {
              "schemaVersion": 1,
              "id": "test-module",
              "assembly": "Re.Test.dll",
              "entry": "Re.Test.Module",
              "settings": ["RELIB_VISIBLE"]
            }
            """);

        await using var host = await ModuleTestHost.StartAsync(
            new TestModule(),
            new ModuleTestHostOptions
            {
                ManifestPath = temp.Root,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RELIB_VISIBLE"] = "visible",
                    ["RELIB_HIDDEN"] = "hidden",
                },
            });

        var options = host.Services.Require<ModuleOptions>();
        options.DeclaredSettings.Should().Contain("RELIB_VISIBLE");
        options.Setting("RELIB_VISIBLE").Should().Be("visible");
        Assert.Throws<InvalidOperationException>(() => options.Setting("RELIB_HIDDEN"));
    }

    [Fact]
    public async Task AppliesAccountAndShareContributionsAfterRegistration()
    {
        await using var host = await ModuleTestHost.StartAsync(new ContributionModule());

        host.AccountProviders.List().Should().ContainSingle()
            .Which.Id.Should().Be("test-provider");
        host.ShareGames.Games.Should().ContainSingle()
            .Which.GameId.Should().Be("test-game");
    }

    [Fact]
    public async Task AppliesContentSortProviderContributionsAndSeedsTheRegistry()
    {
        await using var host = await ModuleTestHost.StartAsync(new SortContributionModule());

        host.Services.Require<ContentSortProviderRegistry>()
            .Should().BeSameAs(host.ContentSortProviders);
        host.ContentSortProviders.List().Should().ContainSingle()
            .Which.GameId.Should().Be("test-sort");
    }

    [Fact]
    public async Task UnsignedModuleCanContributeALaunchableSubjectKindToTheHost()
    {
        var pluginId = new PluginId("re.test.unsigned");
        await using var host = await ModuleTestHost.StartAsync(
            new VocabularyModule(pluginId),
            new ModuleTestHostOptions { TrustLevel = TrustLevel.Unsigned });

        host.Host.State(pluginId).Should().Be(PluginState.Active);
        var point = host.Host.ExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.SubjectKinds);
        var contribution = point.Contributions.Should().ContainSingle(
            item => item.Source == pluginId).Which;

        contribution.Value.Kind.Should().Be("eco:test/profile");
        contribution.Value.Aspects.Should().Contain(Aspects.Launchable);
    }

    [Fact]
    public void TheHostedModulePassesConformance()
    {
        var report = ModuleConformance.Inspect(new TestModule());

        report.IsValid.Should().BeTrue(string.Join("; ", report.Issues.Select(i => i.Message)));
        report.Commands.Should().ContainSingle();
    }

    [Fact]
    public async Task ForksServicesPerModuleInRegistrationOrder()
    {
        var consumer = new ConsumerModule();
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new ProviderModule(), consumer });

        consumer.Seen.Should().BeSameAs(host.Services.Find<Marker>());
        consumer.Seen.Should().NotBeNull();
    }

    [Fact]
    public async Task DoesNotBackfillAnEarlierModulesCapturedFork()
    {
        var consumer = new ConsumerModule();
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { consumer, new ProviderModule() });

        consumer.Seen.Should().BeNull(
            "production gives each module its own fork and never backfills an earlier one");
        host.Services.Find<Marker>().Should().NotBeNull();
    }

    private sealed record Marker(string Value);

    private sealed class ProviderModule : ILauncherModule
    {
        public string Id => "provider-module";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.Services.Provide(new Marker("provided"));
    }

    private sealed class ConsumerModule : ILauncherModule
    {
        public string Id => "consumer-module";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public Marker? Seen { get; private set; }

        public void Configure(IModuleConfiguration builder) =>
            Seen = builder.Services.Find<Marker>();
    }

    private sealed class ContributionModule : ILauncherModule
    {
        public string Id => "contribution-module";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddAccountProvider(new TestProvider());
            builder.AddShareGame(new TestShareGame());
        }
    }

    private sealed class SortContributionModule : ILauncherModule
    {
        public string Id => "sort-contribution-module";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddContentSortProvider(new TestSortProvider());
    }

    private sealed class TestSortProvider : IContentSortProvider
    {
        public string GameId => "test-sort";

        public Task<ContentSortPlan> PlanAsync(
            ContentSortProviderRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentSortPlan(request.InstanceId, [], [], []));
    }

    private sealed class TestProvider : IAccountProvider
    {
        public string Id => "test-provider";
        public string DisplayName => "Test provider";
        public IReadOnlyCollection<string> Capabilities => ["test:login"];
        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<AccountLoginResult> RefreshAsync(
            Account account, AccountCredential current, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class TestShareGame : IShareGame, IShareGamePayloadContract
    {
        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

        public string GameId => "test-game";
        public string DisplayName => "Test game";
        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ShareLocalTarget>>([]);
        public Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SharePreview> PreviewAsync(
            SharePreviewRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<string?> FingerprintAsync(
            string localTargetId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task SeedsExtensionContractRuntimeForModuleRegistration()
    {
        var module = new ContractRuntimeModule();
        await using var host = await ModuleTestHost.StartAsync(module);

        module.Runtime.Should().BeSameAs((IExtensionContractRuntime)host.Host);
        host.Services.Require<IExtensionContractRuntime>()
            .Should().BeSameAs((IExtensionContractRuntime)host.Host);
        var point = host.Services.Require<IExtensionContractRuntime>()
            .Resolve(new ExtensionPointId("test/runtime@1"));
        point.Operations.Should().Equal("echo");
    }

    private sealed class ContractRuntimeModule : ILauncherModule
    {
        public string Id => "contract-runtime-module";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public IExtensionContractRuntime? Runtime { get; private set; }

        public void Configure(IModuleConfiguration builder)
        {
            Runtime = builder.Services.Require<IExtensionContractRuntime>();
            builder.AddPlugin(new PluginId("test.runtime"), new ContractRuntimePlugin());
        }
    }

    private sealed class ContractRuntimePlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint(
                new ExtensionPointContractDeclaration(
                    new ExtensionPointContract(
                        new ExtensionPointId("test/runtime@1"),
                        "test/runtime-contract@1",
                        Version: 1,
                        Digest: "sha256-fixture"),
                    ["echo"]),
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    Ordering.Priority,
                    OnConflict.AllHonored,
                    MinimumTrust: TrustLevel.Unsigned,
                    Wire: WireMode.Serializable));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class TestModule : ILauncherModule
    {
        public string Id => "test-module";

        public IReadOnlyList<ModuleCommandGroup> Groups =>
        [
            new("test", "Test module commands", 900),
        ];

        public void Configure(IModuleConfiguration builder)
        {
            builder.AddGame(new TestGameStatus());
            builder.AddPlugin(new PluginId("re.test"), new TestPlugin());
        }
    }

    private sealed class TestGameStatus : IGameStatus
    {
        public string Id => "eco:test";

        public string DisplayName => "Test ecosystem";

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id,
                DisplayName,
                true,
                "Test ecosystem is ready",
                [new ReadinessStep("Module loaded", true, null)]));
    }

    private sealed class TestPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Export<ITestOperations>(_ => new TestOperations());
            builder.AddCommand<HelloCommand, HelloInput, ProductCommandResult>();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private interface ITestOperations : IProductOperations;

    private sealed class TestOperations : ITestOperations
    {
        public Task<ProductCommandResult> ExecuteAsync(
            string operation, object input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(ProductCommandResult.Success(
                "Greeting",
                $"Hello, {((HelloInput)input).Name}"));
    }

    [Command("re.product/test.hello", Summary = "Greet through the test host")]
    private sealed class HelloCommand(ITestOperations service)
        : ProductCommand<ITestOperations, HelloInput>(service, "test.hello");

    private sealed record HelloInput(
        [property: Argument("name", help: "Name to greet.")] string Name);

    private sealed class VocabularyModule(PluginId pluginId) : ILauncherModule
    {
        public string Id => "vocabulary-module";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(pluginId, new VocabularyPlugin());
    }

    private sealed class VocabularyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(
                    "eco:test/profile",
                    [Aspects.Launchable],
                    "Test profile"));

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingPrompt : IPrompt
    {
        public bool IsInteractive => true;

        public List<string> Questions { get; } = [];

        public Task<bool> ConfirmAsync(
            string question, bool defaultValue = false, CancellationToken ct = default)
        {
            Questions.Add(question);
            return Task.FromResult(defaultValue);
        }

        public Task<string?> AskAsync(
            string label, string? defaultValue = null, CancellationToken ct = default)
        {
            Questions.Add(label);
            return Task.FromResult(defaultValue);
        }

        public Task<string?> AskSecretAsync(
            string label, string? defaultValue = null, CancellationToken ct = default)
        {
            Questions.Add(label);
            return Task.FromResult(defaultValue);
        }

        public Task<int?> SelectAsync(
            string label, IReadOnlyList<string> options, CancellationToken ct = default)
        {
            Questions.Add(label);
            return Task.FromResult<int?>(null);
        }

        public Task ShowAsync(
            string title, IReadOnlyList<string> lines, CancellationToken ct = default)
        {
            Questions.Add(title);
            return Task.CompletedTask;
        }
    }
}
