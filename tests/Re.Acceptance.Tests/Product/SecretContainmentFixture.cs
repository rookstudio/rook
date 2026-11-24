extern alias platformlocal;

using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Host;
using Re.Kernel;
using Re.Testing;
using ReLib.Engine.Abstractions.Java;
using Respect.CommandLine;
using Spectre.Console;
using ProductPaths = platformlocal::Re.Platform.Local.ProductPaths;
using SqliteAppStore = platformlocal::Re.Platform.Local.SqliteAppStore;

namespace Re.Acceptance.Tests.Product;

internal sealed class SecretContainmentFixture : IAsyncDisposable
{
    private const long FileLimit = 8 * 1024 * 1024;
    private const long ScanLimit = 64 * 1024 * 1024;
    private readonly HttpClient _client;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly string _root;

    private SecretContainmentFixture(
        PluginHost host,
        AccountRepository accounts,
        RecordingVault vault,
        KernelWorkspace workspace,
        ProductPaths paths,
        CannedHttp transport,
        HttpClient client,
        StubJava java,
        string root)
    {
        Host = host;
        Accounts = accounts;
        Vault = vault;
        Workspace = workspace;
        Paths = paths;
        Transport = transport;
        Java = java;
        _client = client;
        _root = root;
    }

    public string Root => _root;
    public PluginHost Host { get; }
    public AccountRepository Accounts { get; }
    public RecordingVault Vault { get; }
    public CommandLineApplication App { get; private set; } = null!;
    public KernelWorkspace Workspace { get; }
    public ProductPaths Paths { get; }
    public CannedHttp Transport { get; }
    public StubJava Java { get; }

    public static async Task<SecretContainmentFixture> StartAsync()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-secret-containment", Guid.NewGuid().ToString("N"));
        var paths = new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"));
        var workspace = new KernelWorkspace(Path.Combine(root, "kernel"));
        var java = StubJava.Write(Path.Combine(root, "runtime", "bin"));
        java.WriteRelease(17);
        ConfigureNonRecordingProcess(java);
        var javaLocator = new FixedJavaLocator(java.Path, 17);
        var transport = Vanilla.Transport();
        var client = new HttpClient(transport);
        var store = new SqliteAppStore(paths.Store);
        var vault = new RecordingVault();
        var host = new PluginHost(
            store, new InMemoryEvents(), new InMemoryJobs(), vault);

        void Add(PluginId id, IPlugin plugin, TrustLevel claimed) =>
            host.AddPlugin(id, plugin, PlatformTrust.Clamp(id, claimed));

