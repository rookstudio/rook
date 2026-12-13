using Re.Abi;

namespace Re.Product;

/// <summary>One live co-op invite a provider can publish. The code is a capability, not a token:
/// it is exactly what a person would paste, and the joining side still needs explicit consent.
/// Party size is optional because a provider that cannot observe peers must not invent a count.</summary>
public sealed record ActivePartyInvite(
    string SessionId,
    string GameId,
    string Code,
    DateTimeOffset ExpiresAt,
    int? PartySize = null,
    int? PartyMax = null);

/// <summary>A provider of the currently hosted invite, such as the netplay module. The source
/// reads local durable state only; it never opens a listener or starts a process.</summary>
public interface IPartyInviteSource
{
    /// <summary>Stable provider id, used only for duplicate registration checks.</summary>
    string SourceId { get; }

    /// <summary>The current unexpired invite, or null when nothing is hosted.</summary>
    Task<ActivePartyInvite?> CurrentAsync(CancellationToken ct = default);
}

/// <summary>A provider that can join an invite through its own existing command path. Discord only
/// forwards an explicitly confirmed code; it never auto-approves a join request.</summary>
public interface IPartyJoinService
{
    /// <summary>Stable provider id, used only for duplicate registration checks.</summary>
    string SourceId { get; }

    /// <summary>Joins one invite with the caller's consent and execution context.</summary>
    Task<ProductCommandResult> JoinAsync(
        string code,
        bool launch,
        string? instance,
        bool confirmed,
        IExecutionContext context,
        CancellationToken ct = default);
}

/// <summary>The per-composition party registry. Netplay adds its source and joiner; a social
/// provider reads the current invite without referencing the netplay module. Registration order
/// does not matter because both sides meet here.</summary>
public sealed class PartyInviteRegistry
{
    private readonly ProviderRegistry<string, IPartyInviteSource> _sources =
        new(StringComparer.Ordinal, ProviderConflictPolicy.Reject);
    private readonly ProviderRegistry<string, IPartyJoinService> _joiners =
        new(StringComparer.Ordinal, ProviderConflictPolicy.Reject);
    private readonly TimeProvider _time;

    /// <summary>Creates a registry over the system clock, or a supplied clock for tests.</summary>
    public PartyInviteRegistry(TimeProvider? time = null) =>
        _time = time ?? TimeProvider.System;

    internal IReadOnlyList<IPartyInviteSource> SourcesSnapshot => SourceProviders;

    internal IReadOnlyList<IPartyJoinService> JoinersSnapshot => JoinerProviders;

    private IReadOnlyList<IPartyInviteSource> SourceProviders =>
        [.. _sources.Entries().Select(entry => entry.Provider)];

    private IReadOnlyList<IPartyJoinService> JoinerProviders =>
        [.. _joiners.Entries().Select(entry => entry.Provider)];

    /// <summary>Registers one invite source; a duplicate provider id is a composition error.</summary>
    public void AddSource(IPartyInviteSource source) => AddSourceWithOwner(source);

