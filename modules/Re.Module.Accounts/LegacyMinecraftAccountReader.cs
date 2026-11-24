using Re.Accounts;
using Re.Accounts.Minecraft;
using Re.Abi;

namespace Re.Module.Accounts;

/// <summary>Reads rows written by the former Minecraft-owned account repository. The SQLite store
/// keys rows by assembly-qualified CLR type, so this bridge must live beside that legacy assembly;
/// the account module itself exposes only provider-neutral records.</summary>
internal sealed class LegacyMinecraftAccountReader(IStore store) : IAccountLegacyReader
{
    private readonly MinecraftAccountRepository _accounts = new(store);

    public async Task<Account?> GetAsync(string accountId, CancellationToken ct = default) =>
        ToAccount(await _accounts.GetAsync(accountId, ct));

    public async Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default) =>
        (await _accounts.ListAsync(ct)).Select(ToAccount).OfType<Account>().ToArray();

    public async Task<Account?> GetSelectedAsync(CancellationToken ct = default) =>
        ToAccount(await _accounts.GetSelectedAsync(ct));

    public Task<bool> DeleteAsync(string accountId, CancellationToken ct = default) =>
        _accounts.DeleteAsync(accountId, ct);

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
