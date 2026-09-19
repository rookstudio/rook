using Re.Accounts.Minecraft;
using Re.Cli.Commands.Product;
using Re.Contracts.Commands;

namespace Re.Cli.App;

/// <summary>Supplies the account completer its candidates from the live account repository,
/// described by username and provider rather than the opaque id a person would otherwise have to
/// copy. Lives in the composition root because only it sees both the surface's completion port and
/// the account repository.</summary>
internal sealed class MinecraftAccountListing(MinecraftAccountRepository accounts) : IAccountListing
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var selected = await accounts.GetSelectedAsync(ct).ConfigureAwait(false);
        var all = await accounts.ListAsync(ct).ConfigureAwait(false);
        return all
            .OrderBy(account => account.Username, StringComparer.OrdinalIgnoreCase)
            .Select(account => new CompletionCandidate(account.Id, Describe(account, selected?.Id)))
            .ToArray();
    }

    private static string Describe(MinecraftAccount account, string? selectedId)
    {
        var description = $"{account.Username} — {account.Provider}";
        if (account.Id == selectedId)
            description += " (selected)";
        return description;
    }
}
