using System.Buffers;
using System.Text.Json;

namespace Re.Host.Sandbox;

/// <summary>One durable host checkpoint record. Only bounded metadata is stored; the checkpoint
/// payload and any secret values remain outside broker state. A checkpoint binds the invocation,
/// session, principal, profile, operation and selected source identity that produced it, plus
/// its flow labels, policy epoch and expiry so reads can be reauthorized after restart.</summary>
internal sealed record SandboxStoredCheckpoint(
    string Handle,
    string InvocationId,
    string SessionId,
    string Principal,
    string ProfileId,
    string Operation,
    string SourceIdentity,
    int Sequence,
    string ContentDigest,
    long PayloadBytes,
    SandboxFlowLabels FlowLabels,
    long PolicyEpoch,
    DateTimeOffset RecordedAt,
    DateTimeOffset ExpiresAt);

/// <summary>One durable continuation record. A continuation must use a fresh invocation and
/// session from the checkpoint it resumes, retain at least the checkpoint's flow labels and not
/// extend the predecessor expiry. Only one continuation may reference a checkpoint so replay is
/// unambiguous.</summary>
internal sealed record SandboxStoredContinuation(
    string Handle,
    string CheckpointHandle,
    string InvocationId,
    string SessionId,
    string Principal,
    string ProfileId,
    string Operation,
    string SourceIdentity,
    SandboxFlowLabels FlowLabels,
    long PolicyEpoch,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    bool Consumed,
    bool Revoked);

internal sealed record SandboxCheckpointSnapshot(
    IReadOnlyDictionary<string, SandboxStoredCheckpoint> Checkpoints,
    IReadOnlyDictionary<string, SandboxStoredContinuation> Continuations);

/// <summary>Persistence seam for checkpoint/continuation metadata. A broker without a store keeps
/// the same records in memory; a file-backed store reloads and persists them under the broker
/// policy lock.</summary>
internal interface ISandboxCheckpointStore
{
    SandboxCheckpointSnapshot Read();

    void Write(SandboxCheckpointSnapshot snapshot);
}

/// <summary>Bounded atomic JSON storage for checkpoint and continuation metadata. It validates
/// the full snapshot on both write and read: malformed, duplicate, inconsistent or oversized
/// state fails closed. The store is deliberately independent of broker live composition so the
/// durable layout can be integrated under the policy lock without a second store.</summary>
internal sealed class SandboxFileCheckpointStore : ISandboxCheckpointStore
{
    internal const int SchemaVersion = 1;
    internal const int MaxDocumentBytes = 4 * 1024 * 1024;
    internal const int MaxCheckpoints = 4096;
    internal const int MaxContinuations = 4096;
    internal const long MaxPayloadBytes = 1L << 30;

    private static readonly string[] RootFields = ["schemaVersion", "checkpoints", "continuations"];
    private static readonly string[] CheckpointFields =
    [
        "handle",
        "invocationId",
        "sessionId",
        "principal",
        "profileId",
        "operation",
        "sourceIdentity",
        "sequence",
        "contentDigest",
        "payloadBytes",
        "flowLabels",
        "policyEpoch",
        "recordedAt",
        "expiresAt",
    ];
    private static readonly string[] ContinuationFields =
    [
        "handle",
        "checkpointHandle",
        "invocationId",
        "sessionId",
        "principal",
        "profileId",
        "operation",
        "sourceIdentity",
        "flowLabels",
        "policyEpoch",
        "createdAt",
        "expiresAt",
        "consumed",
        "revoked",
    ];

    private readonly object _gate = new();
    private readonly string _path;

