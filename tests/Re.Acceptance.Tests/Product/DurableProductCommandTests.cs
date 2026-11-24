extern alias platformlocal;

using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Cli;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;
using Respect.CommandLine;
using Spectre.Console;
using CliApp = Re.Cli.App;
using Platform = platformlocal::Re.Platform.Local;

namespace Re.Acceptance.Tests.Product;

public sealed class DurableProductCommandTests
{
    [Fact]
    public async Task ProductionCommandsPersistAccountsAndInstancesAcrossRestart()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-product-commands", Guid.NewGuid().ToString("N"));
        try
        {
            var database = Path.Combine(root, "product.db");
            await using (var first = await ProductHarness.StartAsync(database))
            {
                (await first.RunAsync("account", "login", "offline", "--name", "Restart_Player"))
                    .Exit.Should().Be(0);
                var created = await first.RunAsync(
                    "minecraft", "instance", "create", "Main Fabric", "--game-version", "1.20.1",
                    "--loader", "fabric", "--loader-version", "0.15.11");
                created.Exit.Should().Be(0);
                (await first.RunAsync("minecraft", "instance", "use", "main-fabric")).Exit.Should().Be(0);
            }

            await using var second = await ProductHarness.StartAsync(database);
            var accounts = await second.RunAsync("account", "list");
            var instances = await second.RunAsync("minecraft", "instance", "show", "main-fabric");

            accounts.Exit.Should().Be(0);
            accounts.Output.Should().Contain("Restart_Player");
            instances.Exit.Should().Be(0);
            instances.Output.Should().Contain("Fabric 0.15.11").And.Contain("yes");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstanceCreateAccountPersistsAcrossRestart()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-product-instance-account", Guid.NewGuid().ToString("N"));
        try
        {
            var database = Path.Combine(root, "product.db");
            string selectedAccount;
            await using (var first = await ProductHarness.StartAsync(database))
            {
                var account = await first.RunAsync(
                    "account", "login", "offline", "--name", "Instance_Player");
                account.Exit.Should().Be(0, account.Output + account.Error);
                selectedAccount = account.Output
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .First(line => line.Contains("offline:", StringComparison.Ordinal))
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Last();

                var created = await first.RunAsync(
                    "minecraft", "instance", "create", "Durable Account", "--game-version", "1.20.1",
                    "--account", selectedAccount);
                created.Exit.Should().Be(0, created.Output + created.Error);
            }

            await using var second = await ProductHarness.StartAsync(database);
            var launched = await second.RunAsync("minecraft", "instance", "launch", "durable-account");

            launched.Exit.Should().Be(0, launched.Output + launched.Error);
            launched.Output.Should().Contain("Account:").And.Contain(selectedAccount);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProductionDeleteRequiresConfirmation()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-product-delete", Guid.NewGuid().ToString("N"));
        try
        {
            await using var harness = await ProductHarness.StartAsync(
                Path.Combine(root, "product.db"));
            (await harness.RunAsync(
                "minecraft", "instance", "create", "Keep Me", "--game-version", "1.20.1"))
                .Exit.Should().Be(0);

            var refused = await harness.RunAsync("minecraft", "instance", "delete", "keep-me");
            var shown = await harness.RunAsync("minecraft", "instance", "show", "keep-me");

            refused.Exit.Should().Be(1);
            refused.Output.Should().Contain("--yes");
            shown.Exit.Should().Be(0);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class ProductHarness : IAsyncDisposable
    {
        private readonly StringWriter _output;
        private readonly StringWriter _error;

        private ProductHarness(
            PluginHost host,
            CommandLineApplication app,
            StringWriter output,
            StringWriter error)
        {
            Host = host;
            App = app;
            _output = output;
            _error = error;
        }

        private PluginHost Host { get; }
        private CommandLineApplication App { get; }

        public static async Task<ProductHarness> StartAsync(string database)
        {
            var store = new Platform.SqliteAppStore(database);
            var vault = new InMemorySecretVault();
            var host = new PluginHost(
                store, new InMemoryEvents(), new InMemoryJobs(), vault);
            host.AddPlugin(
                PlatformVocabularyPlugin.PluginId,
                new PlatformVocabularyPlugin(),
                TrustLevel.Trusted);
            host.AddPlugin(
                LaunchProbePlugin.Id,
                new LaunchProbePlugin(),
                TrustLevel.Signed);
            var accounts = TestAccounts.Attach(host, store, vault);
            var workspace = new KernelWorkspace(Path.Combine(
                Path.GetDirectoryName(database)!, "kernel"));
            var launch = new LaunchWorkflow(host, workspace);
            host.AddPlugin(
                CliApp.MinecraftProductPlugin.Id,
                new CliApp.MinecraftProductPlugin(
                    accounts.Repository,
                    accounts.Service,
                    launch: launch),
                TrustLevel.Signed);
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
            return new ProductHarness(host, app, output, error);
        }

        public async Task<Run> RunAsync(params string[] args)
        {
            _output.GetStringBuilder().Clear();
            _error.GetStringBuilder().Clear();

            var previous = AnsiConsole.Console;
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(_output),
            });
            try
            {
                var exit = await App.RunAsync(args);
                return new Run(exit, _output.ToString(), _error.ToString());
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DeactivateAsync();
            _output.Dispose();
            _error.Dispose();
        }
    }

    private sealed class LaunchProbePlugin : IPlugin
    {
        public static readonly PluginId Id = new("test.product-launch");

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(
                    MinecraftPlugin.Kind, [Aspects.Launchable], "Product launch probe"));
            builder.Export<ILaunchable>(_ => new LaunchProbe());
            builder.Export<IStorageBoundaryProvider>(_ => new LaunchProbeBoundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class LaunchProbeBoundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject,
            CancellationToken ct) => Task.FromResult(new StorageBoundaryDeclaration(
            [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)], []));
    }

    private sealed class LaunchProbe : ILaunchable
    {
        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) => Task.FromResult(new LaunchDescription(
            "/bin/true",
            [],
            subject.Id,
            new Dictionary<string, string>(),
            new Dictionary<string, SecretRef>(),
            ProcessOwnership.Platform,
            null));

        public Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct) => throw new InvalidOperationException(
            "The persistence check must not approve a process launch.");
    }

    private sealed record Run(int Exit, string Output, string Error);
}
