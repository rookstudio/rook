using System.Collections.Immutable;

namespace Re.Host.Sandbox;

/// <summary>One declarative authority layer. A scope is an explicit allow-list; an empty or
/// omitted set never grants anything and unknown values fall outside the set.</summary>
internal sealed record SandboxScope
{
    private SandboxScope(
        ImmutableHashSet<string> operations,
        ImmutableHashSet<string> resources,
        int? maxCalls,
        DateTimeOffset? expiresAt)
    {
        Operations = operations;
        Resources = resources;
        MaxCalls = maxCalls;
        ExpiresAt = expiresAt;
    }

    internal ImmutableHashSet<string> Operations { get; }
    internal ImmutableHashSet<string> Resources { get; }
    internal int? MaxCalls { get; }
    internal DateTimeOffset? ExpiresAt { get; }

    internal bool IsEmpty => Operations.Count == 0 || Resources.Count == 0;

    internal static SandboxScope Empty { get; } = new(
        ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal),
        ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal),
        null,
        null);

    internal static SandboxScope Allowed(
        IEnumerable<string> operations,
        IEnumerable<string> resources,
        int? maxCalls = null,
        DateTimeOffset? expiresAt = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(resources);
        if (maxCalls is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxCalls), maxCalls, "max calls must be positive");
        return new(
            ImmutableHashSet.CreateRange(StringComparer.Ordinal, operations),
            ImmutableHashSet.CreateRange(StringComparer.Ordinal, resources),
            maxCalls,
            expiresAt);
    }
}

/// <summary>The effective intersection of every authority layer. Sets intersect, quotas take the
/// smallest bound and expiry takes the earliest deadline.</summary>
internal sealed record SandboxEffectiveScope(
    ImmutableHashSet<string> Operations,
    ImmutableHashSet<string> Resources,
    int? MaxCalls,
    DateTimeOffset? ExpiresAt)
{
    internal bool IsEmpty => Operations.Count == 0 || Resources.Count == 0;

    internal static SandboxEffectiveScope Empty { get; } = new(
        ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal),
        ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal),
        null,
        null);
}

/// <summary>Declared export/imports, deployment ceiling, profile grants, invocation scope and an
/// optional delegation ceiling for a delegated edge. Null required layers deny.</summary>
internal sealed record SandboxAuthorityLayers(
    SandboxScope ExportImports,
    SandboxScope DeploymentCeiling,
    SandboxScope ProfileGrants,
    SandboxScope InvocationScope,
    SandboxScope? DelegationCeiling = null)
{
    internal SandboxEffectiveScope Intersect()
    {
        SandboxScope?[] required = [ExportImports, DeploymentCeiling, ProfileGrants, InvocationScope];
        var layers = new List<SandboxScope>(5);
        foreach (var layer in required)
        {
            if (layer is null)
                return SandboxEffectiveScope.Empty;
            layers.Add(layer);
        }

        if (DelegationCeiling is not null)
            layers.Add(DelegationCeiling);
        return Intersect(layers);
    }

    internal static SandboxEffectiveScope Intersect(IEnumerable<SandboxScope?>? layers)
    {
        if (layers is null)
            return SandboxEffectiveScope.Empty;
        var active = new List<SandboxScope>();
        foreach (var layer in layers)
        {
            if (layer is null)
                return SandboxEffectiveScope.Empty;
            active.Add(layer);
        }

        if (active.Count == 0)
            return SandboxEffectiveScope.Empty;

        var operations = active[0].Operations;
        var resources = active[0].Resources;
        int? maxCalls = active[0].MaxCalls;
        DateTimeOffset? expiresAt = active[0].ExpiresAt;
        for (var index = 1; index < active.Count; index++)
        {
            var layer = active[index];
            operations = operations.Intersect(layer.Operations);
            resources = resources.Intersect(layer.Resources);
            if (layer.MaxCalls is { } layerMax)
                maxCalls = maxCalls is { } currentMax ? Math.Min(currentMax, layerMax) : layerMax;
            if (layer.ExpiresAt is { } layerExpires)
            {
                expiresAt = expiresAt is { } currentExpires && currentExpires <= layerExpires
                    ? currentExpires
                    : layerExpires;
            }
        }

        return new SandboxEffectiveScope(operations, resources, maxCalls, expiresAt);
    }
}

