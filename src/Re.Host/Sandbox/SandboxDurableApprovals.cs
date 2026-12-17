using System.Buffers;
using System.Text.Json;

namespace Re.Host.Sandbox;

/// <summary>One durable resource handle record. The snapshot stores only bounded identity and
/// accounting fields; object data and secrets stay outside the broker state.</summary>
internal sealed record SandboxStoredResource(
    string Operation,
    string ObjectIdentity,
    string AccessMode,
    string InvocationId,
    string SessionId,
    string Principal,
    long PolicyEpoch,
    int MaxUses,
    int UsageCount,
    DateTimeOffset? ExpiresAt,
    SandboxFlowLabels FlowLabels = SandboxFlowLabels.Public);

/// <summary>One durable approval ticket record. <see cref="PlanToken"/> links a ticket issued
/// through the staged plan flow to its frozen/approved plan.</summary>
internal sealed record SandboxStoredApproval(
    string InvocationId,
    string SessionId,
    string Principal,
    string PlanDigest,
    long PolicyEpoch,
    DateTimeOffset ExpiresAt,
    string? PlanToken,
    bool Consumed);

internal sealed record SandboxStoredPlan(
    string Handle,
    string InvocationId,
    string SessionId,
    string Principal,
    string PlanDigest,
    long PolicyEpoch,
    DateTimeOffset ExpiresAt,
    SandboxPlanState State);

internal sealed record SandboxStoredDelegation(
    string Handle,
    string ParentInvocationId,
    string ParentSessionId,
    string ParentPrincipal,
    string ParentProfileId,
    string ChildInvocationId,
    string ChildSessionId,
    string ChildPrincipal,
    string ChildProfileId,
    string Operation,
    string Resource,
    int MaxCalls,
    int UsedCalls,
    DateTimeOffset ExpiresAt,
    long PolicyEpoch,
    bool Revoked);

internal sealed record SandboxStoredFlowSession(
    string SessionId,
    SandboxFlowLabels Labels);

internal sealed record SandboxApprovalSnapshot(
    IReadOnlyDictionary<string, SandboxStoredResource> Resources,
    IReadOnlyDictionary<string, SandboxStoredApproval> Approvals,
    IReadOnlyDictionary<string, SandboxStoredPlan> Plans,
    IReadOnlyDictionary<string, SandboxStoredDelegation> Delegations,
    IReadOnlyDictionary<string, SandboxStoredFlowSession> FlowSessions);

/// <summary>Hook for durable broker resources, approval tickets and staged plans. The default
/// broker keeps an in-memory snapshot; a coordinator may supply a file-backed store so plans and
/// one-use tickets survive a restart and are shared through the same locked broker section.</summary>
internal interface ISandboxApprovalStore
{
    SandboxApprovalSnapshot Read();

    void Write(SandboxApprovalSnapshot snapshot);
}

/// <summary>Bounded atomic JSON store for staged plans, approval tickets and resource handles.
/// Malformed, oversized, duplicate or inconsistent state fails closed. Every write replaces the
/// file through a sibling temporary file and flushed rename; a missing file is an empty state.</summary>
internal sealed class SandboxFileApprovalStore : ISandboxApprovalStore
{
    private const int SchemaVersion = 2;
    private const int MaxDocumentBytes = 4 * 1024 * 1024;
    private const int MaxResources = 4096;
    private const int MaxApprovals = 4096;
    private const int MaxPlans = 4096;
    private const int MaxDelegations = 4096;
    private const int MaxFlowSessions = 4096;

    private readonly object _gate = new();
    private readonly string _path;

