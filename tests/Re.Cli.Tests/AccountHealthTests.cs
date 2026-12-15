using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class AccountHealthTests
{
    [Fact]
    public void ReportsOfflineWithoutLookingAtAProviderOrVault()
    {
        var fixture = new Fixture("offline", ["game-session"]);
        var account = fixture.Account("offline:steve", AccountProviders.Offline, expiry: null);

        var health = fixture.Service.GetHealth(account);

        health.State.Should().Be(AccountHealthStates.Offline);
        health.CanRefresh.Should().BeFalse();
        health.Next.Should().BeNull();
        fixture.VaultAccesses.Should().Be(0);
        fixture.Provider.RefreshCalls.Should().Be(0);
    }

    [Fact]
    public void ReportsProviderUnavailableWhenTheProviderIsMissing()
    {
        var fixture = new Fixture("remote", ["game-session"], registerProvider: false);
        var account = fixture.Account("remote:steve", "remote");

        var health = fixture.Service.GetHealth(account);

        health.State.Should().Be(AccountHealthStates.ProviderUnavailable);
        health.CanRefresh.Should().BeFalse();
        health.Next.Should().Be("rl account login remote");
    }

    [Fact]
    public void ReportsCapabilityUnavailableWithoutRefreshing()
    {
        var fixture = new Fixture("remote", ["other"]);
        var account = fixture.Account("remote:steve", "remote", credential: "handle");

        var health = fixture.Service.GetHealth(account, "game-session");

        health.State.Should().Be(AccountHealthStates.CapabilityUnavailable);
        health.CanRefresh.Should().BeFalse();
        fixture.VaultAccesses.Should().Be(0);
        fixture.Provider.RefreshCalls.Should().Be(0);
    }

    [Fact]
    public void ReportsNeedsSignInWithoutACredentialHandle()
    {
        var fixture = new Fixture("remote", ["game-session"]);
        var account = fixture.Account("remote:steve", "remote", credential: null);

        var health = fixture.Service.GetHealth(account);

        health.State.Should().Be(AccountHealthStates.NeedsSignIn);
        health.CanRefresh.Should().BeFalse();
        health.Next.Should().Be("rl account login remote");
    }

    [Fact]
    public void ReportsExpiredExpiringAndFreshFromExpiry()
    {
        var fixture = new Fixture("remote", ["game-session"]);
        var now = DateTimeOffset.UtcNow;

        var expired = fixture.Service.GetHealth(fixture.Account(
            "remote:old", "remote", expiry: now.AddMinutes(-1), credential: "handle"));
        expired.State.Should().Be(AccountHealthStates.Expired);
        expired.CanRefresh.Should().BeTrue();
        expired.Next.Should().Be("rl account refresh remote:old");

        var expiring = fixture.Service.GetHealth(fixture.Account(
            "remote:soon", "remote", expiry: now.AddMinutes(1), credential: "handle"));
        expiring.State.Should().Be(AccountHealthStates.Expiring);
        expiring.CanRefresh.Should().BeTrue();
        expiring.Next.Should().Be("rl account refresh remote:soon");

        var fresh = fixture.Service.GetHealth(fixture.Account(
            "remote:fresh", "remote", expiry: now.AddMinutes(30), credential: "handle"));
        fresh.State.Should().Be(AccountHealthStates.Fresh);
        fresh.CanRefresh.Should().BeTrue();
        fresh.Next.Should().BeNull();

        var unknownExpiry = fixture.Service.GetHealth(fixture.Account(
            "remote:unknown", "remote", expiry: null, credential: "handle"));
        unknownExpiry.State.Should().Be(AccountHealthStates.Fresh);
        unknownExpiry.CanRefresh.Should().BeTrue();
        unknownExpiry.Next.Should().BeNull();
    }

    [Fact]
    public async Task GetHealthNeitherRefreshesNorMutatesTheStoredAccount()
    {
        var fixture = new Fixture("remote", ["game-session"]);
        var expiry = DateTimeOffset.UtcNow.AddSeconds(30);
        var account = fixture.Account(
            "remote:mutate", "remote", expiry: expiry, credential: "handle");
        await fixture.Accounts.SaveAsync(account);
        fixture.VaultAccesses = 0;

        var health = fixture.Service.GetHealth(account, "game-session");

        health.State.Should().Be(AccountHealthStates.Expiring);
        fixture.VaultAccesses.Should().Be(0);
        fixture.VaultFactoryCalls.Should().Be(0);
        fixture.Provider.RefreshCalls.Should().Be(0);
        var stored = await fixture.Accounts.GetAsync(account.Id);
        stored.Should().Be(account);
    }

    private sealed class Fixture
    {
        public Fixture(
            string providerId,
            IReadOnlyCollection<string> capabilities,
            bool registerProvider = true)
        {
            Provider = new FakeProvider(providerId, capabilities);
            var providers = new AccountProviderRegistry();
            if (registerProvider)
                providers.Register(Provider);
            Accounts = new AccountRepository(new InMemoryStore());
            Vault = new CountingVault();
            Service = new AccountService(Accounts, providers, () =>
            {
                VaultFactoryCalls++;
                return Vault;
            });
        }

        public AccountRepository Accounts { get; }
        public CountingVault Vault { get; }
        public FakeProvider Provider { get; }
        public AccountService Service { get; }
        public int VaultAccesses
        {
            get => Vault.Accesses;
            set => Vault.Accesses = value;
        }
        public int VaultFactoryCalls { get; private set; }

        public Account Account(
            string id,
            string provider,
            DateTimeOffset? expiry = null,
            string? credential = "handle")
        {
            if (provider == AccountProviders.Offline)
                credential = null;
            return new Account
            {
                Id = id,
                Provider = provider,
                Username = id.Split(':')[^1],
                ExpiryUtc = expiry,
                CredentialHandle = credential,
            };
        }
    }

    private sealed class FakeProvider(string id, IReadOnlyCollection<string> capabilities)
        : IAccountProvider
    {
        public int RefreshCalls { get; private set; }
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyCollection<string> Capabilities => capabilities;

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account, AccountCredential current, CancellationToken ct = default)
        {
            RefreshCalls++;
            throw new NotSupportedException();
        }
    }

    private sealed class CountingVault : ISecretVault
    {
        public int Accesses { get; set; }

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            Accesses++;
            throw new NotSupportedException();
        }

        public Task<T> UseAsync<T>(
            SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default)
        {
            Accesses++;
            throw new NotSupportedException();
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            Accesses++;
            throw new NotSupportedException();
        }
    }
}
