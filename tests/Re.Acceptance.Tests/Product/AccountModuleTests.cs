extern alias platformlocal;

using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Accounts.ElyBy;
using Re.Accounts.Microsoft;
using Re.Accounts.Minecraft;
using Re.Cli;
using Re.Host;
using Re.Module.Accounts;
using Re.Testing;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Acceptance.Tests.Product;

public sealed class AccountModuleTests
{
    [Fact]
    public async Task OfflineAccountAndConsumerBindingWorkThroughTheGlobalSurface()
    {
        await using var harness = await AccountHarness.StartAsync();

        var login = await harness.RunAsync("account", "login", "offline", "--name", "Steve");
        login.Exit.Should().Be(0, login.Output + login.Error);
        login.Output.Should().Contain("offline:steve");

        var use = await harness.RunAsync(
            "account", "use", "Steve", "--for", "minecraft");
        use.Exit.Should().Be(0, use.Output + use.Error);
        use.Output.Should().Contain("minecraft");

        var bindings = await harness.RunAsync("account", "bindings");
        bindings.Exit.Should().Be(0);
        bindings.Output.Should().Contain("minecraft").And.Contain("offline:steve");

        var selected = await harness.Accounts.GetSelectedAsync("minecraft");
        selected.Should().NotBeNull();
        selected!.Username.Should().Be("Steve");
        selected.IsOffline.Should().BeTrue();
    }

