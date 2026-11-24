using Re.Abi;
using Re.Accounts;
using Re.Cli.Commands.Product;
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
    // Keep the historical secret scope so accounts written by the former Minecraft-owned surface
    // keep their credential handles readable across this refactor.
    internal static readonly PluginId Id = new("re.product");

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IAccountOperations>(_ => new AccountOperationsAdapter(
            accounts,
            service,
            providers));
        builder.Export<IAccountListing>(_ => new AccountListing(accounts));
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
