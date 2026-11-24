using Re.Accounts;
using Re.Contracts.Commands;
using Re.Product;

namespace Re.Module.Accounts;

/// <summary>Supplies account completions from the live account directory. The description carries
/// the display name and provider so a person does not have to copy an opaque id.</summary>
internal sealed class AccountListing(AccountRepository accounts) : IAccountListing
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var selected = await accounts.GetSelectedAsync("default", ct).ConfigureAwait(false);
        var all = await accounts.ListAsync(ct).ConfigureAwait(false);
        return all
            .OrderBy(account => account.Username, StringComparer.OrdinalIgnoreCase)
            .Select(account => new CompletionCandidate(
                account.Id,
                Describe(account, selected?.Id)))
            .ToArray();
    }

    private static string Describe(Account account, string? selectedId)
    {
        var description = $"{account.Username} — {account.Provider}";
        if (account.Id == selectedId)
            description += " (selected)";
        return description;
    }
}