    /// <summary>Registers one invite source and returns its lifecycle handle.</summary>
    public ProviderRegistration<string, IPartyInviteSource> AddSourceWithOwner(
        IPartyInviteSource source,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.SourceId);
        return _sources.Register(source.SourceId, source, owner: owner);
    }

    /// <summary>Registers one joiner; a duplicate provider id is a composition error.</summary>
    public void AddJoiner(IPartyJoinService joiner) => AddJoinerWithOwner(joiner);

    /// <summary>Registers one joiner and returns its lifecycle handle.</summary>
    public ProviderRegistration<string, IPartyJoinService> AddJoinerWithOwner(
        IPartyJoinService joiner,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(joiner);
        ArgumentException.ThrowIfNullOrWhiteSpace(joiner.SourceId);
        return _joiners.Register(joiner.SourceId, joiner, owner: owner);
    }

    /// <summary>Removes one invite source by provider id. Returns false when none owns it.</summary>
    public bool RemoveSource(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;
        return _sources.Remove(sourceId);
    }

    /// <summary>Removes one invite source only when the id still names
    /// <paramref name="source"/>, so a stale generation cannot withdraw its replacement.</summary>
    public bool RemoveSource(string? sourceId, IPartyInviteSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(sourceId)
            || !_sources.TryGet(sourceId, out var current)
            || !ReferenceEquals(current, source))
        {
            return false;
        }

        return _sources.Remove(sourceId);
    }

    /// <summary>Removes one joiner by provider id. Returns false when none owns it.</summary>
    public bool RemoveJoiner(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;
        return _joiners.Remove(sourceId);
    }

    /// <summary>Removes one joiner only when the id still names <paramref name="joiner"/>, so a
    /// stale generation cannot withdraw its replacement.</summary>
    public bool RemoveJoiner(string? sourceId, IPartyJoinService joiner)
    {
        ArgumentNullException.ThrowIfNull(joiner);
        if (string.IsNullOrWhiteSpace(sourceId)
            || !_joiners.TryGet(sourceId, out var current)
            || !ReferenceEquals(current, joiner))
        {
            return false;
        }

        return _joiners.Remove(sourceId);
    }

    /// <summary>Removes every source and joiner registered under one owner.</summary>
    public int RemoveOwner(string owner) =>
        _sources.RemoveOwner(owner) + _joiners.RemoveOwner(owner);

    /// <summary>Duplicate decisions recorded by both provider sets.</summary>
    public IReadOnlyList<ProviderConflict<string>> Conflicts =>
        [.. _sources.Conflicts, .. _joiners.Conflicts];

    /// <summary>Duplicate decisions recorded by the invite-source set.</summary>
    public IReadOnlyList<ProviderConflict<string>> SourceConflicts => _sources.Conflicts;

    /// <summary>Duplicate decisions recorded by the joiner set.</summary>
    public IReadOnlyList<ProviderConflict<string>> JoinerConflicts => _joiners.Conflicts;

    /// <summary>The newest unexpired invite any provider reports, or null.</summary>
    public async Task<ActivePartyInvite?> CurrentAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        ActivePartyInvite? newest = null;
        foreach (var source in SourceProviders)
        {
            ct.ThrowIfCancellationRequested();
            ActivePartyInvite? invite;
            try
            {
                invite = await source.CurrentAsync(ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                continue;
            }

            if (invite is null
                || invite.ExpiresAt <= now
                || string.IsNullOrWhiteSpace(invite.Code))
            {
                continue;
            }
            if (newest is null || invite.ExpiresAt > newest.ExpiresAt)
                newest = invite;
        }
        return newest;
    }

    /// <summary>Tries each registered joiner until one succeeds. A refusal from the only joiner is
    /// returned unchanged so its stable code and next command reach the caller.</summary>
    public async Task<ProductCommandResult> JoinAsync(
        string code,
        bool launch,
        string? instance,
        bool confirmed,
        IExecutionContext context,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(context);
        var joiners = JoinerProviders;
        if (joiners.Count == 0)
        {
            return ProductCommandResult.Refusal(
                "party.join-unavailable",
                "No installed provider can join a party invite. Install the netplay module.");
        }

        ProductCommandResult? refusal = null;
        foreach (var joiner in joiners)
        {
            ProductCommandResult? result;
            try
            {
                result = await joiner.JoinAsync(
                    code, launch, instance, confirmed, context, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                refusal ??= ProductCommandResult.Refusal(
                    "party.join-failed",
                    $"Party joiner '{joiner.SourceId}' failed: {exception.Message}");
                continue;
            }
            if (result is null)
            {
                refusal ??= ProductCommandResult.Refusal(
                    "party.join-failed",
                    $"Party joiner '{joiner.SourceId}' returned no result.");
                continue;
            }
            if (result.Succeeded)
                return result;
            refusal ??= result;
        }
        return refusal ?? ProductCommandResult.Refusal(
            "party.join-unavailable", "No installed provider joined the invite.");
    }
}