    internal SandboxFileApprovalStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(_path)
            ?? throw new ArgumentException("The approval store path has no parent directory.", nameof(path));
        Directory.CreateDirectory(directory);
    }

    public SandboxApprovalSnapshot Read()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                return new SandboxApprovalSnapshot(
                    new Dictionary<string, SandboxStoredResource>(StringComparer.Ordinal),
                    new Dictionary<string, SandboxStoredApproval>(StringComparer.Ordinal),
                    new Dictionary<string, SandboxStoredPlan>(StringComparer.Ordinal),
                    new Dictionary<string, SandboxStoredDelegation>(StringComparer.Ordinal),
                    new Dictionary<string, SandboxStoredFlowSession>(StringComparer.Ordinal));
            }

            var info = new FileInfo(_path);
            if (info.Length > MaxDocumentBytes)
            {
                throw new InvalidDataException(
                    $"Sandbox approval store '{_path}' is {info.Length} bytes, above the {MaxDocumentBytes}-byte bound.");
            }

            using var document = JsonDocument.Parse(File.ReadAllBytes(_path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema)
                || schema.GetInt32() != SchemaVersion
                || !root.TryGetProperty("resources", out var resourcesElement)
                || resourcesElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("approvals", out var approvalsElement)
                || approvalsElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("plans", out var plansElement)
                || plansElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("delegations", out var delegationsElement)
                || delegationsElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("flowSessions", out var flowSessionsElement)
                || flowSessionsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"Sandbox approval store '{_path}' has an unsupported shape.");
            }

            var resources = new Dictionary<string, SandboxStoredResource>(StringComparer.Ordinal);
            if (resourcesElement.GetArrayLength() > MaxResources)
                throw new InvalidDataException($"Sandbox approval store '{_path}' has too many resources.");
            foreach (var element in resourcesElement.EnumerateArray())
            {
                var (key, record) = ReadResource(element);
                if (!resources.TryAdd(key, record))
                    throw new InvalidDataException($"Sandbox approval store '{_path}' contains duplicate resource '{key}'.");
            }

            var approvals = new Dictionary<string, SandboxStoredApproval>(StringComparer.Ordinal);
            if (approvalsElement.GetArrayLength() > MaxApprovals)
                throw new InvalidDataException($"Sandbox approval store '{_path}' has too many approvals.");
            foreach (var element in approvalsElement.EnumerateArray())
            {
                var (key, record) = ReadApproval(element);
                if (!approvals.TryAdd(key, record))
                    throw new InvalidDataException($"Sandbox approval store '{_path}' contains duplicate approval '{key}'.");
            }

            var plans = new Dictionary<string, SandboxStoredPlan>(StringComparer.Ordinal);
            if (plansElement.GetArrayLength() > MaxPlans)
                throw new InvalidDataException($"Sandbox approval store '{_path}' has too many plans.");
            foreach (var element in plansElement.EnumerateArray())
            {
                var (key, record) = ReadPlan(element);
                if (!plans.TryAdd(key, record))
                    throw new InvalidDataException($"Sandbox approval store '{_path}' contains duplicate plan '{key}'.");
            }

            var delegations = new Dictionary<string, SandboxStoredDelegation>(StringComparer.Ordinal);
            if (delegationsElement.GetArrayLength() > MaxDelegations)
                throw new InvalidDataException($"Sandbox approval store '{_path}' has too many delegations.");
            var childInvocations = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in delegationsElement.EnumerateArray())
            {
                var (key, record) = ReadDelegation(element);
                if (!delegations.TryAdd(key, record))
                    throw new InvalidDataException($"Sandbox approval store '{_path}' contains duplicate delegation '{key}'.");
                if (!childInvocations.Add(record.ChildInvocationId))
                {
                    throw new InvalidDataException(
                        $"Sandbox approval store '{_path}' has duplicate child invocation identities.");
                }
            }

            var flowSessions = new Dictionary<string, SandboxStoredFlowSession>(StringComparer.Ordinal);
            if (flowSessionsElement.GetArrayLength() > MaxFlowSessions)
                throw new InvalidDataException($"Sandbox approval store '{_path}' has too many flow sessions.");
            foreach (var element in flowSessionsElement.EnumerateArray())
            {
                var (key, record) = ReadFlowSession(element);
                if (!flowSessions.TryAdd(key, record))
                    throw new InvalidDataException($"Sandbox approval store '{_path}' contains duplicate flow session '{key}'.");
            }

            foreach (var approval in approvals.Values)
            {
                if (approval.PlanToken is not { } planToken)
                    continue;
                if (!plans.TryGetValue(planToken, out var plan)
                    || !string.Equals(plan.InvocationId, approval.InvocationId, StringComparison.Ordinal)
                    || !string.Equals(plan.SessionId, approval.SessionId, StringComparison.Ordinal)
                    || !string.Equals(plan.Principal, approval.Principal, StringComparison.Ordinal)
                    || !string.Equals(plan.PlanDigest, approval.PlanDigest, StringComparison.Ordinal)
                    || plan.PolicyEpoch != approval.PolicyEpoch)
                {
                    throw new InvalidDataException(
                        $"Sandbox approval store '{_path}' has an approval that does not match its plan.");
                }
            }

            return new SandboxApprovalSnapshot(resources, approvals, plans, delegations, flowSessions);
        }
    }

    public void Write(SandboxApprovalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Resources.Count > MaxResources
            || snapshot.Approvals.Count > MaxApprovals
            || snapshot.Plans.Count > MaxPlans
            || snapshot.Delegations.Count > MaxDelegations
            || snapshot.FlowSessions.Count > MaxFlowSessions)
        {
            throw new IOException($"Sandbox approval store '{_path}' exceeds its entry bound.");
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WritePropertyName("resources");
            writer.WriteStartArray();
            foreach (var pair in snapshot.Resources.OrderBy(item => item.Key, StringComparer.Ordinal))
                WriteResource(writer, pair.Key, pair.Value);
            writer.WriteEndArray();
            writer.WritePropertyName("approvals");
            writer.WriteStartArray();
            foreach (var pair in snapshot.Approvals.OrderBy(item => item.Key, StringComparer.Ordinal))
                WriteApproval(writer, pair.Key, pair.Value);
            writer.WriteEndArray();
            writer.WritePropertyName("plans");
            writer.WriteStartArray();
            foreach (var pair in snapshot.Plans.OrderBy(item => item.Key, StringComparer.Ordinal))
                WritePlan(writer, pair.Key, pair.Value);
            writer.WriteEndArray();
            writer.WritePropertyName("delegations");
            writer.WriteStartArray();
            foreach (var pair in snapshot.Delegations.OrderBy(item => item.Key, StringComparer.Ordinal))
                WriteDelegation(writer, pair.Key, pair.Value);
            writer.WriteEndArray();
            writer.WritePropertyName("flowSessions");
            writer.WriteStartArray();
            foreach (var pair in snapshot.FlowSessions.OrderBy(item => item.Key, StringComparer.Ordinal))
                WriteFlowSession(writer, pair.Key, pair.Value);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (buffer.WrittenCount > MaxDocumentBytes)
        {
            throw new IOException(
                $"Sandbox approval store '{_path}' would be {buffer.WrittenCount} bytes, above the {MaxDocumentBytes}-byte bound.");
        }

        lock (_gate)
        {
            SandboxFileOperationLedger.WriteAtomic(_path, buffer.WrittenSpan);
        }
    }

    private static void WriteResource(Utf8JsonWriter writer, string handle, SandboxStoredResource record)
    {
        writer.WriteStartObject();
        writer.WriteString("handle", handle);
        writer.WriteString("operation", record.Operation);
        writer.WriteString("objectIdentity", record.ObjectIdentity);
        writer.WriteString("accessMode", record.AccessMode);
        writer.WriteString("invocationId", record.InvocationId);
        writer.WriteString("sessionId", record.SessionId);
        writer.WriteString("principal", record.Principal);
        writer.WriteNumber("policyEpoch", record.PolicyEpoch);
        writer.WriteNumber("maxUses", record.MaxUses);
        writer.WriteNumber("usageCount", record.UsageCount);
        if (record.ExpiresAt is { } expiresAt)
            writer.WriteString("expiresAt", expiresAt);
        writer.WriteNumber("labels", (int)record.FlowLabels);
        writer.WriteEndObject();
    }

    private static void WriteApproval(Utf8JsonWriter writer, string ticket, SandboxStoredApproval record)
    {
        writer.WriteStartObject();
        writer.WriteString("ticket", ticket);
        writer.WriteString("invocationId", record.InvocationId);
        writer.WriteString("sessionId", record.SessionId);
        writer.WriteString("principal", record.Principal);
        writer.WriteString("planDigest", record.PlanDigest);
        writer.WriteNumber("policyEpoch", record.PolicyEpoch);
        writer.WriteString("expiresAt", record.ExpiresAt);
        if (record.PlanToken is not null)
            writer.WriteString("planToken", record.PlanToken);
        writer.WriteBoolean("consumed", record.Consumed);
        writer.WriteEndObject();
    }

    private static void WritePlan(Utf8JsonWriter writer, string handle, SandboxStoredPlan record)
    {
        writer.WriteStartObject();
        writer.WriteString("handle", handle);
        writer.WriteString("invocationId", record.InvocationId);
        writer.WriteString("sessionId", record.SessionId);
        writer.WriteString("principal", record.Principal);
        writer.WriteString("planDigest", record.PlanDigest);
        writer.WriteNumber("policyEpoch", record.PolicyEpoch);
        writer.WriteString("expiresAt", record.ExpiresAt);
        writer.WriteString("state", record.State.ToString());
        writer.WriteEndObject();
    }

    private static (string Key, SandboxStoredResource Record) ReadResource(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Sandbox approval resource is not an object.");
        var handle = RequiredField(element, "handle");
        if (!SandboxFieldValidation.IsField(handle, SandboxChannelLimits.Default.MaxFieldBytes))
            throw new InvalidDataException("Sandbox approval resource handle is invalid.");
        var operation = RequiredField(element, "operation");
        var objectIdentity = RequiredField(element, "objectIdentity");
        var accessMode = RequiredField(element, "accessMode");
        var invocationId = RequiredField(element, "invocationId");
        var sessionId = RequiredField(element, "sessionId");
        var principal = RequiredField(element, "principal");
        var maxField = SandboxChannelLimits.Default.MaxFieldBytes;
        if (!SandboxFieldValidation.IsField(operation, maxField)
            || !SandboxFieldValidation.IsField(objectIdentity, maxField)
            || !SandboxFieldValidation.IsField(accessMode, maxField)
            || !SandboxFieldValidation.IsField(invocationId, maxField)
            || !SandboxFieldValidation.IsField(sessionId, maxField)
            || !SandboxFieldValidation.IsField(principal, maxField))
        {
            throw new InvalidDataException("Sandbox approval resource fields are invalid.");
        }

        var policyEpoch = RequiredLong(element, "policyEpoch");
        var maxUses = RequiredInt(element, "maxUses");
        var usageCount = RequiredInt(element, "usageCount");
        if (policyEpoch < 1 || maxUses < 1 || usageCount < 0 || usageCount > maxUses)
            throw new InvalidDataException("Sandbox approval resource accounting is invalid.");
        DateTimeOffset? expiresAt = null;
        if (element.TryGetProperty("expiresAt", out var expiryElement))
        {
            if (expiryElement.ValueKind != JsonValueKind.String
                || !expiryElement.TryGetDateTimeOffset(out var parsedExpiry))
            {
                throw new InvalidDataException("Sandbox approval resource expiry is invalid.");
            }
            expiresAt = parsedExpiry;
        }

        var rawLabels = RequiredInt(element, "labels");
        var flowLabels = (SandboxFlowLabels)rawLabels;
        if (!SandboxFlowPolicy.TryNormalize(flowLabels, out var normalizedLabels)
            || normalizedLabels != flowLabels)
        {
            throw new InvalidDataException("Sandbox approval resource labels are invalid.");
        }

        return (
            handle,
            new SandboxStoredResource(
                operation,
                objectIdentity,
                accessMode,
                invocationId,
                sessionId,
                principal,
                policyEpoch,
                maxUses,
                usageCount,
                expiresAt,
                flowLabels));
    }

    private static (string Key, SandboxStoredApproval Record) ReadApproval(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Sandbox approval ticket is not an object.");
        var ticket = RequiredField(element, "ticket");
        var maxField = SandboxChannelLimits.Default.MaxFieldBytes;
        if (!SandboxFieldValidation.IsField(ticket, maxField))
            throw new InvalidDataException("Sandbox approval ticket id is invalid.");
        var invocationId = RequiredField(element, "invocationId");
        var sessionId = RequiredField(element, "sessionId");
        var principal = RequiredField(element, "principal");
        var planDigest = RequiredField(element, "planDigest");
        if (!SandboxFieldValidation.IsField(invocationId, maxField)
            || !SandboxFieldValidation.IsField(sessionId, maxField)
            || !SandboxFieldValidation.IsField(principal, maxField)
            || !SandboxFieldValidation.IsDigest(planDigest))
        {
            throw new InvalidDataException("Sandbox approval ticket fields are invalid.");
        }

        var policyEpoch = RequiredLong(element, "policyEpoch");
        if (policyEpoch < 1)
            throw new InvalidDataException("Sandbox approval policy epoch is invalid.");
        if (!element.TryGetProperty("expiresAt", out var expiresElement)
            || expiresElement.ValueKind != JsonValueKind.String
            || !expiresElement.TryGetDateTimeOffset(out var expiresAt))
        {
            throw new InvalidDataException("Sandbox approval ticket expiry is invalid.");
        }

        string? planToken = null;
        if (element.TryGetProperty("planToken", out var planTokenElement))
        {
            if (planTokenElement.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Sandbox approval plan token is invalid.");
            planToken = planTokenElement.GetString()!;
            if (!SandboxFieldValidation.IsField(planToken, maxField))
                throw new InvalidDataException("Sandbox approval plan token is invalid.");
        }

        if (!element.TryGetProperty("consumed", out var consumedElement)
            || consumedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException("Sandbox approval consumed flag is invalid.");
        }

        return (
            ticket,
            new SandboxStoredApproval(
                invocationId,
                sessionId,
                principal,
                planDigest,
                policyEpoch,
                expiresAt,
                planToken,
                consumedElement.GetBoolean()));
    }

    private static (string Key, SandboxStoredPlan Record) ReadPlan(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Sandbox plan is not an object.");
        var handle = RequiredField(element, "handle");
        var maxField = SandboxChannelLimits.Default.MaxFieldBytes;
        if (!SandboxFieldValidation.IsField(handle, maxField))
            throw new InvalidDataException("Sandbox plan handle is invalid.");
        var invocationId = RequiredField(element, "invocationId");
        var sessionId = RequiredField(element, "sessionId");
        var principal = RequiredField(element, "principal");
        var planDigest = RequiredField(element, "planDigest");
        if (!SandboxFieldValidation.IsField(invocationId, maxField)
            || !SandboxFieldValidation.IsField(sessionId, maxField)
            || !SandboxFieldValidation.IsField(principal, maxField)
            || !SandboxFieldValidation.IsDigest(planDigest))
        {
            throw new InvalidDataException("Sandbox plan fields are invalid.");
        }

        var policyEpoch = RequiredLong(element, "policyEpoch");
        if (policyEpoch < 1)
            throw new InvalidDataException("Sandbox plan policy epoch is invalid.");
        if (!element.TryGetProperty("expiresAt", out var expiresElement)
            || expiresElement.ValueKind != JsonValueKind.String
            || !expiresElement.TryGetDateTimeOffset(out var expiresAt))
        {
            throw new InvalidDataException("Sandbox plan expiry is invalid.");
        }

        var stateText = RequiredField(element, "state");
        if (!Enum.TryParse<SandboxPlanState>(stateText, ignoreCase: false, out var state)
            || !Enum.IsDefined(state))
        {
            throw new InvalidDataException("Sandbox plan state is invalid.");
        }

        return (
            handle,
            new SandboxStoredPlan(
                handle,
                invocationId,
                sessionId,
                principal,
                planDigest,
                policyEpoch,
                expiresAt,
                state));
    }

    private static void WriteDelegation(Utf8JsonWriter writer, string handle, SandboxStoredDelegation record)
    {
        writer.WriteStartObject();
        writer.WriteString("handle", handle);
        writer.WriteString("parentInvocationId", record.ParentInvocationId);
        writer.WriteString("parentSessionId", record.ParentSessionId);
        writer.WriteString("parentPrincipal", record.ParentPrincipal);
        writer.WriteString("parentProfileId", record.ParentProfileId);
        writer.WriteString("childInvocationId", record.ChildInvocationId);
        writer.WriteString("childSessionId", record.ChildSessionId);
        writer.WriteString("childPrincipal", record.ChildPrincipal);
        writer.WriteString("childProfileId", record.ChildProfileId);
        writer.WriteString("operation", record.Operation);
        writer.WriteString("resource", record.Resource);
        writer.WriteNumber("maxCalls", record.MaxCalls);
        writer.WriteNumber("usedCalls", record.UsedCalls);
        writer.WriteString("expiresAt", record.ExpiresAt);
        writer.WriteNumber("policyEpoch", record.PolicyEpoch);
        writer.WriteBoolean("revoked", record.Revoked);
        writer.WriteEndObject();
    }

    private static (string Key, SandboxStoredDelegation Record) ReadDelegation(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Sandbox approval delegation is not an object.");
        var handle = RequiredField(element, "handle");
        var maxField = SandboxChannelLimits.Default.MaxFieldBytes;
        if (!SandboxFieldValidation.IsField(handle, maxField))
            throw new InvalidDataException("Sandbox approval delegation handle is invalid.");
        var parentInvocationId = RequiredField(element, "parentInvocationId");
        var parentSessionId = RequiredField(element, "parentSessionId");
        var parentPrincipal = RequiredField(element, "parentPrincipal");
        var parentProfileId = RequiredField(element, "parentProfileId");
        var childInvocationId = RequiredField(element, "childInvocationId");
        var childSessionId = RequiredField(element, "childSessionId");
        var childPrincipal = RequiredField(element, "childPrincipal");
        var childProfileId = RequiredField(element, "childProfileId");
        var operation = RequiredField(element, "operation");
        var resource = RequiredField(element, "resource");
        if (!SandboxFieldValidation.IsField(parentInvocationId, maxField)
            || !SandboxFieldValidation.IsField(parentSessionId, maxField)
            || !SandboxFieldValidation.IsField(parentPrincipal, maxField)
            || !SandboxFieldValidation.IsField(parentProfileId, maxField)
            || !SandboxFieldValidation.IsField(childInvocationId, maxField)
            || !SandboxFieldValidation.IsField(childSessionId, maxField)
            || !SandboxFieldValidation.IsField(childPrincipal, maxField)
            || !SandboxFieldValidation.IsField(childProfileId, maxField)
            || !SandboxFieldValidation.IsField(operation, maxField)
            || !SandboxFieldValidation.IsField(resource, maxField)
            || string.Equals(parentInvocationId, childInvocationId, StringComparison.Ordinal)
            || string.Equals(parentSessionId, childSessionId, StringComparison.Ordinal)
            || string.Equals(parentPrincipal, childPrincipal, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Sandbox approval delegation fields are invalid.");
        }

        var maxCalls = RequiredInt(element, "maxCalls");
        var usedCalls = RequiredInt(element, "usedCalls");
        if (maxCalls < 1 || usedCalls < 0 || usedCalls > maxCalls)
            throw new InvalidDataException("Sandbox approval delegation accounting is invalid.");
        if (!element.TryGetProperty("expiresAt", out var expiresElement)
            || expiresElement.ValueKind != JsonValueKind.String
            || !expiresElement.TryGetDateTimeOffset(out var expiresAt))
        {
            throw new InvalidDataException("Sandbox approval delegation expiry is invalid.");
        }

        var policyEpoch = RequiredLong(element, "policyEpoch");
        if (policyEpoch < 1)
            throw new InvalidDataException("Sandbox approval delegation policy epoch is invalid.");
        if (!element.TryGetProperty("revoked", out var revokedElement)
            || revokedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException("Sandbox approval delegation revoked flag is invalid.");
        }

        return (
            handle,
            new SandboxStoredDelegation(
                handle,
                parentInvocationId,
                parentSessionId,
                parentPrincipal,
                parentProfileId,
                childInvocationId,
                childSessionId,
                childPrincipal,
                childProfileId,
                operation,
                resource,
                maxCalls,
                usedCalls,
                expiresAt,
                policyEpoch,
                revokedElement.GetBoolean()));
    }

    private static void WriteFlowSession(
        Utf8JsonWriter writer,
        string sessionId,
        SandboxStoredFlowSession record)
    {
        writer.WriteStartObject();
        writer.WriteString("sessionId", sessionId);
        writer.WriteNumber("labels", (int)record.Labels);
        writer.WriteEndObject();
    }

    private static (string Key, SandboxStoredFlowSession Record) ReadFlowSession(
        JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Sandbox approval flow session is not an object.");
        var sessionId = RequiredField(element, "sessionId");
        var maxField = SandboxChannelLimits.Default.MaxFieldBytes;
        if (!SandboxFieldValidation.IsField(sessionId, maxField))
            throw new InvalidDataException("Sandbox approval flow session id is invalid.");
        var rawLabels = RequiredInt(element, "labels");
        var labels = (SandboxFlowLabels)rawLabels;
        if (!SandboxFlowPolicy.TryNormalize(labels, out var normalized)
            || normalized != labels)
        {
            throw new InvalidDataException("Sandbox approval flow session labels are invalid.");
        }

        return (sessionId, new SandboxStoredFlowSession(sessionId, labels));
    }

    private static string RequiredField(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Sandbox approval store field '{name}' is missing or invalid.");
        }

        return value.GetString() ?? string.Empty;
    }

    private static long RequiredLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var parsed))
        {
            throw new InvalidDataException($"Sandbox approval store field '{name}' is missing or invalid.");
        }

        return parsed;
    }

    private static int RequiredInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var parsed))
        {
            throw new InvalidDataException($"Sandbox approval store field '{name}' is missing or invalid.");
        }

        return parsed;
    }
}