    [Fact]
    public async Task MissingProviderIsReportedWithoutInventingAnAccount()
    {
        await using var harness = await AccountHarness.StartAsync();

        var login = await harness.RunAsync("account", "login", "microsoft");

        login.Exit.Should().Be(1);
        login.Output.Should().Contain("account.provider-unavailable");
        (await harness.Accounts.ListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AccountCannotUseACapabilityItsProviderDidNotAdvertise()
    {
        await using var harness = await AccountHarness.StartAsync(
            new FakeProvider("steam", "Steam", "steam:ticket"));
        var account = await harness.Service.AddAsync(
            "steam",
            new AccountLoginResult(
                new AccountDraft("steam-1", "SteamUser", "steam-1"),
                new AccountCredential { AccessToken = "steam-token" }));

        var acquire = () => harness.Service.AcquireAsync(account, "minecraft:java-session");

        await acquire.Should().ThrowAsync<AccountProviderException>()
            .Where(exception => exception.Code == "capability-unavailable");
        var session = await harness.Service.AcquireAsync(account, "steam:ticket");
        session.Provider.Should().Be("steam");
        session.Capability.Should().Be("steam:ticket");
    }

    [Fact]
    public async Task ElyByFlavorIsNotAcceptedAsTheMojangSessionSunriseRequests()
    {
        await using var harness = await AccountHarness.StartAsync(
            new FakeProvider("elyby", "Ely.by", "minecraft:elyby-session"));
        var account = await harness.Service.AddAsync(
            "elyby",
            new AccountLoginResult(
                new AccountDraft("elyby-1", "ElyUser", "elyby-1"),
                new AccountCredential { AccessToken = "elyby-token" }));

        harness.Service.Supports(account, "minecraft:java-session").Should().BeFalse();
        harness.Service.Supports(account, "minecraft:elyby-session").Should().BeTrue();
        var sunriseRequest = () => harness.Service.AcquireAsync(
            account,
            "minecraft:java-session");
        await sunriseRequest.Should().ThrowAsync<AccountProviderException>()
            .Where(exception => exception.Code == "capability-unavailable");

        var minecraftRequest = await harness.Service.AcquireAsync(
            account,
            ["minecraft:java-session", "minecraft:elyby-session"]);
        minecraftRequest.Capability.Should().Be("minecraft:elyby-session");
    }

    [Fact]
    public async Task LegacyMinecraftAccountRecordIsReadByTheGenericDirectory()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-account-migration", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new platformlocal::Re.Platform.Local.SqliteAppStore(
                Path.Combine(root, "product.db"));
            var legacy = new MinecraftAccount
            {
                Id = "offline:550e8400-e29b-41d4-a716-446655440000",
                Provider = MinecraftAccountProviders.Offline,
                Username = "Legacy_Player",
                ProfileId = "550e8400-e29b-41d4-a716-446655440000",
            };
            await store.SetAsync(
                new EntityRef("account:minecraft", legacy.Id),
                legacy);
            await store.SetAsync(
                new EntityRef("account:binding", "default"),
                new AccountBinding("default", legacy.Id));
            await using var harness = await AccountHarness.StartAsync(store);

            var selected = await harness.Accounts.GetSelectedAsync("minecraft");

            selected.Should().NotBeNull();
            selected!.Id.Should().Be(legacy.Id);
            selected.Username.Should().Be("Legacy_Player");
            selected.Provider.Should().Be(AccountProviders.Offline);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ShippingProvidersAdvertiseDifferentMinecraftSessionFlavors()
    {
        using var http = new HttpClient();
        var microsoft = new MicrosoftAccountProvider(http, "client-id");
        var elyBy = new ElyByAccountProvider(http, "client-id");

        microsoft.Capabilities.Should().Contain("minecraft:java-session");
        microsoft.Capabilities.Should().NotContain("minecraft:elyby-session");
        elyBy.Capabilities.Should().Contain("minecraft:elyby-session");
        elyBy.Capabilities.Should().NotContain("minecraft:java-session");
    }

    private sealed class AccountHarness : IAsyncDisposable
    {
        private readonly StringWriter _output;
        private readonly StringWriter _error;
        private readonly CommandLineApplication _app;

        private AccountHarness(
            PluginHost host,
            AccountRepository accounts,
            AccountService service,
            CommandLineApplication app,
            StringWriter output,
            StringWriter error)
        {
            Host = host;
            Accounts = accounts;
            Service = service;
            _app = app;
            _output = output;
            _error = error;
        }

        public PluginHost Host { get; }
        public AccountRepository Accounts { get; }
        public AccountService Service { get; }

        public static Task<AccountHarness> StartAsync(params IAccountProvider[] providers) =>
            StartAsync(new InMemoryStore(), providers);

        public static async Task<AccountHarness> StartAsync(
            IStore store,
            params IAccountProvider[] providers)
        {
            var host = new PluginHost(
                store, new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
            var registry = new AccountProviderRegistry();
            registry.Register(new OfflineAccountProvider());
            foreach (var provider in providers)
                registry.Register(provider);
            var accounts = new AccountRepository(
                store,
                new LegacyMinecraftAccountReader(store));
            ISecretVault? vault = null;
            var service = new AccountService(
                accounts,
                registry,
                () => vault ?? throw new InvalidOperationException("test vault is inactive"));
            host.AddPlugin(
                AccountProductPlugin.Id,
                new AccountProductPlugin(accounts, service, registry, value => vault = value),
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
            return new AccountHarness(host, accounts, service, app, output, error);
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
                var exit = await _app.RunAsync(["--json", .. args]);
                return new Run(exit, _output.ToString(), _error.ToString());
            }
            finally
            {
                AnsiConsole.Console = previous;
            }
        }

        public ValueTask DisposeAsync() => new(Host.DeactivateAsync());
    }

    private sealed record Run(int Exit, string Output, string Error);

    private sealed class FakeProvider(string id, string name, params string[] capabilities)
        : IAccountProvider
    {
        public string Id => id;
        public string DisplayName => name;
        public IReadOnlyCollection<string> Capabilities => capabilities;

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(new AccountLoginResult(
                new AccountDraft("fake-account", "FakeUser"),
                new AccountCredential { AccessToken = "fake-token" }));

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) =>
            Task.FromResult(new AccountLoginResult(
                new AccountDraft("fake-account", "FakeUser"),
                current));
    }
}
