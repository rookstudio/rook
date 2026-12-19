using Re.Abi;
using Re.Accounts;
using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Accounts;

/// <summary>The account product module: durable account metadata, offline identity, per-consumer
/// bindings and the global <c>rl account</c> surface. Online providers are separate optional
/// modules; this module must remain useful with none of them installed.</summary>
public sealed class AccountsModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "accounts";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("account", "Manage offline and online accounts", 10),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var store = services.Require<IStore>();

        var providers = services.Find<AccountProviderRegistry>();
        if (providers is null)
        {
            providers = new AccountProviderRegistry();
            services.Provide(providers);
        }
        builder.AddAccountProvider(new OfflineAccountProvider());

        var accounts = new AccountRepository(store);
        ISecretVault? vault = null;
        var service = new AccountService(
            accounts,
            providers,
            () => vault ?? throw new InvalidOperationException(
                "The account credential store is not active."));

        services.Provide(accounts);
        services.Provide<IAccountDirectory>(accounts);
        services.Provide(service);
        services.Provide<IAccountSessionBroker>(service);
        services.Provide<IAccountRegistrar>(service);
        services.Provide<IOfflineIdentities>(new OfflineIdentities(accounts, store));

        builder.AddPlugin(
            AccountProductPlugin.Id,
            new AccountProductPlugin(
                accounts,
                service,
                providers,
                active => vault = active));
    }
}
