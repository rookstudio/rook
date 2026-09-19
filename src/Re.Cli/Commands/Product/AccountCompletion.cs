using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>A read-only listing of the accounts a completer offers, each described the way a person
/// recognises it — the username and provider, not the opaque id. The surface layer implements it
/// over the account repository; the completer stays a surface-agnostic filter.</summary>
public interface IAccountListing
{
    /// <summary>Every account as a completion candidate: its stable id as the value, and a
    /// description a person reads (username, provider, and whether it is the selected one).</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Completes an account argument or <c>--account</c> option from the live account listing,
/// narrowed by the typed prefix and matched on the id. The description carries the username, so a
/// person picks their account by name from a menu instead of copying its identifier.</summary>
public sealed class AccountCompleter(IAccountListing listing) : ICompletionSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var all = await listing.ListAsync(ct).ConfigureAwait(false);
        return
        [
            .. all.Where(candidate => candidate.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
    }
}
