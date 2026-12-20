using System.Buffers;
using System.Text.Json;

namespace Re.Host.Sandbox;

/// <summary>Durable single-file operation ledger for the sandbox broker. Every state transition
/// is written through a sibling temporary file and flushed before the caller may dispatch or
/// observe the new state. Malformed, oversized or contradictory state fails closed instead of
/// starting with an empty ledger.</summary>
internal sealed class SandboxFileOperationLedger : ISandboxOperationLedger
{
    private const int SchemaVersion = 2;
    private const int MaxDocumentBytes = 16 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Dictionary<(string Operation, string Step), SandboxLedgerEntry> _entries = new();
    private readonly Dictionary<string, SandboxOperationBinding> _bindings = new(StringComparer.Ordinal);

    internal SandboxFileOperationLedger(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        Load();
    }

    public void Refresh()
    {
        lock (_gate)
        {
            _entries.Clear();
            _bindings.Clear();
            Load();
        }
    }

    public bool TryGetEntry(string operation, string step, out SandboxLedgerEntry entry)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue((operation, step), out var found))
            {
                entry = found;
                return true;
            }

            entry = null!;
            return false;
        }
    }

    public bool TryGetBinding(string operation, out SandboxOperationBinding binding)
    {
        lock (_gate)
        {
            if (_bindings.TryGetValue(operation, out var found))
            {
                binding = found;
                return true;
            }

            binding = null!;
            return false;
        }
    }

    public void CommitClaim(SandboxLedgerEntry entry, SandboxOperationBinding binding)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(binding);
        lock (_gate)
        {
            if (_entries.ContainsKey((entry.Operation, entry.Step)))
                throw new InvalidOperationException("The operation claim already exists.");
            if (_bindings.TryGetValue(entry.Operation, out var existing)
                && existing != binding)
            {
                throw new InvalidOperationException("The operation binding conflicts with a claim.");
            }

            var entries = new Dictionary<(string, string), SandboxLedgerEntry>(_entries)
            {
                [(entry.Operation, entry.Step)] = entry,
            };
            var bindings = new Dictionary<string, SandboxOperationBinding>(_bindings)
            {
                [entry.Operation] = binding,
            };
            Persist(entries, bindings);
            _entries[(entry.Operation, entry.Step)] = entry;
            _bindings[entry.Operation] = binding;
        }
    }

    public bool TrySetState(
        string operation,
        string step,
        SandboxLedgerState state,
        out SandboxLedgerEntry entry)
    {
        lock (_gate)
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
            var entries = new Dictionary<(string, string), SandboxLedgerEntry>(_entries)
            {
                [(operation, step)] = updated,
            };
            Persist(entries, _bindings);
            _entries[(operation, step)] = updated;
            entry = updated;
            return true;
        }
    }

    public IReadOnlyList<SandboxLedgerEntry> MarkIndeterminate(
        Func<SandboxLedgerEntry, bool>? shouldRecover = null)
    {
        lock (_gate)
        {
            var recovered = new List<SandboxLedgerEntry>();
            var entries = new Dictionary<(string, string), SandboxLedgerEntry>(_entries);
            foreach (var pair in _entries)
            {
                if (pair.Value.State != SandboxLedgerState.Intent)
                    continue;
                if (shouldRecover is not null && !shouldRecover(pair.Value))
                    continue;
                var updated = pair.Value with { State = SandboxLedgerState.Indeterminate };
                entries[pair.Key] = updated;
                recovered.Add(updated);
            }

            if (recovered.Count > 0)
            {
                Persist(entries, _bindings);
                foreach (var updated in recovered)
                    _entries[(updated.Operation, updated.Step)] = updated;
            }

            return recovered;
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
            return;
        var info = new FileInfo(_path);
        if (info.Length > MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"Sandbox ledger '{_path}' is {info.Length} bytes, above the {MaxDocumentBytes}-byte bound.");
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(_path));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("schemaVersion", out var schema)
            || schema.GetInt32() != SchemaVersion
            || !root.TryGetProperty("entries", out var entriesElement)
            || entriesElement.ValueKind != JsonValueKind.Array
            || !root.TryGetProperty("bindings", out var bindingsElement)
            || bindingsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Sandbox ledger '{_path}' has an unsupported shape.");
        }

        var entries = new Dictionary<(string Operation, string Step), SandboxLedgerEntry>();
        foreach (var element in entriesElement.EnumerateArray())
        {
            var entry = ReadEntry(element);
            if (!entries.TryAdd((entry.Operation, entry.Step), entry))
            {
                throw new InvalidDataException(
                    $"Sandbox ledger '{_path}' contains duplicate operation step '{entry.Operation}/{entry.Step}'.");
            }
        }

        var bindings = new Dictionary<string, SandboxOperationBinding>(StringComparer.Ordinal);
        foreach (var element in bindingsElement.EnumerateArray())
        {
            var (operation, binding) = ReadBinding(element);
            if (!bindings.TryAdd(operation, binding))
            {
                throw new InvalidDataException(
                    $"Sandbox ledger '{_path}' contains duplicate operation binding '{operation}'.");
            }

            foreach (var entry in entries.Values.Where(
                         entry => string.Equals(entry.Operation, operation, StringComparison.Ordinal)))
            {
                if (!BindingMatches(entry, binding))
                {
                    throw new InvalidDataException(
                        $"Sandbox ledger '{_path}' has an operation binding that conflicts with its entries.");
                }
            }
        }

        foreach (var entry in entries.Values)
        {
            if (!bindings.TryGetValue(entry.Operation, out var binding)
                || !BindingMatches(entry, binding))
            {
                throw new InvalidDataException(
                    $"Sandbox ledger '{_path}' has an operation entry without a matching binding.");
            }
        }

        foreach (var pair in entries)
            _entries[pair.Key] = pair.Value;
        foreach (var pair in bindings)
            _bindings[pair.Key] = pair.Value;
    }

    private void Persist(
        IReadOnlyDictionary<(string Operation, string Step), SandboxLedgerEntry> entries,
        IReadOnlyDictionary<string, SandboxOperationBinding> bindings)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WritePropertyName("entries");
            writer.WriteStartArray();
            foreach (var entry in entries.Values
                         .OrderBy(item => item.Operation, StringComparer.Ordinal)
                         .ThenBy(item => item.Step, StringComparer.Ordinal))
            {
                WriteEntry(writer, entry);
            }
            writer.WriteEndArray();
            writer.WritePropertyName("bindings");
            writer.WriteStartArray();
            foreach (var pair in bindings
                         .OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                var binding = pair.Value;
                writer.WriteStartObject();
                writer.WriteString("operation", pair.Key);
                writer.WriteString("principal", binding.Principal);
                writer.WriteString("inputDigest", binding.InputDigest);
                writer.WriteString("planDigest", binding.PlanDigest);
                writer.WriteString("invocationId", binding.InvocationId);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (buffer.WrittenCount > MaxDocumentBytes)
        {
            throw new IOException(
                $"Sandbox ledger would be {buffer.WrittenCount} bytes, above the {MaxDocumentBytes}-byte bound.");
        }

        WriteAtomic(_path, buffer.WrittenSpan);
    }

    internal static void WriteAtomic(string path, ReadOnlySpan<byte> bytes)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidDataException($"Sandbox ledger '{path}' has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporary = $"{path}.{Guid.NewGuid():n}.tmp";
        try
        {
            using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }

            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static void WriteEntry(Utf8JsonWriter writer, SandboxLedgerEntry entry)
    {
        writer.WriteStartObject();
        writer.WriteString("operation", entry.Operation);
        writer.WriteString("step", entry.Step);
        writer.WriteString("inputDigest", entry.InputDigest);
        writer.WriteString("planDigest", entry.PlanDigest);
        writer.WriteString("ticketId", entry.TicketId);
        writer.WriteString("principal", entry.Principal);
        writer.WriteString("invocationId", entry.InvocationId);
        writer.WriteNumber("policyEpoch", entry.PolicyEpoch);
        writer.WriteString("state", StateName(entry.State));
        writer.WriteNumber("flowLabels", (int)entry.FlowLabels);
        writer.WriteEndObject();
    }

    private static SandboxLedgerEntry ReadEntry(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Sandbox ledger entry is not an object.");
        var operation = RequiredField(element, "operation");
        var step = RequiredField(element, "step");
        var inputDigest = RequiredDigest(element, "inputDigest");
        var planDigest = RequiredDigest(element, "planDigest");
        var ticketId = RequiredField(element, "ticketId");
        var principal = RequiredField(element, "principal");
        var invocationId = RequiredField(element, "invocationId");
        var epoch = RequiredInt64(element, "policyEpoch");
        if (epoch <= 0)
            throw new InvalidDataException("Sandbox ledger policy epoch is invalid.");
        var state = RequiredField(element, "state") switch
        {
            "intent" => SandboxLedgerState.Intent,
            "success" => SandboxLedgerState.Success,
            "indeterminate" => SandboxLedgerState.Indeterminate,
            _ => throw new InvalidDataException("Sandbox ledger state is unknown."),
        };
        var flowLabels = SandboxFileOperationLedger.ReadFlowLabels(element);
        return new SandboxLedgerEntry(
            operation,
            step,
            inputDigest,
            planDigest,
            ticketId,
            principal,
            invocationId,
            epoch,
            state)
        {
            FlowLabels = flowLabels,
        };
    }

    private static (string Operation, SandboxOperationBinding Binding) ReadBinding(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Sandbox ledger binding is not an object.");
        return (
            RequiredField(element, "operation"),
            new SandboxOperationBinding(
                RequiredField(element, "principal"),
                RequiredDigest(element, "inputDigest"),
                RequiredDigest(element, "planDigest"),
                RequiredField(element, "invocationId")));
    }

    private static bool BindingMatches(SandboxLedgerEntry entry, SandboxOperationBinding binding) =>
        string.Equals(entry.Principal, binding.Principal, StringComparison.Ordinal)
        && string.Equals(entry.InputDigest, binding.InputDigest, StringComparison.Ordinal)
        && string.Equals(entry.PlanDigest, binding.PlanDigest, StringComparison.Ordinal)
        && string.Equals(entry.InvocationId, binding.InvocationId, StringComparison.Ordinal);

    internal static SandboxFlowLabels ReadFlowLabels(JsonElement element)
    {
        if (!element.TryGetProperty("flowLabels", out var labelsElement)
            || labelsElement.ValueKind != JsonValueKind.Number
            || !labelsElement.TryGetInt32(out var rawLabels))
        {
            throw new InvalidDataException("Sandbox ledger flow labels are missing or invalid.");
        }

        var labels = (SandboxFlowLabels)rawLabels;
        if (!SandboxFlowPolicy.TryNormalize(labels, out var normalized) || normalized != labels)
            throw new InvalidDataException("Sandbox ledger flow labels are invalid.");
        return labels;
    }

    private static string RequiredField(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.String
            || !SandboxFieldValidation.IsField(
                value.GetString(), SandboxChannelLimits.Default.MaxFieldBytes))
        {
            throw new InvalidDataException($"Sandbox ledger field '{property}' is missing or invalid.");
        }

        return value.GetString()!;
    }

    private static string RequiredDigest(JsonElement element, string property)
    {
        var value = RequiredField(element, property);
        if (!SandboxFieldValidation.IsDigest(value))
            throw new InvalidDataException($"Sandbox ledger digest '{property}' is invalid.");
        return value;
    }

    private static long RequiredInt64(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var number))
        {
            throw new InvalidDataException($"Sandbox ledger field '{property}' is missing or invalid.");
        }

        return number;
    }

    private static string StateName(SandboxLedgerState state) => state switch
    {
        SandboxLedgerState.Intent => "intent",
        SandboxLedgerState.Success => "success",
        SandboxLedgerState.Indeterminate => "indeterminate",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };
}

