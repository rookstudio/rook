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
            var fields = document.RootElement.GetProperty("data").GetProperty("fields")
                .EnumerateArray()
                .Select(field => (
                    field.GetProperty("label").GetString(),
                    field.GetProperty("value").GetString()))
                .ToArray();
            fields.Should().Contain(("Health", AccountHealthStates.Expired));
            fields.Should().Contain(("CanRefresh", "yes"));
            fields.Should().Contain(("AccountNext", "rl account refresh remote:steve"));
        }
        var text = await harness.RunAsync(["account", "list"]);
        text.Written.Should().Contain("Health").And.Contain(AccountHealthStates.Expired);

        var shown = await harness.RunAsync(["--json", "account", "show", "remote:steve"]);

        shown.Exit.Should().Be(0);
        using (var document = System.Text.Json.JsonDocument.Parse(shown.Written.Trim()))
        {
            var fields = document.RootElement.GetProperty("data").GetProperty("fields")
                .EnumerateArray()
                .Select(field => (
                    field.GetProperty("label").GetString(),
                    field.GetProperty("value").GetString()))
                .ToArray();
            fields.Should().Contain(("Health", AccountHealthStates.Expired));
            fields.Should().Contain(("CanRefresh", "yes"));
            fields.Should().Contain(("AccountNext", "rl account refresh remote:steve"));
        }
        var shownText = await harness.RunAsync(["account", "show", "remote:steve"]);
        shownText.Written.Should().Contain("Health")
            .And.Contain(AccountHealthStates.Expired)
            .And.Contain("rl account refresh remote:steve");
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