    internal SandboxFileCheckpointStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(_path)
            ?? throw new ArgumentException("The checkpoint store path has no parent directory.", nameof(path));
        Directory.CreateDirectory(directory);
    }

    public SandboxCheckpointSnapshot Read()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                return new SandboxCheckpointSnapshot(
                    new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal),
                    new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal));
            }

            var info = new FileInfo(_path);
            if (info.Length > MaxDocumentBytes)
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{_path}' is {info.Length} bytes, above the {MaxDocumentBytes}-byte bound.");
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(File.ReadAllBytes(_path));
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{_path}' is not valid JSON.", exception);
            }

            using (document)
            {
                var root = document.RootElement;
                RequireExactObject(root, RootFields, $"Sandbox checkpoint store '{_path}'");
                if (RequiredInt(root, "schemaVersion") != SchemaVersion)
                    throw new InvalidDataException($"Sandbox checkpoint store '{_path}' has an unsupported schema.");

                var checkpoints = new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal);
                var checkpointElement = RequiredArray(root, "checkpoints");
                if (checkpointElement.GetArrayLength() > MaxCheckpoints)
                {
                    throw new InvalidDataException(
                        $"Sandbox checkpoint store '{_path}' has too many checkpoints.");
                }
                foreach (var element in checkpointElement.EnumerateArray())
                {
                    var record = ReadCheckpoint(element);
                    if (!checkpoints.TryAdd(record.Handle, record))
                    {
                        throw new InvalidDataException(
                            $"Sandbox checkpoint store '{_path}' contains duplicate checkpoint '{record.Handle}'.");
                    }
                }

                var continuations = new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal);
                var continuationElement = RequiredArray(root, "continuations");
                if (continuationElement.GetArrayLength() > MaxContinuations)
                {
                    throw new InvalidDataException(
                        $"Sandbox checkpoint store '{_path}' has too many continuations.");
                }
                foreach (var element in continuationElement.EnumerateArray())
                {
                    var record = ReadContinuation(element);
                    if (!continuations.TryAdd(record.Handle, record))
                    {
                        throw new InvalidDataException(
                            $"Sandbox checkpoint store '{_path}' contains duplicate continuation '{record.Handle}'.");
                    }
                }

                var snapshot = new SandboxCheckpointSnapshot(checkpoints, continuations);
                ValidateSnapshot(snapshot, _path);
                return snapshot;
            }
        }
    }

    public void Write(SandboxCheckpointSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Checkpoints is null || snapshot.Continuations is null)
            throw new InvalidDataException("Sandbox checkpoint snapshot is missing a table.");
        if (snapshot.Checkpoints.Count > MaxCheckpoints || snapshot.Continuations.Count > MaxContinuations)
            throw new IOException($"Sandbox checkpoint store '{_path}' exceeds its entry bound.");
        ValidateSnapshot(snapshot, _path);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WritePropertyName("checkpoints");
            writer.WriteStartArray();
            foreach (var pair in snapshot.Checkpoints.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (!string.Equals(pair.Key, pair.Value.Handle, StringComparison.Ordinal))
                    throw new InvalidDataException("Sandbox checkpoint dictionary key does not match its handle.");
                WriteCheckpoint(writer, pair.Value);
            }
            writer.WriteEndArray();
            writer.WritePropertyName("continuations");
            writer.WriteStartArray();
            foreach (var pair in snapshot.Continuations.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (!string.Equals(pair.Key, pair.Value.Handle, StringComparison.Ordinal))
                    throw new InvalidDataException("Sandbox continuation dictionary key does not match its handle.");
                WriteContinuation(writer, pair.Value);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (buffer.WrittenCount > MaxDocumentBytes)
        {
            throw new IOException(
                $"Sandbox checkpoint store '{_path}' would be {buffer.WrittenCount} bytes, above the {MaxDocumentBytes}-byte bound.");
        }

        lock (_gate)
        {
            SandboxFileOperationLedger.WriteAtomic(_path, buffer.WrittenSpan);
        }
    }

    private static void ValidateSnapshot(SandboxCheckpointSnapshot snapshot, string path)
    {
        if (snapshot.Checkpoints.Count > MaxCheckpoints || snapshot.Continuations.Count > MaxContinuations)
            throw new IOException($"Sandbox checkpoint store '{path}' exceeds its entry bound.");

        var handles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in snapshot.Checkpoints)
        {
            var record = pair.Value;
            ValidateCheckpoint(record);
            if (!string.Equals(pair.Key, record.Handle, StringComparison.Ordinal)
                || !handles.Add(record.Handle))
            {
                throw new InvalidDataException($"Sandbox checkpoint store '{path}' has an inconsistent checkpoint key.");
            }
        }

        var referencedCheckpoints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in snapshot.Continuations)
        {
            var record = pair.Value;
            ValidateContinuation(record);
            if (!string.Equals(pair.Key, record.Handle, StringComparison.Ordinal)
                || !handles.Add(record.Handle))
            {
                throw new InvalidDataException($"Sandbox checkpoint store '{path}' has an inconsistent continuation key.");
            }
            if (!referencedCheckpoints.Add(record.CheckpointHandle))
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{path}' has multiple continuations for one checkpoint.");
            }
            if (!snapshot.Checkpoints.TryGetValue(record.CheckpointHandle, out var checkpoint))
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{path}' has a continuation for a missing checkpoint.");
            }

            if (!string.Equals(record.Principal, checkpoint.Principal, StringComparison.Ordinal)
                || !string.Equals(record.ProfileId, checkpoint.ProfileId, StringComparison.Ordinal)
                || !string.Equals(record.Operation, checkpoint.Operation, StringComparison.Ordinal)
                || !string.Equals(record.SourceIdentity, checkpoint.SourceIdentity, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{path}' has a continuation outside its checkpoint scope.");
            }
            if (string.Equals(record.InvocationId, checkpoint.InvocationId, StringComparison.Ordinal)
                || string.Equals(record.SessionId, checkpoint.SessionId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{path}' has a continuation on the predecessor invocation.");
            }
            if (!SandboxFlowPolicy.AtLeast(record.FlowLabels, checkpoint.FlowLabels))
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{path}' has a continuation that drops flow sensitivity.");
            }
            if (record.PolicyEpoch < checkpoint.PolicyEpoch)
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{path}' has a continuation with a stale policy epoch.");
            }
            if (record.CreatedAt < checkpoint.RecordedAt
                || record.ExpiresAt > checkpoint.ExpiresAt)
            {
                throw new InvalidDataException(
                    $"Sandbox checkpoint store '{path}' has a continuation outside the checkpoint lifetime.");
            }
        }
    }

    private static void ValidateCheckpoint(SandboxStoredCheckpoint record)
    {
        var maxField = SandboxChannelLimits.Default.MaxFieldBytes;
        if (!SandboxFieldValidation.IsField(record.Handle, maxField)
            || !SandboxFieldValidation.IsField(record.InvocationId, maxField)
            || !SandboxFieldValidation.IsField(record.SessionId, maxField)
            || !SandboxFieldValidation.IsField(record.Principal, maxField)
            || !SandboxFieldValidation.IsField(record.ProfileId, maxField)
            || !SandboxFieldValidation.IsField(record.Operation, maxField)
            || !SandboxFieldValidation.IsField(record.SourceIdentity, maxField)
            || !SandboxFieldValidation.IsDigest(record.ContentDigest))
        {
            throw new InvalidDataException("Sandbox checkpoint fields are invalid.");
        }
        if (record.Sequence < 1
            || record.PayloadBytes < 0
            || record.PayloadBytes > MaxPayloadBytes
            || record.PolicyEpoch < 1)
        {
            throw new InvalidDataException("Sandbox checkpoint accounting is invalid.");
        }
        if (!SandboxFlowPolicy.TryNormalize(record.FlowLabels, out var normalized)
            || normalized != record.FlowLabels)
        {
            throw new InvalidDataException("Sandbox checkpoint flow labels are invalid.");
        }
        if (record.ExpiresAt <= record.RecordedAt)
            throw new InvalidDataException("Sandbox checkpoint expiry is not after recording time.");
    }

    private static void ValidateContinuation(SandboxStoredContinuation record)
    {
        var maxField = SandboxChannelLimits.Default.MaxFieldBytes;
        if (!SandboxFieldValidation.IsField(record.Handle, maxField)
            || !SandboxFieldValidation.IsField(record.CheckpointHandle, maxField)
            || !SandboxFieldValidation.IsField(record.InvocationId, maxField)
            || !SandboxFieldValidation.IsField(record.SessionId, maxField)
            || !SandboxFieldValidation.IsField(record.Principal, maxField)
            || !SandboxFieldValidation.IsField(record.ProfileId, maxField)
            || !SandboxFieldValidation.IsField(record.Operation, maxField)
            || !SandboxFieldValidation.IsField(record.SourceIdentity, maxField))
        {
            throw new InvalidDataException("Sandbox continuation fields are invalid.");
        }
        if (record.PolicyEpoch < 1)
            throw new InvalidDataException("Sandbox continuation policy epoch is invalid.");
        if (!SandboxFlowPolicy.TryNormalize(record.FlowLabels, out var normalized)
            || normalized != record.FlowLabels)
        {
            throw new InvalidDataException("Sandbox continuation flow labels are invalid.");
        }
        if (record.ExpiresAt <= record.CreatedAt)
            throw new InvalidDataException("Sandbox continuation expiry is not after creation time.");
    }

    private static void WriteCheckpoint(Utf8JsonWriter writer, SandboxStoredCheckpoint record)
    {
        writer.WriteStartObject();
        writer.WriteString("handle", record.Handle);
        writer.WriteString("invocationId", record.InvocationId);
        writer.WriteString("sessionId", record.SessionId);
        writer.WriteString("principal", record.Principal);
        writer.WriteString("profileId", record.ProfileId);
        writer.WriteString("operation", record.Operation);
        writer.WriteString("sourceIdentity", record.SourceIdentity);
        writer.WriteNumber("sequence", record.Sequence);
        writer.WriteString("contentDigest", record.ContentDigest);
        writer.WriteNumber("payloadBytes", record.PayloadBytes);
        writer.WriteNumber("flowLabels", (int)record.FlowLabels);
        writer.WriteNumber("policyEpoch", record.PolicyEpoch);
        writer.WriteString("recordedAt", record.RecordedAt);
        writer.WriteString("expiresAt", record.ExpiresAt);
        writer.WriteEndObject();
    }

    private static void WriteContinuation(Utf8JsonWriter writer, SandboxStoredContinuation record)
    {
        writer.WriteStartObject();
        writer.WriteString("handle", record.Handle);
        writer.WriteString("checkpointHandle", record.CheckpointHandle);
        writer.WriteString("invocationId", record.InvocationId);
        writer.WriteString("sessionId", record.SessionId);
        writer.WriteString("principal", record.Principal);
        writer.WriteString("profileId", record.ProfileId);
        writer.WriteString("operation", record.Operation);
        writer.WriteString("sourceIdentity", record.SourceIdentity);
        writer.WriteNumber("flowLabels", (int)record.FlowLabels);
        writer.WriteNumber("policyEpoch", record.PolicyEpoch);
        writer.WriteString("createdAt", record.CreatedAt);
        writer.WriteString("expiresAt", record.ExpiresAt);
        writer.WriteBoolean("consumed", record.Consumed);
        writer.WriteBoolean("revoked", record.Revoked);
        writer.WriteEndObject();
    }

    private static SandboxStoredCheckpoint ReadCheckpoint(JsonElement element)
    {
        RequireExactObject(element, CheckpointFields, "Sandbox checkpoint record");
        return new SandboxStoredCheckpoint(
            RequiredField(element, "handle"),
            RequiredField(element, "invocationId"),
            RequiredField(element, "sessionId"),
            RequiredField(element, "principal"),
            RequiredField(element, "profileId"),
            RequiredField(element, "operation"),
            RequiredField(element, "sourceIdentity"),
            RequiredInt(element, "sequence"),
            RequiredField(element, "contentDigest"),
            RequiredLong(element, "payloadBytes"),
            RequiredFlowLabels(element),
            RequiredLong(element, "policyEpoch"),
            RequiredTimestamp(element, "recordedAt"),
            RequiredTimestamp(element, "expiresAt"));
    }

    private static SandboxStoredContinuation ReadContinuation(JsonElement element)
    {
        RequireExactObject(element, ContinuationFields, "Sandbox continuation record");
        return new SandboxStoredContinuation(
            RequiredField(element, "handle"),
            RequiredField(element, "checkpointHandle"),
            RequiredField(element, "invocationId"),
            RequiredField(element, "sessionId"),
            RequiredField(element, "principal"),
            RequiredField(element, "profileId"),
            RequiredField(element, "operation"),
            RequiredField(element, "sourceIdentity"),
            RequiredFlowLabels(element),
            RequiredLong(element, "policyEpoch"),
            RequiredTimestamp(element, "createdAt"),
            RequiredTimestamp(element, "expiresAt"),
            RequiredBool(element, "consumed"),
            RequiredBool(element, "revoked"));
    }

    private static void RequireExactObject(
        JsonElement element,
        string[] expected,
        string description)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{description} is not an object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!expected.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
            {
                throw new InvalidDataException(
                    $"{description} has an unknown or duplicate field '{property.Name}'.");
            }
        }
        if (seen.Count != expected.Length)
            throw new InvalidDataException($"{description} is missing required fields.");
    }

    private static JsonElement RequiredArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"Sandbox checkpoint store field '{name}' is missing or invalid.");
        return value;
    }

    private static string RequiredField(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Sandbox checkpoint store field '{name}' is missing or invalid.");
        return value.GetString() ?? string.Empty;
    }

    private static int RequiredInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var parsed))
        {
            throw new InvalidDataException($"Sandbox checkpoint store field '{name}' is missing or invalid.");
        }
        return parsed;
    }

    private static long RequiredLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var parsed))
        {
            throw new InvalidDataException($"Sandbox checkpoint store field '{name}' is missing or invalid.");
        }
        return parsed;
    }

    private static bool RequiredBool(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException($"Sandbox checkpoint store field '{name}' is missing or invalid.");
        }
        return value.GetBoolean();
    }

    private static DateTimeOffset RequiredTimestamp(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String
            || !value.TryGetDateTimeOffset(out var parsed))
        {
            throw new InvalidDataException($"Sandbox checkpoint store field '{name}' is missing or invalid.");
        }
        return parsed;
    }

    private static SandboxFlowLabels RequiredFlowLabels(JsonElement element)
    {
        var labels = (SandboxFlowLabels)RequiredInt(element, "flowLabels");
        if (!SandboxFlowPolicy.TryNormalize(labels, out var normalized) || normalized != labels)
            throw new InvalidDataException("Sandbox checkpoint flow labels are invalid.");
        return labels;
    }
}
