using FluentAssertions;
using Re.Accounts;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class AccountProviderBoundaryTests
{
    [Fact]
    public async Task ALoginWithoutADraftIsARefusalNotANullReference()
    {
        var service = Service(new NullProvider());
        var add = () => service.AddAsync("null", new AccountLoginResult(null!));

        var error = await add.Should().ThrowAsync<AccountProviderException>();
        error.Which.Code.Should().Be("login-incomplete");
    }

    [Fact]
    public async Task ARefreshWithoutAResultIsARefusalNotANullReference()
    {
        var vault = new InMemorySecretVault();
        var store = new InMemoryStore();
        var accounts = new AccountRepository(store);
        var reference = await vault.StoreAsync(AccountCredentialCodec.Serialize(
            new AccountCredential { AccessToken = "old" }));
        await accounts.SaveAsync(new Account
        {
            Id = "null:steve",
            Provider = "null",
            Username = "Steve",
            CredentialHandle = reference.Value,
        });
        var service = new AccountService(
            accounts, Registry(new NullProvider()), () => vault);

        var refresh = () => service.RefreshAsync("null:steve");

        var error = await refresh.Should().ThrowAsync<AccountProviderException>();
        error.Which.Code.Should().Be("refresh-incomplete");
    }

    [Fact]
    public void NullCapabilitiesAreNotASupportedCapability()
    {
        var service = Service(new NullProvider());
        var account = new Account { Id = "null:steve", Provider = "null", Username = "Steve" };

        service.Supports(account, "anything").Should().BeFalse();
    }

    [Fact]
    public async Task NullCapabilitiesAreACapabilityRefusal()
    {
        var service = Service(new NullProvider());
        var account = new Account { Id = "null:steve", Provider = "null", Username = "Steve" };

        var acquire = () => service.AcquireAsync(account, "anything");

        var error = await acquire.Should().ThrowAsync<AccountProviderException>();
        error.Which.Code.Should().Be("capability-unavailable");
    }

    private static AccountService Service(IAccountProvider provider) =>
        new(new AccountRepository(new InMemoryStore()), Registry(provider),
            () => new InMemorySecretVault());

    private static AccountProviderRegistry Registry(IAccountProvider provider)
    {
        var registry = new AccountProviderRegistry();
        registry.Register(provider);
        return registry;
    }

    private sealed class NullProvider : IAccountProvider
    {
        public string Id => "null";
        public string DisplayName => "Null";
        public IReadOnlyCollection<string> Capabilities => null!;

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account, AccountCredential current, CancellationToken ct = default) =>
            Task.FromResult<AccountLoginResult>(null!);
    }
}
