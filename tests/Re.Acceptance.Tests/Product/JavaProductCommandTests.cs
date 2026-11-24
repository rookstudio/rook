extern alias platformlocal;

using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Host;
using Re.Kernel;
using Re.Testing;
using ReLib.Engine.Abstractions.Java;
using Respect.CommandLine;
using Spectre.Console;
using CliApp = Re.Cli.App;
using Platform = platformlocal::Re.Platform.Local;

namespace Re.Acceptance.Tests.Product;

public sealed class JavaProductCommandTests
{
    private const string Instance = "java-product";
    private const string DisplayName = "Java Product";
    private const string Player = "Java_Player";

    [Fact]
    public async Task ExplicitCompatibleSelectionIsReportedAndUsedByLaunchThroughReLib()
    {
        await using var launcher = await Launcher.StartAsync();
        await PrepareLaunchAsync(launcher);

        var selected = await launcher.RunAsync(
            "minecraft", "java", "select", Instance, launcher.Java.Path);
        var doctor = await launcher.RunAsync("minecraft", "java", "doctor", "--instance", Instance);
        var launched = await launcher.RunAsync(
            "minecraft", "instance", "launch", Instance, "--allow-launch");

        selected.Exit.Should().Be(0, selected.Output + selected.Error);
        selected.Output.Should().ContainAll(
            "Mode", "Explicit", "Executable", Path.GetFileName(launcher.Java.Path));
        doctor.Exit.Should().Be(0, doctor.Output + doctor.Error);
        doctor.Output.Should().ContainAll("Mode", "Explicit", "Executable", Path.GetFileName(launcher.Java.Path));
        launched.Exit.Should().Be(0, launched.Output + launched.Error);
        launcher.Java.Ran.Should().BeTrue();
        launcher.JavaLocator.Inspected.Should().HaveCountGreaterThanOrEqualTo(3,
            "selection, diagnosis, and launch must each verify the explicit runtime");
        launcher.JavaLocator.Inspected.Should().OnlyContain(path => path == launcher.Java.Path);
        launcher.JavaLocator.Discoveries.Should().Be(0);
    }

    [Fact]
    public async Task AutomaticLiteralDiscoversAndStoresAutomaticPolicy()
    {
        await using var launcher = await Launcher.StartAsync();
        await CreateInstanceAsync(launcher);

        var selected = await launcher.RunAsync(
            "minecraft", "java", "select", Instance, "automatic");
        var doctor = await launcher.RunAsync("minecraft", "java", "doctor", "--instance", Instance);

        selected.Exit.Should().Be(0, selected.Output + selected.Error);
        selected.Output.Should().ContainAll("Mode", "Automatic", "Executable", Path.GetFileName(launcher.Java.Path));
        doctor.Exit.Should().Be(0, doctor.Output + doctor.Error);
        doctor.Output.Should().ContainAll("Mode", "Automatic", "Executable", Path.GetFileName(launcher.Java.Path));
        launcher.JavaLocator.Inspected.Should().BeEmpty();
        launcher.JavaLocator.Discoveries.Should().Be(2);
    }

