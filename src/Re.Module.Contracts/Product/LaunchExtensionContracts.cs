using Re.Abi;
using Re.Vocab.Core;

namespace Re.Product;

/// <summary>The launch selection a module sees when it extends a launch, kept game-neutral: the
/// requested subject and kind, the resolved subject, the request the ecosystem will receive and
/// the game identity the platform derived from the description or subject kind.</summary>
/// <param name="Subject">The subject string selected for launch.</param>
/// <param name="Kind">The requested subject kind; null lets the ecosystem infer it.</param>
public sealed record LaunchExtensionTarget(string Subject, string? Kind = null);

/// <summary>Generic launch context handed to every <see cref="ILaunchExtension"/>. It names no
/// game: an extension inspects <see cref="Target"/>, <see cref="Subject"/>,
/// <see cref="Request"/> or <see cref="GameId"/> and decides for itself whether it applies.</summary>
/// <param name="Target">The launch selection the surface asked for.</param>
/// <param name="Subject">The resolved subject whose process is being described.</param>
/// <param name="Request">The launch request the ecosystem will receive.</param>
/// <param name="GameId">The generic game identity derived from the description's play metadata or
/// the subject kind; null when neither names one.</param>
public sealed record LaunchExtensionContext(
    LaunchExtensionTarget Target,
    EntityRef Subject,
    LaunchRequest Request,
    string? GameId = null);

/// <summary>A module-contributed launch extension. Extension runs for every launch in deterministic
/// <see cref="Id"/> order; it is not filtered by game id on the host side. <see cref="ExtendAsync"/>
/// must stay pure enough for preview and approval: it may change the executable, arguments, working
/// area, areas, environment, hooks, caveat and play descriptor, but the launch description's
/// <c>Secrets</c> and <c>Ownership</c> are host-owned and are always restored to the ecosystem's
/// values. <see cref="PrepareAsync"/> is the only effectful phase and runs only after explicit
/// approval.</summary>
public interface ILaunchExtension
{
    /// <summary>Stable extension id used for ordering, logging and consent. Unique in the
    /// registry; blank or duplicate ids are rejected.</summary>
    string Id { get; }

    /// <summary>Returns the description to preview and eventually run, derived from
    /// <paramref name="description"/>. Must not depend on side effects for the preview to be
    /// truthful. Returning null or throwing refuses the launch with
    /// <c>launch.extension-failed</c>; the host validates the final description and restores
    /// secrets and ownership.</summary>
    Task<LaunchDescription> ExtendAsync(
        LaunchExtensionContext context,
        LaunchDescription description,
        CancellationToken ct = default);

    /// <summary>Optional effectful preparation, such as patching files, run only after explicit
    /// approval and kernel session recovery, before any pre-launch hook or main process starts.
    /// <paramref name="approved"/> is the final effective description. Throwing aborts the launch
    /// before any process starts.</summary>
    Task PrepareAsync(
        LaunchExtensionContext context,
        LaunchDescription approved,
        CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>The installed launch extensions, seeded by every composition and scanned in stable
/// <see cref="ILaunchExtension.Id"/> order for each launch. Registration is mutable during module loading and safe
/// to read while a daemon swaps generations.</summary>
public sealed class LaunchExtensionRegistry
{
    private readonly ProviderRegistry<string, ILaunchExtension> _extensions =
        new(StringComparer.Ordinal, ProviderConflictPolicy.Reject);

    /// <summary>Adds one extension; a null, blank or duplicate id is rejected.</summary>
    public void Add(ILaunchExtension extension) => AddWithOwner(extension);

    /// <summary>Adds one extension and returns its lifecycle handle, so a module generation can
    /// withdraw exactly the registration it owns.</summary>
    public ProviderRegistration<string, ILaunchExtension> AddWithOwner(
        ILaunchExtension extension,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(extension);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension.Id);
        return _extensions.Register(extension.Id, extension, owner: owner);
    }

    /// <summary>Removes one extension by id. Returns false when no extension owns it.</summary>
    public bool Remove(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        return _extensions.Remove(id);
    }

    /// <summary>Removes one extension only when the id still names <paramref name="extension"/>,
    /// so a stale generation cannot withdraw its replacement.</summary>
    public bool Remove(string? id, ILaunchExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        if (string.IsNullOrWhiteSpace(id)
            || !_extensions.TryGet(id, out var current)
            || !ReferenceEquals(current, extension))
        {
            return false;
        }

        return _extensions.Remove(id);
    }

    /// <summary>Removes every extension registered under one owner.</summary>
    public int RemoveOwner(string owner) => _extensions.RemoveOwner(owner);

    /// <summary>Finds one extension by id, or null.</summary>
    public ILaunchExtension? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : _extensions.Find(id);

    /// <summary>Lists extensions in deterministic id order.</summary>
    public IReadOnlyList<ILaunchExtension> List() =>
        [.. _extensions.Entries()
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Provider)];

    /// <summary>An immutable snapshot of the registered extensions in deterministic id order.</summary>
    public IReadOnlyList<ILaunchExtension> Snapshot() => List();

    /// <summary>Duplicate decisions recorded by the underlying registry.</summary>
    public IReadOnlyList<ProviderConflict<string>> Conflicts => _extensions.Conflicts;
}
