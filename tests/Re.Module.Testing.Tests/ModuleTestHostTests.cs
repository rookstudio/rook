using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.Testing.Tests;

/// <summary>The test host must exercise the real host, parser and dispatcher over a module's own
/// declarations, not a parallel fake command path.</summary>
public sealed class ModuleTestHostTests
{
    [Fact]
    public async Task LoadsCommandsReadinessAndRunsThemThroughTheCli()
    {
        await using var host = await ModuleTestHost.StartAsync(new TestModule());

        host.Commands.Should().ContainSingle()
            .Which.Route.Should().Be("re.product/test.hello");
        host.Readiness.Should().ContainSingle()
            .Which.Id.Should().Be("eco:test");
        host.Host.State(new PluginId("re.test")).Should().Be(PluginState.Active);

        var report = await host.Readiness[0].InspectAsync();

        report.Ready.Should().BeTrue();
        var run = await host.RunAsync("test", "hello", "world");
        run.Succeeded.Should().BeTrue(run.StandardError);
        run.StandardOutput.Should().Contain("Hello, world");
    }

    [Fact]
    public async Task UsesTheSuppliedServicesAndPrompt()
    {
        var services = new ModuleServices();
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
        services.Require<IStore>().Should().BeSameAs(host.Store);
        services.Find<ISecretVault>().Should().BeNull(
            "a module reaches secrets only through its scoped activation context");
        services.Require<ModuleOptions>().PromptBridge.Should().BeTrue();
        services.Require<ModuleOptions>().MachineReadable.Should().BeTrue();
        services.Require<ModuleOptions>().Setting("RELIB_VISIBLE").Should().Be("visible");
        Assert.Throws<InvalidOperationException>(
            () => services.Require<ModuleOptions>().Setting("RELIB_HIDDEN"));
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

    private sealed class ContributionModule : ILauncherModule
    {
        public string Id => "contribution-module";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Register(IModuleBuilder builder)
        {
            builder.AddAccountProvider(new TestProvider());
            builder.AddShareGame(new TestShareGame());
        }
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

    private sealed class TestShareGame : IShareGame
    {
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
    public void TheHostedModulePassesConformance()
    {
        var report = ModuleConformance.Inspect(new TestModule());

        report.IsValid.Should().BeTrue(string.Join("; ", report.Issues.Select(i => i.Message)));
        report.Commands.Should().ContainSingle();
    }

    private sealed class TestModule : ILauncherModule
    {
        public string Id => "test-module";

        public IReadOnlyList<ModuleCommandGroup> Groups =>
        [
            new("test", "Test module commands", 900),
        ];

        public void Register(IModuleBuilder builder)
        {
            builder.AddReadiness(new TestReadiness());
            builder.AddPlugin(new PluginId("re.test"), new TestPlugin());
        }
    }

    private sealed class TestReadiness : IEcosystemReadiness
    {
        public string Id => "eco:test";

        public string DisplayName => "Test ecosystem";

        public Task<EcosystemReadinessReport> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new EcosystemReadinessReport(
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
