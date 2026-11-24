using Re.Contracts.Commands;

namespace Re.Product;

/// <summary>A read-only listing of accounts a completer offers, each described the way a person
/// recognises it: the display name and provider, not the opaque id.</summary>
public interface IAccountListing
{
    /// <summary>Every account as a completion candidate: its stable id as the value, and a
    /// description a person reads.</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Completes an account argument or <c>--account</c> option from the live account listing,
/// narrowed by the typed prefix.</summary>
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
