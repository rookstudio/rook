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
            .And.Contain("rl account login elyby");
    }

    private static async Task<SurfaceFixture.CliHarness> BuildAsync(bool registerProvider)
    {
        var accounts = new AccountRepository(new InMemoryStore());
        var providers = new AccountProviderRegistry();
        providers.Register(new OfflineAccountProvider());
        if (registerProvider)
            providers.Register(new FakeProvider());
        var service = new AccountService(accounts, providers, () => new InMemorySecretVault());
        var plugin = new AccountProductPlugin(accounts, service, providers, _ => { });
        return await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (AccountProductPlugin.Id, plugin, TrustLevel.Trusted));
    }

    private sealed class FakeProvider : IAccountProvider
    {
        public string Id => "elyby";

        public string DisplayName => "Ely.by";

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