/// <summary>The supervisor-derived identity and policy epoch of one live invocation channel.</summary>
internal sealed record SandboxInvocationBinding(
    string InvocationId,
    string SessionId,
    string Principal,
    string ProfileId,
    long PolicyEpoch)
{
    internal bool IsWellFormed(SandboxChannelLimits? limits = null)
    {
        var maxFieldBytes = (limits ?? SandboxChannelLimits.Default).MaxFieldBytes;
        return SandboxFieldValidation.IsField(InvocationId, maxFieldBytes)
            && SandboxFieldValidation.IsField(SessionId, maxFieldBytes)
            && SandboxFieldValidation.IsField(Principal, maxFieldBytes)
            && SandboxFieldValidation.IsField(ProfileId, maxFieldBytes)
            && PolicyEpoch > 0;
    }
}

/// <summary>Host factory for the channel handshake bound to one broker invocation. Keeping the
/// construction here lets the composition layer pass identity strings without depending on the
/// shared platform copy of the handshake type.</summary>
internal static class SandboxBrokerHandshakes
{
    internal static SandboxHandshake Create(
        string profileId,
        int profileVersion,
        string descriptorDigest,
        string invocationId,
        string sessionId) =>
        new(profileId, profileVersion, descriptorDigest, invocationId, sessionId);
}

/// <summary>Typed broker outcome. A denial always carries a stable refusal.</summary>
internal sealed record SandboxBrokerResult<T> where T : class
{
    internal bool Succeeded { get; private init; }
    internal T? Value { get; private init; }
    internal SandboxBrokerRefusal? Refusal { get; private init; }

    internal static SandboxBrokerResult<T> Success(T value) => new() { Succeeded = true, Value = value };

    internal static SandboxBrokerResult<T> Denied(SandboxBrokerRefusal refusal) => new() { Refusal = refusal };
}

/// <summary>Opaque, invocation-scoped resource handle. It contains only a random 256-bit token;
/// no credential, object or kernel handle is ever placed in or derived from its value.</summary>
internal sealed record SandboxResourceHandle(string Value);

internal sealed record SandboxResourceRequest(
    string Operation,
    string ObjectIdentity,
    string AccessMode,
    int MaxUses = 1,
    DateTimeOffset? ExpiresAt = null)
{
    /// <summary>Host-assigned sensitivity of the selected object. Defaults to public; invalid
    /// values are refused when the handle is issued and persist with the handle.</summary>
    internal SandboxFlowLabels FlowLabels { get; init; } = SandboxFlowLabels.Public;

    internal bool IsWellFormed(SandboxChannelLimits limits)
    {
        var maxFieldBytes = limits.MaxFieldBytes;
        return SandboxFieldValidation.IsField(Operation, maxFieldBytes)
            && SandboxFieldValidation.IsField(ObjectIdentity, maxFieldBytes)
            && SandboxFieldValidation.IsField(AccessMode, maxFieldBytes)
            && MaxUses > 0;
    }
}

internal sealed record SandboxResourceUse(
    string Operation,
    string ObjectIdentity,
    string AccessMode,
    int Uses,
    SandboxFlowLabels FlowLabels = SandboxFlowLabels.Public);

/// <summary>Opaque single-use approval ticket handle. Its plan digest, invocation and epoch
/// binding live in the host table, not in the token.</summary>
internal sealed record SandboxApprovalTicket(string Value);

internal sealed record SandboxApprovalReceipt(string TicketId, string PlanDigest, long PolicyEpoch);

/// <summary>Opaque handle for one staged plan. Prepare, freeze and approve are host-side steps;
/// the token never carries plan contents or authority.</summary>
internal sealed record SandboxPlanHandle(string Value);

internal sealed record SandboxFrozenPlan(
    string Handle,
    string PlanDigest,
    long PolicyEpoch,
    DateTimeOffset ExpiresAt);

internal enum SandboxPlanState
{
    Prepared,
    Frozen,
    Approved,
    Committed,
}

internal sealed record SandboxOperationRequest(
    string Operation,
    string Step,
    string InputDigest,
    string PlanDigest,
    SandboxApprovalTicket? Ticket,
    string? PredecessorStep = null)
{
    /// <summary>Opaque object identity the operation targets; the broker checks it against the
    /// effective resource scope before a claim is recorded.</summary>
    internal string? Resource { get; init; }

    internal bool IsWellFormed(SandboxChannelLimits limits)
    {
        var maxFieldBytes = limits.MaxFieldBytes;
        return SandboxFieldValidation.IsField(Operation, maxFieldBytes)
            && SandboxFieldValidation.IsField(Step, maxFieldBytes)
            && SandboxFieldValidation.IsDigest(InputDigest)
            && SandboxFieldValidation.IsDigest(PlanDigest)
            && (PredecessorStep is null || SandboxFieldValidation.IsField(PredecessorStep, maxFieldBytes))
            && (Resource is null || SandboxFieldValidation.IsField(Resource, maxFieldBytes));
    }
}

internal enum SandboxLedgerState
{
    Intent,
    Success,
    Indeterminate,
}

