using Re.Abi;
using Re.Accounts;
using Re.Product;

namespace Re.Module.Accounts;

/// <summary>The account surface plugin. It owns the launcher-wide account commands and publishes
/// the directory and session broker that game modules consume.</summary>
internal sealed class AccountProductPlugin(
    AccountRepository accounts,
    AccountService service,
    AccountProviderRegistry providers,
    Action<ISecretVault> activateVault) : IPlugin
{
    internal static readonly PluginId Id = new("re.accounts");

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        PayloadMetadata.Register(AccountJsonContext.Default);
        builder.Export<IAccountOperations>(_ => new AccountOperationsAdapter(
            accounts,
            service,
            providers,
            service));
        builder.Export<IAccountListing>(_ => new AccountListing(accounts, service));
        builder.AddAccountCommands();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        activateVault(context.Secrets);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
