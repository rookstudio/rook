using Re.Abi;
using Re.Accounts;
using Re.Host;
using Re.Module.Accounts;

namespace Re.Acceptance.Tests;

/// <summary>Test composition for the account module. Production discovers the same plugin from
/// <c>modules/accounts</c>; tests register it directly so they can seed offline or provider-backed
/// accounts without a network login.</summary>
internal sealed class TestAccounts
{
    private ISecretVault? _activeVault;

    private TestAccounts(
        AccountRepository repository,
        AccountProviderRegistry providers,
        AccountService service)
    {
        Repository = repository;
        Providers = providers;
        Service = service;
        OfflineAccounts = new OfflineAccountProvisioner(repository, service, providers);
    }

    public AccountRepository Repository { get; }
    public AccountProviderRegistry Providers { get; }
    public AccountService Service { get; }

    /// <summary>The neutral offline provisioner a game module consumes.</summary>
    public IOfflineAccounts OfflineAccounts { get; }

    public static TestAccounts Attach(
        PluginHost host,
        IStore store,
        ISecretVault vault,
        params IAccountProvider[] providers)
    {
        var registry = new AccountProviderRegistry();
        registry.Register(new OfflineAccountProvider());
        foreach (var provider in providers)
            registry.Register(provider);

        var repository = new AccountRepository(store);
        TestAccounts? result = null;
        var service = new AccountService(
            repository,
            registry,
            () => result?._activeVault ?? throw new InvalidOperationException(
                "The account vault is not active."));
        result = new TestAccounts(repository, registry, service);
        host.AddPlugin(
            AccountProductPlugin.Id,
            new AccountProductPlugin(
                repository,
                service,
                registry,
                active => result._activeVault = active),
            TrustLevel.Signed);
        return result;
    }

    public async Task<Account> LoginOfflineAsync(string name)
    {
        var account = await Service.AddAsync(
            AccountProviders.Offline,
            new AccountLoginResult(new AccountDraft(name, name)));
        await Repository.SelectAsync(account.Id, "default");
        return account;
    }

    public async Task<Account> AddAsync(
        string provider,
        string name,
        string accessToken,
        string? refreshToken = null)
    {
        var account = await Service.AddAsync(
            provider,
            new AccountLoginResult(
                new AccountDraft(name.ToLowerInvariant(), name, name.ToLowerInvariant()),
                new AccountCredential
                {
                    AccessToken = accessToken,
                    RefreshToken = refreshToken,
                }));
        await Repository.SelectAsync(account.Id, "default");
        return account;
    }

    public ISecretVault Vault => _activeVault
        ?? throw new InvalidOperationException("The account vault is not active.");
}

/// <summary>A provider stand-in for launch tests. It advertises the requested capability and
/// refreshes by returning the same credential shape; no network is involved.</summary>
internal sealed class TestAccountProvider(params string[] capabilities) : IAccountProvider
{
    public string Id => AccountProviders.Microsoft;
    public string DisplayName => "Test Microsoft";
    public IReadOnlyCollection<string> Capabilities => capabilities;

    public Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default) =>
        Task.FromException<AccountLoginResult>(
            new AccountProviderException("test", "Interactive login is not used in this test."));

    public Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default) =>
        Task.FromResult(new AccountLoginResult(
            new AccountDraft(
                account.ProfileId ?? account.Id,
                account.Username,
                account.ProfileId,
                account.Profiles,
                account.ExpiryUtc),
            current));
}
