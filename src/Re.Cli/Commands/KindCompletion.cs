using Re.Contracts.Commands;
using Re.Host;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>A read-only listing of the subject kinds a completer offers for an open <c>--kind</c>,
/// narrowed to those that answer one verb. The surface layer implements it over the live subject-kind
/// registry the host already holds; the completer stays a thin, surface-agnostic filter so a GUI
/// could reuse the same listing.</summary>
public interface IKindListing
{
    /// <summary>Every registered subject kind that claims <paramref name="aspect"/>, each as a
    /// completion candidate whose value is the opaque kind token and whose description is the kind's
    /// display name.</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(AspectId aspect, CancellationToken ct);
}

/// <summary>Lists subject kinds from the host's <see cref="VocabularyPoints.SubjectKinds"/> extension
/// point — the same in-memory registry <c>plan</c> and <c>launch</c> resolve a subject against — so
/// completion reads only what is already loaded and never touches the network or disk.</summary>
public sealed class HostKindListing(PluginHost host) : IKindListing
{
    /// <inheritdoc />
    public Task<IReadOnlyList<CompletionCandidate>> ListAsync(AspectId aspect, CancellationToken ct)
    {
        IReadOnlyList<CompletionCandidate> kinds =
        [
            .. host
                .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
                .Contributions
                .Where(item => item.Value.Aspects.Contains(aspect))
                .Select(item => new CompletionCandidate(item.Value.Kind, item.Value.DisplayName)),
        ];
        return Task.FromResult(kinds);
    }
}

/// <summary>Shared prefix filter for the two aspect-specific kind completers: it reads the kinds that
/// claim one verb and narrows them to the typed prefix, matched on the kind token, so an opaque
/// <c>eco:…</c> id still lands in a shell menu beside its display name.</summary>
/// <param name="listing">The registry-backed kind listing.</param>
/// <param name="aspect">The verb whose kinds this completer offers.</param>
public abstract class KindCompleter(IKindListing listing, AspectId aspect) : ICompletionSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var all = await listing.ListAsync(aspect, ct).ConfigureAwait(false);
        return
        [
            .. all.Where(candidate => candidate.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
    }
}

/// <summary>Completes <c>--kind</c> on the reconcile surfaces (<c>plan show</c>/<c>plan apply</c>)
/// with only the kinds that claim <see cref="Aspects.Reconcilable"/>, so a launch-only kind is never
/// offered where it cannot be planned.</summary>
public sealed class ReconcilableKindCompleter(IKindListing listing)
    : KindCompleter(listing, Aspects.Reconcilable);

/// <summary>Completes <c>--kind</c> on <c>launch</c> with only the kinds that claim
/// <see cref="Aspects.Launchable"/>, so a reconcile-only kind is never offered where it cannot be
/// started.</summary>
public sealed class LaunchableKindCompleter(IKindListing listing)
    : KindCompleter(listing, Aspects.Launchable);

/// <summary>Completes <c>--kind</c> on <c>snapshot describe</c> with only the kinds that claim
/// <see cref="Aspects.Snapshotable"/>, so a kind with no snapshot describer is never offered.</summary>
public sealed class SnapshotableKindCompleter(IKindListing listing)
    : KindCompleter(listing, Aspects.Snapshotable);
