using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class AccountCapabilitySelectionTests
{
    [Fact]
    public async Task PreferredConsumerSelectionWinsOverDefaultWhenCapable()
    {
        var fixture = new SelectionFixture();
        var preferred = await fixture.AddAsync("provider:a", "provider", "Preferred");
        var fallback = await fixture.AddAsync("provider:b", "provider", "Fallback");
        await fixture.Accounts.SelectAsync(fallback.Id, "default");
        await fixture.Accounts.SelectAsync(preferred.Id, "game");

        var selected = await fixture.Service.GetSelectedForCapabilityAsync("game-session", "game");

        selected.Should().BeEquivalentTo(preferred);
    }

    [Fact]
    public async Task NonCapablePreferredSelectionFallsBackToDefault()
    {
        var fixture = new SelectionFixture();
        var preferred = await fixture.AddAsync("other:a", "other", "Preferred");
        var fallback = await fixture.AddAsync("provider:b", "provider", "Fallback");
        await fixture.Accounts.SelectAsync(fallback.Id, "default");
        await fixture.Accounts.SelectAsync(preferred.Id, "game");

        var selected = await fixture.Service.GetSelectedForCapabilityAsync("game-session", "game");

        selected.Should().BeEquivalentTo(fallback);
    }

    [Fact]
    public async Task MissingPreferredBindingUsesDefault()
    {
        var fixture = new SelectionFixture();
        var fallback = await fixture.AddAsync("provider:b", "provider", "Fallback");
        await fixture.Accounts.SelectAsync(fallback.Id, "default");

        var selected = await fixture.Service.GetSelectedForCapabilityAsync(
            "game-session", "unbound-consumer");
        var asDefault = await fixture.Service.GetSelectedForCapabilityAsync(
            "game-session", "default");
        var withoutPreference = await fixture.Service.GetSelectedForCapabilityAsync("game-session");

        selected.Should().BeEquivalentTo(fallback);
        asDefault.Should().BeEquivalentTo(fallback);
        withoutPreference.Should().BeEquivalentTo(fallback);
    }

    [Fact]
    public async Task NonCapableDefaultScansOtherConsumerSelectionsInStableOrder()
    {
        var fixture = new SelectionFixture();
        var nonCapable = await fixture.AddAsync("other:a", "other", "NonCapable");
        var late = await fixture.AddAsync("provider:z", "provider", "Late");
        var early = await fixture.AddAsync("provider:a", "provider", "Early");
        await fixture.Accounts.SelectAsync(nonCapable.Id, "default");
        await fixture.Accounts.SelectAsync(late.Id, "zeta");
        await fixture.Accounts.SelectAsync(early.Id, "alpha");

        var selected = await fixture.Service.GetSelectedForCapabilityAsync("game-session", "absent");

        selected.Should().BeEquivalentTo(early);
    }

    [Fact]
    public async Task OfflineAccountsAreSkippedEvenWhenAProviderAdvertisesTheCapability()
    {
        var fixture = new SelectionFixture(includeOfflineCapability: true);
        var offline = await fixture.AddAsync(
            "offline:steve", AccountProviders.Offline, "Steve");
        var online = await fixture.AddAsync("provider:a", "provider", "Online");
        await fixture.Accounts.SelectAsync(offline.Id, "default");
        await fixture.Accounts.SelectAsync(online.Id, "game");

        var selected = await fixture.Service.GetSelectedForCapabilityAsync("game-session", "game");

        selected.Should().BeEquivalentTo(online);
    }

    [Fact]
    public async Task OfflineOnlySelectionIsRefused()
    {
        var fixture = new SelectionFixture(includeOfflineCapability: true);
        var offline = await fixture.AddAsync(
            "offline:steve", AccountProviders.Offline, "Steve");
        await fixture.Accounts.SelectAsync(offline.Id, "default");

        var selected = await fixture.Service.GetSelectedForCapabilityAsync("game-session");

        selected.Should().BeNull();
    }

    [Fact]
    public async Task NoCapableSelectionReturnsNullWithoutReadingTheVault()
    {
        var fixture = new SelectionFixture();
        var other = await fixture.AddAsync("other:a", "other", "Other");
        await fixture.Accounts.SelectAsync(other.Id, "default");

        var wrongCase = await fixture.Service.GetSelectedForCapabilityAsync("Game-Session");
        var missing = await fixture.Service.GetSelectedForCapabilityAsync("unknown-capability");

        wrongCase.Should().BeNull();
        missing.Should().BeNull();
        fixture.VaultReads.Should().Be(0);
    }

    [Fact]
    public async Task ArbitraryCapabilitySelectionReturnsMetadataOnly()
    {
        var fixture = new SelectionFixture(extraCapability: "sunrise-play");
        var account = await fixture.AddAsync("provider:a", "provider", "Player");
        await fixture.Accounts.SelectAsync(account.Id, "sunrise");

        var selected = await fixture.Service.GetSelectedForCapabilityAsync(
            "sunrise-play", "sunrise");

        selected.Should().BeEquivalentTo(account);
        selected!.CredentialHandle.Should().Be("opaque-handle");
        fixture.VaultReads.Should().Be(0);
    }

    [Fact]
    public async Task ConcurrentSelectionsAreIndependent()
    {
        var fixture = new SelectionFixture();
        var first = await fixture.AddAsync("provider:first", "provider", "First");
        var second = await fixture.AddAsync("provider:second", "provider", "Second");
        await fixture.Accounts.SelectAsync(first.Id, "consumer-a");
        await fixture.Accounts.SelectAsync(second.Id, "consumer-b");

        var results = await Task.WhenAll(
            Enumerable.Range(0, 20).Select(index => fixture.Service
                .GetSelectedForCapabilityAsync(
                    "game-session",
                    index % 2 == 0 ? "consumer-a" : "consumer-b")));

        for (var index = 0; index < results.Length; index++)
        {
            results[index]!.Id.Should().Be((index % 2 == 0 ? first : second).Id);
        }
    }

    [Fact]
    public async Task BrokerDefaultInterfaceImplementationReturnsNoAccount()
    {
        IAccountSessionBroker broker = new MinimalBroker();

        var selected = await broker.GetSelectedForCapabilityAsync("game-session");

        selected.Should().BeNull();
    }

    private sealed class SelectionFixture
    {
        public SelectionFixture(
            bool includeOfflineCapability = false,
            string? extraCapability = null)
        {
            Accounts = new AccountRepository(new InMemoryStore());
            var registry = new AccountProviderRegistry();
            IReadOnlyCollection<string> capabilities = extraCapability is null
                ? ["game-session"]
                : ["game-session", extraCapability];
            registry.Register(new StubProvider("provider", capabilities));
            registry.Register(new StubProvider("other", ["other"]));
            registry.Register(new StubProvider(
                AccountProviders.Offline,
                includeOfflineCapability ? ["game-session"] : []));
            Service = new AccountService(
                Accounts,
                registry,
                () =>
                {
                    VaultReads++;
                    return new InMemorySecretVault();
                });
        }

        public AccountRepository Accounts { get; }
        public AccountService Service { get; }
        public int VaultReads { get; private set; }

        public async Task<Account> AddAsync(string id, string provider, string username)
        {
            var account = new Account
            {
                Id = id,
                Provider = provider,
                Username = username,
                CredentialHandle = provider == AccountProviders.Offline ? null : "opaque-handle",
            };
            await Accounts.SaveAsync(account);
            return account;
        }
    }

    private sealed class StubProvider(
        string id,
        IReadOnlyCollection<string> capabilities) : IAccountProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyCollection<string> Capabilities => capabilities;

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class MinimalBroker : IAccountSessionBroker
    {
        public Task<AccountSession> AcquireAsync(
            Account account,
            IReadOnlyCollection<string> capabilities,
            CancellationToken ct = default) =>
            Task.FromException<AccountSession>(new NotSupportedException());

        public bool Supports(Account account, string capability) => false;

        public Task<string> ReadAccessTokenAsync(
            AccountSession session,
            CancellationToken ct = default) =>
            Task.FromException<string>(new NotSupportedException());

        public Task<AccountSessionLease> AcquireMaterialAsync(
            Account account,
            string capability,
            IReadOnlyDictionary<string, string>? parameters = null,
            CancellationToken ct = default) =>
            Task.FromException<AccountSessionLease>(new NotSupportedException());
    }
}