/// <summary>Append-only durable journal for broker intents and outcomes. One JSON record per line
/// is flushed to disk before the broker proceeds. The file is bounded and malformed lines fail
/// closed when read for recovery or audit.</summary>
internal sealed class SandboxFileOperationJournal : ISandboxOperationJournal
{
    private const int MaxJournalBytes = 64 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly string _path;

    internal SandboxFileOperationJournal(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(_path)
            ?? throw new ArgumentException("The journal path has no parent directory.", nameof(path));
        Directory.CreateDirectory(directory);
        if (File.Exists(_path) && new FileInfo(_path).Length > MaxJournalBytes)
        {
            throw new InvalidDataException(
                $"Sandbox journal '{_path}' is above the {MaxJournalBytes}-byte bound.");
        }
    }

    public void Validate()
    {
        lock (_gate)
        {
            _ = ReadAllUnlocked();
        }
    }

    public void Append(SandboxJournalRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                writer.WriteStartObject();
                writer.WriteString("kind", record.Kind switch
                {
                    SandboxJournalKind.Intent => "intent",
                    SandboxJournalKind.Success => "success",
                    SandboxJournalKind.Indeterminate => "indeterminate",
                    _ => throw new ArgumentOutOfRangeException(nameof(record)),
                });
                writer.WriteString("at", record.At.ToString("O"));
                writer.WriteNumber("policyEpoch", record.PolicyEpoch);
                writer.WritePropertyName("entry");
                writer.WriteStartObject();
                writer.WriteString("operation", record.Entry.Operation);
                writer.WriteString("step", record.Entry.Step);
                writer.WriteString("inputDigest", record.Entry.InputDigest);
                writer.WriteString("planDigest", record.Entry.PlanDigest);
                writer.WriteString("ticketId", record.Entry.TicketId);
                writer.WriteString("principal", record.Entry.Principal);
                writer.WriteString("invocationId", record.Entry.InvocationId);
                writer.WriteNumber("policyEpoch", record.Entry.PolicyEpoch);
                writer.WriteString("state", record.Entry.State switch
                {
                    SandboxLedgerState.Intent => "intent",
                    SandboxLedgerState.Success => "success",
                    SandboxLedgerState.Indeterminate => "indeterminate",
                    _ => throw new ArgumentOutOfRangeException(nameof(record)),
                });
                writer.WriteNumber("flowLabels", (int)record.Entry.FlowLabels);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            buffer.Write("\n"u8);
            var currentLength = File.Exists(_path) ? new FileInfo(_path).Length : 0;
            if (currentLength + buffer.WrittenCount > MaxJournalBytes)
            {
                throw new IOException(
                    $"Sandbox journal '{_path}' would exceed the {MaxJournalBytes}-byte bound.");
            }

            using var stream = new FileStream(
                _path,
                FileMode.OpenOrCreate,
                FileAccess.Write,
                FileShare.Read,
                4096,
                FileOptions.WriteThrough);
            stream.Seek(0, SeekOrigin.End);
            stream.Write(buffer.WrittenSpan);
            stream.Flush(true);
        }
    }

    internal IReadOnlyList<SandboxJournalRecord> ReadAll()
    {
        lock (_gate)
        {
            return ReadAllUnlocked();
        }
    }

    private IReadOnlyList<SandboxJournalRecord> ReadAllUnlocked()
    {
        if (!File.Exists(_path))
            return [];
        if (new FileInfo(_path).Length > MaxJournalBytes)
        {
            throw new InvalidDataException(
                $"Sandbox journal '{_path}' is above the {MaxJournalBytes}-byte bound.");
        }

        var records = new List<SandboxJournalRecord>();
        foreach (var line in File.ReadLines(_path))
        {
            if (line.Length == 0)
                continue;
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("kind", out var kindElement)
                || kindElement.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("at", out var atElement)
                || !DateTimeOffset.TryParse(
                    atElement.GetString(),
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out var at)
                || !root.TryGetProperty("policyEpoch", out var policyElement)
                || !policyElement.TryGetInt64(out var policyEpoch)
                || !root.TryGetProperty("entry", out var entryElement))
            {
                throw new InvalidDataException($"Sandbox journal '{_path}' contains a malformed record.");
            }

            var kind = kindElement.GetString() switch
            {
                "intent" => SandboxJournalKind.Intent,
                "success" => SandboxJournalKind.Success,
                "indeterminate" => SandboxJournalKind.Indeterminate,
                _ => throw new InvalidDataException($"Sandbox journal '{_path}' contains an unknown kind."),
            };
            var entry = ReadEntry(entryElement);
            records.Add(new SandboxJournalRecord(kind, entry, policyEpoch, at));
        }

        return records;
    }

    private static SandboxLedgerEntry ReadEntry(JsonElement element)
    {
        static string Text(JsonElement source, string property)
        {
            if (!source.TryGetProperty(property, out var value)
                || value.ValueKind != JsonValueKind.String
                || !SandboxFieldValidation.IsField(
                    value.GetString(), SandboxChannelLimits.Default.MaxFieldBytes))
            {
                throw new InvalidDataException($"Sandbox journal entry field '{property}' is missing or invalid.");
            }

            return value.GetString()!;
        }

        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Sandbox journal entry is not an object.");
        var inputDigest = Text(element, "inputDigest");
        var planDigest = Text(element, "planDigest");
        if (!SandboxFieldValidation.IsDigest(inputDigest) || !SandboxFieldValidation.IsDigest(planDigest))
            throw new InvalidDataException("Sandbox journal entry digest is invalid.");
        if (!element.TryGetProperty("policyEpoch", out var epochElement)
            || !epochElement.TryGetInt64(out var epoch))
        {
            throw new InvalidDataException("Sandbox journal entry policy epoch is invalid.");
        }

        var state = Text(element, "state") switch
        {
            "intent" => SandboxLedgerState.Intent,
            "success" => SandboxLedgerState.Success,
            "indeterminate" => SandboxLedgerState.Indeterminate,
            _ => throw new InvalidDataException("Sandbox journal entry state is unknown."),
        };
        var flowLabels = SandboxFileOperationLedger.ReadFlowLabels(element);
        return new SandboxLedgerEntry(
            Text(element, "operation"),
            Text(element, "step"),
            inputDigest,
            planDigest,
            Text(element, "ticketId"),
            Text(element, "principal"),
            Text(element, "invocationId"),
            epoch,
            state)
        {
            FlowLabels = flowLabels,
        };
    }
}
