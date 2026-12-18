using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Module.Accounts;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>The empty account list is a first-run page: it must name one command that works
/// before any provider module is installed, and add the provider sign-in only when a provider
/// is actually registered.</summary>
public sealed class AccountListPresentationTests
{
    [Fact]
    public async Task EmptyList_NamesTheOfflineLogin()
    {
        var harness = await BuildAsync(registerProvider: false);

        var run = await harness.RunAsync(["account", "list"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("No accounts yet.")
            .And.Contain("rl account login offline --name <name>")
            .And.NotContain("provider account can sign in");
    }

    [Fact]
    public async Task EmptyList_MentionsAProviderLoginOnlyWhenOneIsRegistered()
    {
        var harness = await BuildAsync(registerProvider: true);

        var run = await harness.RunAsync(["account", "list"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("rl account login offline --name <name>")
            .And.Contain("rl account login remote");
    }

    [Fact]
    public async Task ListAndShowSurfaceHealthFieldsAndNextCommand()
    {
        var harness = await BuildAsync(
            registerProvider: true,
            seed: accounts => accounts.SaveAsync(new Account
            {
                Id = "remote:steve",
                Provider = "remote",
                Username = "Steve",
                CredentialHandle = "handle",
                ExpiryUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
            }));

        var listed = await harness.RunAsync(["--json", "account", "list"]);

        listed.Exit.Should().Be(0);
        using (var document = System.Text.Json.JsonDocument.Parse(listed.Written.Trim()))
        {
            var account = document.RootElement.GetProperty("data").GetProperty("accounts")
                .EnumerateArray().Should().ContainSingle().Which;
            account.GetProperty("id").GetString().Should().Be("remote:steve");
            account.GetProperty("username").GetString().Should().Be("Steve");
            account.GetProperty("provider").GetString().Should().Be("remote");
            account.GetProperty("health").GetString().Should().Be(AccountHealthStates.Expired);
            account.GetProperty("canRefresh").GetBoolean().Should().BeTrue();
            account.GetProperty("accountNext").GetString().Should().Be("rl account refresh remote:steve");
            var health = document.RootElement.GetProperty("data").GetProperty("health")
                .EnumerateArray().Should().ContainSingle().Which;
            health.GetProperty("accountId").GetString().Should().Be("remote:steve");
            health.GetProperty("state").GetString().Should().Be(AccountHealthStates.Expired);
        }
        var text = await harness.RunAsync(["account", "list"]);
        text.Written.Should().Contain("Health").And.Contain(AccountHealthStates.Expired);

        var shown = await harness.RunAsync(["--json", "account", "show", "remote:steve"]);

        shown.Exit.Should().Be(0);
        using (var document = System.Text.Json.JsonDocument.Parse(shown.Written.Trim()))
        {
            var account = document.RootElement.GetProperty("data");
            account.GetProperty("id").GetString().Should().Be("remote:steve");
            account.GetProperty("username").GetString().Should().Be("Steve");
            account.GetProperty("provider").GetString().Should().Be("remote");
            account.GetProperty("health").GetString().Should().Be(AccountHealthStates.Expired);
            account.GetProperty("canRefresh").GetBoolean().Should().BeTrue();
            account.GetProperty("accountNext").GetString().Should().Be("rl account refresh remote:steve");
        }
        var shownText = await harness.RunAsync(["account", "show", "remote:steve"]);
        shownText.Written.Should().Contain("Health")
            .And.Contain(AccountHealthStates.Expired)
            .And.Contain("rl account refresh remote:steve");
    }

    [Fact]
    public async Task MissingAccountAndOfflineRefreshSurfaceRealErrorCodes()
    {
        var harness = await BuildAsync(
            registerProvider: false,
            seed: accounts => accounts.SaveAsync(new Account
            {
                Id = "offline:steve",
                Provider = "offline",
                Username = "Steve",
            }));

        var missing = await harness.RunAsync(["--json", "account", "show", "missing"]);
        missing.Exit.Should().Be(1);
        using (var document = System.Text.Json.JsonDocument.Parse(missing.Written.Trim()))
        {
            document.RootElement.GetProperty("diagnostics").EnumerateArray().First()
                .GetProperty("code").GetString().Should().Be("account.not-found");
        }

        var refresh = await harness.RunAsync(["--json", "account", "refresh", "offline:steve"]);
        refresh.Exit.Should().Be(1);
        using (var document = System.Text.Json.JsonDocument.Parse(refresh.Written.Trim()))
        {
            document.RootElement.GetProperty("diagnostics").EnumerateArray().First()
                .GetProperty("code").GetString().Should().Be("account.refresh-unavailable");
        }
    }

    [Fact]
    public async Task RefreshMachinePayloadCarriesCredentialCleanupPending()
    {
        var accounts = new AccountRepository(new InMemoryStore());
        var providers = new AccountProviderRegistry();
        providers.Register(new RefreshProvider());
        var vault = new InMemorySecretVault();
        var reference = await vault.StoreAsync(AccountCredentialCodec.Serialize(
            new AccountCredential { AccessToken = "old-token" }));
        await accounts.SaveAsync(new Account
        {
            Id = "remote:steve",
            Provider = "remote",
            Username = "Steve",
            ProfileId = "steve",
            CredentialHandle = reference.Value,
        });
        var service = new AccountService(accounts, providers, () => new DeleteFailingVault(vault));
        var plugin = new AccountProductPlugin(accounts, service, providers, _ => { });
        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (AccountProductPlugin.Id, plugin, TrustLevel.Trusted));

        var json = await harness.RunAsync(["--json", "account", "refresh", "remote:steve"]);

        json.Exit.Should().Be(0, json.Written);
        using (var document = System.Text.Json.JsonDocument.Parse(json.Written.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("id").GetString().Should().Be("remote:steve");
            data.GetProperty("health").GetString().Should().Be(
                AccountHealthStates.Fresh);
            data.GetProperty("credentialCleanupPending").GetBoolean().Should().BeTrue();
        }
        var human = await harness.RunAsync(["account", "refresh", "remote:steve"]);
        human.Exit.Should().Be(0, human.Written);
        human.Written.Should().Contain("Credential cleanup").And.Contain("pending");
    }

    private static async Task<SurfaceFixture.CliHarness> BuildAsync(
        bool registerProvider,
        Func<AccountRepository, Task>? seed = null)
    {
        var accounts = new AccountRepository(new InMemoryStore());
        var providers = new AccountProviderRegistry();
        providers.Register(new OfflineAccountProvider());
        if (registerProvider)
            providers.Register(new FakeProvider());
        if (seed is not null)
            await seed(accounts);
        var service = new AccountService(accounts, providers, () => new InMemorySecretVault());
        var plugin = new AccountProductPlugin(accounts, service, providers, _ => { });
        return await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (AccountProductPlugin.Id, plugin, TrustLevel.Trusted));
    }

    private sealed class RefreshProvider : IAccountProvider
    {
        public string Id => "remote";
        public string DisplayName => "Remote provider";
        public IReadOnlyCollection<string> Capabilities => [];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("this provider only refreshes");

        public Task<AccountLoginResult> RefreshAsync(
            Account account, AccountCredential current, CancellationToken ct = default) =>
            Task.FromResult(new AccountLoginResult(
                new AccountDraft(
                    "steve",
                    "Steve",
                    "steve",
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    DateTimeOffset.UtcNow.AddHours(1)),
                new AccountCredential { AccessToken = "new-token" }));
    }

    private sealed class DeleteFailingVault(ISecretVault inner) : ISecretVault
    {
        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
            inner.StoreAsync(value, ct);

        public Task<T> UseAsync<T>(
            SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default) =>
            inner.UseAsync(reference, use, ct);

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
            Task.FromException(new IOException("vault busy"));
    }

    private sealed class FakeProvider : IAccountProvider
    {
        public string Id => "remote";

        public string DisplayName => "Remote provider";

        public IReadOnlyCollection<string> Capabilities => [];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException("the empty-list presentation never signs in");

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) =>
            throw new NotSupportedException("the empty-list presentation never refreshes");
    }
}