        Add(PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
        Add(
            ReCliPlugin.PluginId,
            new ReCliPlugin(
                host,
                new GameContextResolver(store, paths.Config),
                workspace,
                new HttpFetcher(client)),
            TrustLevel.Trusted);
        var minecraft = new MinecraftPlugin(
            client,
            new FixedSource(Vanilla.Component()),
            Path.Combine(paths.Cache, "metadata"),
            javaLocator: javaLocator);
        Add(MinecraftPlugin.Id, minecraft, TrustLevel.Signed);
        var accounts = TestAccounts.Attach(
            host,
            store,
            vault,
            new TestAccountProvider("minecraft:java-session", "minecraft:elyby-session"));
        var reconciliation = new ReconciliationWorkflow(host, workspace, new HttpFetcher(client));
        var launch = new LaunchWorkflow(host, workspace, reconciliation);
        Add(
            Re.Cli.App.MinecraftProductPlugin.Id,
            new Re.Cli.App.MinecraftProductPlugin(
                accounts.Repository,
                accounts.Service,
                reconciliation,
                launch,
                java: minecraft.JavaRuntimeFacade),
            TrustLevel.Signed);
        await host.BuildAsync();

        var fixture = new SecretContainmentFixture(
            host,
            accounts.Repository,
            vault,
            workspace,
            paths,
            transport,
            client,
            java,
            root);
        fixture.App = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl-secret-test",
            StandardOutput = fixture._output,
            StandardError = fixture._error,
            Terminal = TerminalCapabilities.Plain,
        });
        return fixture;
    }

    public async Task<Account> SeedAccountAsync(string access, string refresh)
    {
        var accountVault = Host.SecretsFor(Re.Module.Accounts.AccountProductPlugin.Id);
        var credential = await accountVault.StoreAsync(AccountCredentialCodec.Serialize(
            new AccountCredential
            {
                AccessToken = access,
                RefreshToken = refresh,
            }));
        var account = new Account
        {
            Id = "microsoft:550e8400-e29b-41d4-a716-446655440000",
            Provider = AccountProviders.Microsoft,
            ProfileId = "550e8400-e29b-41d4-a716-446655440000",
            Username = "ContainmentUser",
            ExpiryUtc = DateTimeOffset.UtcNow.AddHours(1),
            CredentialHandle = credential.Value,
        };
        await Accounts.SaveAsync(account);
        await Accounts.SelectAsync(account.Id);
        return account;
    }

    public async Task PrepareInstanceAsync(string instance)
    {
        (await RunAsync(
            "minecraft", "instance", "create", instance, "--game-version", Vanilla.Version))
            .Exit.Should().Be(0);
        var installed = await RunAsync(
            "minecraft", "instance", "install", instance, "--allow-sources", "all");
        installed.Exit.Should().Be(0, installed.Output + installed.Error);
    }

    public Task<Run> RunAsync(params string[] args) =>
        RunAsync(args, CancellationToken.None);

    public async Task<Run> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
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
            var exit = await App.RunAsync(args, ct);
            return new Run(exit, _output.ToString(), _error.ToString());
        }
        finally
        {
            AnsiConsole.Console = previous;
        }
    }

    public async Task<IReadOnlyList<string>> ReadJournalDiagnosticsAsync()
    {
        await using var session = new KernelSession(Workspace, []);
        var journal = await session.ReadJournalAsync(CancellationToken.None);
        return journal.Select(entry => JsonSerializer.Serialize(entry)).ToArray();
    }

    public void AssertNoSentinels(
        IEnumerable<string> sentinels,
        params (string Name, string Value)[] output)
    {
        var needles = sentinels.Select(Encoding.UTF8.GetBytes).ToArray();
        foreach (var (name, value) in output)
            AssertClean(name, Encoding.UTF8.GetBytes(value), needles);

        long scanned = 0;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            var length = new FileInfo(file).Length;
            length.Should().BeLessThanOrEqualTo(
                FileLimit, $"runtime artifact '{file}' must remain bounded for a hermetic scan");
            scanned += length;
            scanned.Should().BeLessThanOrEqualTo(
                ScanLimit, "the runtime fixture must not create an unbounded artifact corpus");
            AssertClean(file, File.ReadAllBytes(file), needles);
        }
    }

    private static void AssertClean(string name, byte[] bytes, IReadOnlyList<byte[]> needles)
    {
        foreach (var needle in needles)
            bytes.AsSpan().IndexOf(needle).Should().Be(
                -1, $"runtime artifact or output '{name}' must not contain secret bytes");
    }

    private static void ConfigureNonRecordingProcess(StubJava java)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(
                java.Path,
                $"@echo off\r\n> \"{java.Record}\" echo launched\r\nexit /b 0\r\n");
            return;
        }

        File.WriteAllText(
            java.Path,
            $"#!/bin/sh\nprintf 'launched\\n' > \"{java.Record}\"\nexit 0\n");
        File.SetUnixFileMode(
            java.Path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DeactivateAsync();
        _client.Dispose();
        _output.Dispose();
        _error.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    public sealed record Run(int Exit, string Output, string Error);

    internal sealed class RecordingVault : ISecretVault
    {
        private readonly Dictionary<SecretRef, string> _values = [];
        private int _next;

        public int Uses { get; private set; }
        public int ActiveCallbacks { get; private set; }
        public bool ThrowFromUse { get; set; }

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var reference = new SecretRef($"credential-{++_next}");
            _values[reference] = value;
            return Task.FromResult(reference);
        }

        public async Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Uses++;
            ActiveCallbacks++;
            try
            {
                if (ThrowFromUse)
                    throw new InvalidOperationException(_values[reference]);
                return await use(_values[reference]);
            }
            finally
            {
                ActiveCallbacks--;
            }
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _values.Remove(reference);
            return Task.CompletedTask;
        }
    }
}