    [Fact]
    public async Task WrongMajorDoesNotSaveOrFallBackToDiscovery()
    {
        await using var launcher = await Launcher.StartAsync();
        await CreateInstanceAsync(launcher);
        var incompatible = StubJava.Write(Path.Combine(
            Path.GetDirectoryName(launcher.Java.Path)!, "incompatible"));
        incompatible.WriteRelease(21);

        var selected = await launcher.RunAsync(
            "minecraft", "java", "select", Instance, incompatible.Path);
        var doctor = await launcher.RunAsync("minecraft", "java", "doctor", "--instance", Instance);

        selected.Exit.Should().Be(1);
        selected.Output.Should().Contain("Java runtime");
        doctor.Exit.Should().Be(0, doctor.Output + doctor.Error);
        doctor.Output.Should().ContainAll("Mode", "Automatic", "Executable", Path.GetFileName(launcher.Java.Path));
        launcher.JavaLocator.Inspected.Should().ContainSingle().Which.Should().Be(incompatible.Path);
        launcher.JavaLocator.Discoveries.Should().Be(1,
            "only doctor may discover after the failed explicit selection");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidSelectedRuntimeRejectsDoctorAndLaunchBeforeProcess(
        bool corruptRelease)
    {
        await using var launcher = await Launcher.StartAsync();
        await PrepareLaunchAsync(launcher);
        (await launcher.RunAsync("minecraft", "java", "select", Instance, launcher.Java.Path))
            .Exit.Should().Be(0);
        if (corruptRelease)
            launcher.Java.CorruptRelease();
        else
            launcher.Java.DeleteExecutable();

        var doctor = await launcher.RunAsync("minecraft", "java", "doctor", "--instance", Instance);
        var launched = await launcher.RunAsync(
            "minecraft", "instance", "launch", Instance, "--allow-launch");

        doctor.Exit.Should().Be(1);
        launched.Exit.Should().Be(1);
        launcher.Java.Ran.Should().BeFalse();
        launcher.JavaLocator.Discoveries.Should().Be(0);
    }

    [Fact]
    public async Task ExplicitPolicyPersistsAcrossDurableStoreRestart()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-java-product", Guid.NewGuid().ToString("N"));
        try
        {
            var database = Path.Combine(root, "product.db");
            var java = StubJava.Write(Path.Combine(root, "runtime", "bin"));
            java.WriteRelease(17);
            await using (var first = await DurableJavaHarness.StartAsync(database, java))
            {
                await first.CreateInstanceAsync();
                var selected = await first.RunAsync(
                    "minecraft", "java", "select", Instance, java.Path);
                selected.Exit.Should().Be(0, selected.Output + selected.Error);
            }

            await using var second = await DurableJavaHarness.StartAsync(database, java);
            var doctor = await second.RunAsync("minecraft", "java", "doctor", "--instance", Instance);

            doctor.Exit.Should().Be(0, doctor.Output + doctor.Error);
            doctor.Output.Should().ContainAll("Mode", "Explicit", "Executable", Path.GetFileName(java.Path));
            second.Locator.Inspected.Should().Equal(java.Path);
            second.Locator.Discoveries.Should().Be(0);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static async Task CreateInstanceAsync(Launcher launcher)
    {
        var created = await launcher.RunAsync(
            "minecraft", "instance", "create", DisplayName, "--game-version", Vanilla.Version);
        created.Exit.Should().Be(0, created.Output + created.Error);
    }

    private static async Task PrepareLaunchAsync(Launcher launcher)
    {
        var login = await launcher.RunAsync(
            "account", "login", "offline", "--name", Player);
        login.Exit.Should().Be(0, login.Output + login.Error);
        var account = login.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .First(line => line.Contains("offline:", StringComparison.Ordinal))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Last();
        (await launcher.RunAsync("account", "use", account, "--for", "minecraft")).Exit.Should().Be(0);
        await CreateInstanceAsync(launcher);
        var installed = await launcher.RunAsync(
            "minecraft", "instance", "install", Instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);
    }

    private sealed class DurableJavaHarness : IAsyncDisposable
    {
        private readonly HttpClient _client;
        private readonly StringWriter _output;
        private readonly StringWriter _error;

        private DurableJavaHarness(
            PluginHost host,
            CommandLineApplication app,
            HttpClient client,
            StringWriter output,
            StringWriter error,
            FixedJavaLocator locator)
        {
            Host = host;
            App = app;
            _client = client;
            _output = output;
            _error = error;
            Locator = locator;
        }

        private PluginHost Host { get; }
        private CommandLineApplication App { get; }
        public FixedJavaLocator Locator { get; }

        public static async Task<DurableJavaHarness> StartAsync(string database, StubJava java)
        {
            var store = new Platform.SqliteAppStore(database);
            var client = new HttpClient(new CannedHttp());
            var locator = new FixedJavaLocator(java.Path, 17);
            var minecraft = new MinecraftPlugin(
                client,
                new FixedSource(Vanilla.Component()),
                Path.Combine(Path.GetDirectoryName(database)!, "metadata"),
                javaLocator: locator);
            var vault = new InMemorySecretVault();
            var host = new PluginHost(
                store, new InMemoryEvents(), new InMemoryJobs(), vault);
            host.AddPlugin(
                PlatformVocabularyPlugin.PluginId,
                new PlatformVocabularyPlugin(),
                TrustLevel.Trusted);
            host.AddPlugin(MinecraftPlugin.Id, minecraft, TrustLevel.Signed);
            var accounts = TestAccounts.Attach(host, store, vault);
            host.AddPlugin(
                CliApp.MinecraftProductPlugin.Id,
                new CliApp.MinecraftProductPlugin(
                    accounts.Repository,
                    accounts.Service,
                    java: minecraft.JavaRuntimeFacade),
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
            return new DurableJavaHarness(
                host, app, client, output, error, locator);
        }

        public async Task CreateInstanceAsync()
        {
            var created = await RunAsync(
                "minecraft", "instance", "create", DisplayName, "--game-version", Vanilla.Version);
            if (created.Exit != 0)
                throw new InvalidOperationException(created.Output + created.Error);
        }

        public async Task<Launcher.Run> RunAsync(params string[] args)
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
                return new Launcher.Run(exit, _output.ToString(), _error.ToString());
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DeactivateAsync();
            _client.Dispose();
            _output.Dispose();
            _error.Dispose();
        }
    }
}