internal sealed record SandboxLedgerEntry(
    string Operation,
    string Step,
    string InputDigest,
    string PlanDigest,
    string TicketId,
    string Principal,
    string InvocationId,
    long PolicyEpoch,
    SandboxLedgerState State)
{
    /// <summary>Host-assigned data-flow sensitivity captured when the claim was recorded. It
    /// persists with the ledger entry and journal record so recovery never releases derived or
    /// queued work without its labels.</summary>
    internal SandboxFlowLabels FlowLabels { get; init; } = SandboxFlowLabels.Public;
}

internal sealed record SandboxOperationBinding(
    string Principal,
    string InputDigest,
    string PlanDigest,
    string InvocationId);

internal enum SandboxOperationClaimKind
{
    Claimed,
    Existing,
}

internal sealed record SandboxOperationClaim(
    SandboxOperationClaimKind Kind,
    SandboxLedgerEntry Entry);

internal enum SandboxJournalKind
{
    Intent,
    Success,
    Indeterminate,
}

internal sealed record SandboxJournalRecord(
    SandboxJournalKind Kind,
    SandboxLedgerEntry Entry,
    long PolicyEpoch,
    DateTimeOffset At);

/// <summary>Durable journal hook point. The broker records intent before an effect may dispatch
/// and records the completed or recovered outcome.</summary>
internal interface ISandboxOperationJournal
{
    void Validate();

    void Append(SandboxJournalRecord record);
}

internal sealed class SandboxInMemoryOperationJournal : ISandboxOperationJournal
{
    private readonly List<SandboxJournalRecord> _records = new();

    internal IReadOnlyList<SandboxJournalRecord> Records => _records;

    public void Validate()
    {
    }

    public void Append(SandboxJournalRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _records.Add(record);
    }
}

/// <summary>Operation-ledger hook point. The default implementation is in-memory; a durable
/// coordinator replaces it without changing broker decisions.</summary>
internal interface ISandboxOperationLedger
{
    void Refresh();

    bool TryGetEntry(string operation, string step, out SandboxLedgerEntry entry);

    bool TryGetBinding(string operation, out SandboxOperationBinding binding);

    void CommitClaim(SandboxLedgerEntry entry, SandboxOperationBinding binding);

    bool TrySetState(string operation, string step, SandboxLedgerState state, out SandboxLedgerEntry entry);

    IReadOnlyList<SandboxLedgerEntry> MarkIndeterminate(
        Func<SandboxLedgerEntry, bool>? shouldRecover = null);
}

internal sealed class SandboxInMemoryOperationLedger : ISandboxOperationLedger
{
    private readonly Dictionary<(string Operation, string Step), SandboxLedgerEntry> _entries = new();
    private readonly Dictionary<string, SandboxOperationBinding> _bindings = new(StringComparer.Ordinal);

    public void Refresh()
    {
    }

    public bool TryGetEntry(string operation, string step, out SandboxLedgerEntry entry)
    {
        if (_entries.TryGetValue((operation, step), out var found))
        {
            entry = found;
            return true;
        }

        entry = null!;
        return false;
    }

    public bool TryGetBinding(string operation, out SandboxOperationBinding binding)
    {
        if (_bindings.TryGetValue(operation, out var found))
        {
            binding = found;
            return true;
        }

        binding = null!;
        return false;
    }

    public void CommitClaim(SandboxLedgerEntry entry, SandboxOperationBinding binding)
    {
        _entries[(entry.Operation, entry.Step)] = entry;
        _bindings[entry.Operation] = binding;
    }

    public bool TrySetState(
        string operation,
        string step,
        SandboxLedgerState state,
        out SandboxLedgerEntry entry)
    {
        if (!_entries.TryGetValue((operation, step), out var existing))
        {
            entry = null!;
            return false;
        }

        if (existing.State != SandboxLedgerState.Intent)
        {
            entry = existing;
            return false;
        }

        var updated = existing with { State = state };
        _entries[(operation, step)] = updated;
        entry = updated;
        return true;
    }

    public IReadOnlyList<SandboxLedgerEntry> MarkIndeterminate(
        Func<SandboxLedgerEntry, bool>? shouldRecover = null)
    {
        var recovered = new List<SandboxLedgerEntry>();
        foreach (var key in _entries.Keys.ToArray())
        {
            var existing = _entries[key];
            if (existing.State != SandboxLedgerState.Intent)
                continue;
            if (shouldRecover is not null && !shouldRecover(existing))
                continue;
            var updated = existing with { State = SandboxLedgerState.Indeterminate };
            _entries[key] = updated;
            recovered.Add(updated);
        }

        return recovered;
    }
}
