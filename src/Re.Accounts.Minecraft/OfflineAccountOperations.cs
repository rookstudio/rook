using Re.Abi;
using Re.Vocab.Core;

namespace Re.Accounts.Minecraft;

internal sealed record AccountOperationResult(
    bool Succeeded,
    IReadOnlyList<ResultField> Fields) : IPresentableResult, ICommandOutcome
{
    public IReadOnlyList<ResultField> Describe() => Fields;

    public static AccountOperationResult Failure(string diagnostic) =>
        new(false, [new ResultField("Error", diagnostic)]);
}

internal sealed class OfflineAccountOperations(MinecraftAccountRepository accounts)
{
    public async Task<AccountOperationResult> LoginAsync(
        string provider,
        string? name,
        CancellationToken ct = default)
    {
        if (!string.Equals(provider, MinecraftAccountProviders.Offline,
                StringComparison.OrdinalIgnoreCase))
        {
            return AccountOperationResult.Failure(
                $"Account provider '{provider}' is not available in this build.");
        }

        if (!ValidOfflineName(name))
        {
            return AccountOperationResult.Failure(
                "Offline name must contain 3-16 ASCII letters, digits, or underscores.");
        }

        var account = OfflineMinecraftIdentity.Create(name!);
        await accounts.SaveAsync(account, ct);

        // The first account a fresh setup signs in becomes the selected one, mirroring how the
        // first instance is auto-selected, so a new user can launch without a separate account use.
        var selected = await accounts.GetSelectedAsync(ct) is null;
        if (selected)
            await accounts.SelectAsync(account.Id, ct);
        return AccountResult(account, selected);
    }

    public async Task<AccountOperationResult> ListAsync(CancellationToken ct = default)
    {
        var found = await accounts.ListAsync(ct);
        if (found.Count == 0)
            return new AccountOperationResult(true, [new ResultField("Accounts", "none")]);

        var selected = (await accounts.GetSelectedAsync(ct))?.Id;
        return new AccountOperationResult(
            true,
            found.Select(account => new ResultField(
                account.Id,
                $"{account.Username} — {account.Provider}"
                + (account.Id == selected ? " (selected)" : string.Empty))).ToArray());
    }

    public async Task<AccountOperationResult> ShowAsync(
        string accountId,
        CancellationToken ct = default)
    {
        var account = await accounts.ResolveAsync(accountId, ct);
        if (account is null)
            return Missing(accountId);

        var selected = (await accounts.GetSelectedAsync(ct))?.Id == account.Id;
        return AccountResult(account, selected);
    }

    public async Task<AccountOperationResult> UseAsync(
        string accountId,
        CancellationToken ct = default)
    {
        var account = await accounts.ResolveAsync(accountId, ct);
        if (account is null)
            return Missing(accountId);

        await accounts.SelectAsync(account.Id, ct);
        return new AccountOperationResult(
            true,
            [new ResultField("Selected account", account.Id)]);
    }

    public async Task<AccountOperationResult> LogoutAsync(
        string accountId,
        CancellationToken ct = default)
    {
        var account = await accounts.ResolveAsync(accountId, ct);
        if (account is null)
            return Missing(accountId);
        if (!account.IsOffline)
        {
            return AccountOperationResult.Failure(
                "Online account logout is unavailable until its provider is configured.");
        }

        await accounts.DeleteAsync(account.Id, ct);
        return new AccountOperationResult(
            true,
            [new ResultField("Removed account", account.Id)]);
    }

    private static AccountOperationResult AccountResult(
        MinecraftAccount account,
        bool selected) => new(true, Fields(account, selected));

    private static IReadOnlyList<ResultField> Fields(MinecraftAccount account, bool selected) =>
    [
        new("Account", account.Id),
        new("Provider", account.Provider),
        new("Profile", account.ProfileId),
        new("Username", account.Username),
        new("Selected", selected ? "yes" : "no"),
    ];

    private static AccountOperationResult Missing(string accountId) =>
        AccountOperationResult.Failure($"Minecraft account '{accountId}' does not exist.");

    private static bool ValidOfflineName(string? name) =>
        name is { Length: >= 3 and <= 16 }
        && name.All(character => character is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '_');
}
