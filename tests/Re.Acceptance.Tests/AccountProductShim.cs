using Re.Abi;
using Re.Accounts;
using Re.Accounts.Minecraft;
using Re.Application;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Reconciliation;
using Re.Cli.App;
using Re.Cli.Commands.Product;
using Re.Contracts.Commands;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Host;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Test-only adapter for the pre-account-module acceptance harnesses. Production registers
/// <c>Re.Module.Accounts</c> and <c>MinecraftProductPlugin</c>; these tests still drive the old
/// Minecraft-owned account surface while their subjects are instance and Java behavior.</summary>
internal sealed class AccountProductPlugin(
    MinecraftAccountRepository accounts,
    ReconciliationWorkflow? reconciliation = null,
    LaunchWorkflow? launch = null,
    MicrosoftAccountLoginProvider? microsoft = null,
    IMinecraftAccountProviderAdapter? microsoftRefresh = null,
    ElyByAccountLoginProvider? elyby = null,
    IMinecraftAccountProviderAdapter? elyByRefresh = null,
    Func<IStore, MinecraftJavaRuntimeFacade>? java = null,
    IProgress<OperationProgress>? progress = null,
    MinecraftSkinCache? skins = null,
    InstanceIconStore? icons = null,
    DaemonGateway? daemon = null,
    bool machineReadable = false,
    Func<MinecraftInstance, CancellationToken, Task>? deleteStorage = null) : IPlugin
{
    private IStore? _store;
    private ISecretVault? _secrets;
    private IJobs? _jobs;
    private MinecraftProductPlugin? _minecraft;

    internal static readonly PluginId Id = new("re.product");

    public void Configure(IPluginBuilder builder)
    {
        _minecraft = new MinecraftProductPlugin(
            new LegacyAccountDirectory(accounts),
            new LegacyAccountSessions(
                accounts,
                () => _secrets ?? throw new InvalidOperationException("test vault is inactive"),
                microsoftRefresh,
                elyByRefresh),
            reconciliation,
            launch,
            java,
            progress,
            icons,
            daemon,
            machineReadable,
            deleteStorage);
        _minecraft.Configure(builder);

        builder.Export<IAccountOperations>(_ => new AccountOperationsAdapter(
            accounts,
            _secrets ?? throw new InvalidOperationException("The product account credential store is not active."),
            microsoft,
            microsoftRefresh,
            elyby,
            elyByRefresh,
            skins));
        builder.Export<IAccountListing>(_ => new LegacyAccountListing(accounts));
        builder.AddAccountCommands();
    }

    public async Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        _secrets = context.Secrets;
        _jobs = context.Jobs;
        if (_minecraft is not null)
            await _minecraft.ActivateAsync(context, ct);
    }

    public async Task DeactivateAsync(CancellationToken ct)
    {
        if (_minecraft is not null)
            await _minecraft.DeactivateAsync(ct);
    }
}

internal sealed class LegacyAccountDirectory(MinecraftAccountRepository accounts) : IAccountDirectory
{
    public async Task<Account?> GetAsync(string accountId, CancellationToken ct = default) =>
        ToAccount(await accounts.GetAsync(accountId, ct));

    public async Task<Account?> ResolveAsync(string reference, CancellationToken ct = default) =>
        ToAccount(await accounts.ResolveAsync(reference, ct));

    public async Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default) =>
        (await accounts.ListAsync(ct)).Select(ToAccount).OfType<Account>().ToArray();

    public async Task<Account?> GetSelectedAsync(
        string consumerId = "default",
        CancellationToken ct = default) =>
        ToAccount(await accounts.GetSelectedAsync(ct));

    public Task SelectAsync(
        string accountId,
        string consumerId = "default",
        CancellationToken ct = default) => accounts.SelectAsync(accountId, ct);

    public Task<AccountBinding?> GetBindingAsync(
        string consumerId,
        CancellationToken ct = default) => Task.FromResult<AccountBinding?>(null);

    public Task<IReadOnlyList<AccountBinding>> ListBindingsAsync(
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AccountBinding>>([]);

    private static Account? ToAccount(MinecraftAccount? account) => account is null
        ? null
        : new Account
        {
            Id = account.Id,
            Provider = account.Provider,
            Username = account.Username,
            ProfileId = account.ProfileId,
            ExpiryUtc = account.ExpiryUtc,
            CredentialHandle = account.CredentialHandle,
        };
}

internal sealed class LegacyAccountSessions(
    MinecraftAccountRepository accounts,
    Func<ISecretVault> vault,
    IMinecraftAccountProviderAdapter? microsoftRefresh,
    IMinecraftAccountProviderAdapter? elyByRefresh) : IAccountSessionBroker
{
    public async Task<AccountSession> AcquireAsync(
        Account account,
        IReadOnlyCollection<string> capabilities,
        CancellationToken ct = default)
    {
        var stored = await accounts.GetAsync(account.Id, ct)
            ?? throw new AccountProviderException("not-found", "Account does not exist.");
        if (stored.CredentialHandle is not { } handle)
            throw new AccountProviderException("credential-missing", "No credential.");

        if (stored.ExpiryUtc is { } expiry && expiry <= DateTimeOffset.UtcNow.AddMinutes(2))
        {
            var adapter = stored.Provider switch
            {
                MinecraftAccountProviders.Microsoft => microsoftRefresh,
                MinecraftAccountProviders.ElyBy => elyByRefresh,
                _ => null,
            };
            if (adapter is not null)
            {
                var service = new MinecraftAccountService(accounts, vault());
                stored = (await service.RefreshAsync(stored.Id, adapter, ct)).Account;
                handle = stored.CredentialHandle!;
            }
        }

        return new AccountSession(
            account with { CredentialHandle = handle },
            capabilities.First(),
            stored.Provider,
            new SecretRef(handle),
            stored.ExpiryUtc,
            vault());
    }

    public bool Supports(Account account, string capability) => account.IsOffline
        ? capability == "offline"
        : string.Equals(account.Provider, MinecraftAccountProviders.Microsoft, StringComparison.Ordinal)
            || string.Equals(account.Provider, MinecraftAccountProviders.ElyBy, StringComparison.Ordinal);

    public Task<string> ReadAccessTokenAsync(
        AccountSession session,
        CancellationToken ct = default) =>
        vault().UseAsync(
            session.Credential,
            serialized => Task.FromResult(
                AccountCredentialCodec.Deserialize(serialized).AccessToken),
            ct);
}

internal sealed class LegacyAccountListing(MinecraftAccountRepository accounts) : IAccountListing
{
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var selected = await accounts.GetSelectedAsync(ct).ConfigureAwait(false);
        var all = await accounts.ListAsync(ct).ConfigureAwait(false);
        return all
            .OrderBy(account => account.Username, StringComparer.OrdinalIgnoreCase)
            .Select(account => new CompletionCandidate(
                account.Id,
                $"{account.Username} — {account.Provider}"
                + (account.Id == selected?.Id ? " (selected)" : string.Empty)))
            .ToArray();
    }
}
