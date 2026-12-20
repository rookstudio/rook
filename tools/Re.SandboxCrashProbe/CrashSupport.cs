using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Host.Sandbox;

namespace Re.SandboxCrashProbe;

internal static class ProbeConstants
{
    internal const string Schema = "rook.sandbox.crash-probe.v1";
    internal const string MarkerSchema = "rook.sandbox.crash-marker.v1";
    internal const string EffectSchema = "rook.sandbox.effect.v1";
    internal const string ProfileId = "linux-x64-managed";
    internal const string Principal = "profile-a/package-a@1";
    internal const string Operation = "worker.echo";
    internal const string Resource = "fixture:input";
    internal const string CheckpointOperation = "worker.echo/step";
    internal const string InvocationId = "inv-1";
    internal const string SessionId = "ses-1";
    internal const string ChildInvocationId = "inv-child";
    internal const string ChildSessionId = "ses-child";
    internal const string WorkerOperationSuffix = "@1";
    internal static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
}

internal static class ProbeJson
{
    internal static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    internal static void Write(object value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, Compact));
}

internal sealed class MarkerTimeoutException : Exception
{
    internal MarkerTimeoutException(string message)
        : base(message)
    {
    }
}

internal sealed class StoreRejectedException : Exception
{
    internal StoreRejectedException(string code, string detail)
        : base(detail)
    {
        Code = code;
    }

    internal string Code { get; }
}

internal sealed class CrashController
{
    private readonly string _markersDir;
    private readonly string? _crashPoint;
    private readonly int _holdSeconds;

    internal CrashController(string markersDir, string? crashPoint, int holdSeconds)
    {
        _markersDir = markersDir;
        _crashPoint = string.IsNullOrEmpty(crashPoint) ? null : crashPoint;
        _holdSeconds = holdSeconds;
    }

    internal string Phase { get; set; } = "probe";

    internal void Fire(string point, object? details = null)
    {
        if (!string.Equals(_crashPoint, point, StringComparison.Ordinal))
            return;
        if (point.Length == 0 || !point.All(IsSafePointCharacter))
            throw new InvalidOperationException($"Crash point '{point}' is not a valid marker name.");

        Directory.CreateDirectory(_markersDir);
        var markerPath = Path.Combine(_markersDir, "crash.marker");
        var payload = JsonSerializer.Serialize(
            new
            {
                schema = ProbeConstants.MarkerSchema,
                point,
                phase = Phase,
                pid = Environment.ProcessId,
                details,
            },
            ProbeJson.Compact);
        AtomicWrite(markerPath, Encoding.UTF8.GetBytes(payload));

        var deadline = Environment.TickCount64 + _holdSeconds * 1000L;
        while (Environment.TickCount64 < deadline)
            Thread.Sleep(25);
        throw new MarkerTimeoutException(
            $"Crash point '{point}' was not killed within {_holdSeconds} seconds.");
    }

    internal static void AtomicWrite(string path, ReadOnlySpan<byte> bytes)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException($"Path '{path}' has no parent directory.");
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

    internal static void AtomicWriteText(string path, string text) =>
        AtomicWrite(path, Encoding.UTF8.GetBytes(text));

    private static bool IsSafePointCharacter(char character) =>
        character is >= 'a' and <= 'z'
            or >= 'A' and <= 'Z'
            or >= '0' and <= '9'
            or '.'
            or '-'
            or '_';
}

internal sealed class CrashLedger : ISandboxOperationLedger
{
    private readonly SandboxFileOperationLedger _inner;
    private readonly CrashController _crash;

    internal CrashLedger(SandboxFileOperationLedger inner, CrashController crash)
    {
        _inner = inner;
        _crash = crash;
    }

    public void Refresh() => _inner.Refresh();

    public bool TryGetEntry(string operation, string step, out SandboxLedgerEntry entry) =>
        _inner.TryGetEntry(operation, step, out entry);

    public bool TryGetBinding(string operation, out SandboxOperationBinding binding) =>
        _inner.TryGetBinding(operation, out binding);

    public void CommitClaim(SandboxLedgerEntry entry, SandboxOperationBinding binding)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _crash.Fire(
            "claim-commit-before",
            new { operation = entry.Operation, step = entry.Step, policyEpoch = entry.PolicyEpoch });
        _inner.CommitClaim(entry, binding);
        _crash.Fire(
            "claim-commit-after",
            new { operation = entry.Operation, step = entry.Step, policyEpoch = entry.PolicyEpoch });
    }

    public bool TrySetState(
        string operation,
        string step,
        SandboxLedgerState state,
        out SandboxLedgerEntry entry)
    {
        var prefix = state switch
        {
            SandboxLedgerState.Success => "terminal-write",
            SandboxLedgerState.Indeterminate => "indeterminate-write",
            _ => "ledger-write",
        };
        _crash.Fire(
            $"{prefix}-before",
            new { operation, step, state = state.ToString() });
        var changed = _inner.TrySetState(operation, step, state, out entry);
        _crash.Fire(
            $"{prefix}-after",
            new
            {
                operation,
                step,
                state = state.ToString(),
                changed,
                storedState = entry?.State.ToString(),
            });
        return changed;
    }

    public IReadOnlyList<SandboxLedgerEntry> MarkIndeterminate(
        Func<SandboxLedgerEntry, bool>? shouldRecover = null)
    {
        _crash.Fire("recovery-mark-before");
        var recovered = _inner.MarkIndeterminate(shouldRecover);
        _crash.Fire("recovery-mark-after", new { count = recovered.Count });
        return recovered;
    }
}

internal sealed class CrashJournal : ISandboxOperationJournal
{
    private readonly SandboxFileOperationJournal _inner;
    private readonly CrashController _crash;

    internal CrashJournal(SandboxFileOperationJournal inner, CrashController crash)
    {
        _inner = inner;
        _crash = crash;
    }

    public void Validate() => _inner.Validate();

    public void Append(SandboxJournalRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var prefix = record.Kind switch
        {
            SandboxJournalKind.Intent => "journal-intent",
            SandboxJournalKind.Success => "terminal-journal",
            SandboxJournalKind.Indeterminate => string.Equals(
                _crash.Phase,
                "recovery",
                StringComparison.Ordinal)
                ? "recovery-journal"
                : "indeterminate-journal",
            _ => "journal",
        };
        var details = new
        {
            kind = record.Kind.ToString(),
            operation = record.Entry.Operation,
            step = record.Entry.Step,
            policyEpoch = record.Entry.PolicyEpoch,
            state = record.Entry.State.ToString(),
        };
        _crash.Fire($"{prefix}-before", details);
        _inner.Append(record);
        _crash.Fire($"{prefix}-after", details);
    }
}

internal sealed class CrashApprovalStore : ISandboxApprovalStore
{
    private readonly SandboxFileApprovalStore _inner;
    private readonly CrashController _crash;

    internal CrashApprovalStore(SandboxFileApprovalStore inner, CrashController crash)
    {
        _inner = inner;
        _crash = crash;
    }

    public SandboxApprovalSnapshot Read() => _inner.Read();

    public void Write(SandboxApprovalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var phase = _crash.Phase;
        var details = new
        {
            resources = snapshot.Resources.Count,
            approvals = snapshot.Approvals.Count,
            plans = snapshot.Plans.Count,
            delegations = snapshot.Delegations.Count,
            flowSessions = snapshot.FlowSessions.Count,
        };
        _crash.Fire($"{phase}-write-before", details);
        _inner.Write(snapshot);
        _crash.Fire($"{phase}-write-after", details);
    }
}

internal sealed class CrashEpochStore : ISandboxPolicyEpochStore
{
    private readonly SandboxFilePolicyEpochStore _inner;
    private readonly CrashController _crash;

    internal CrashEpochStore(SandboxFilePolicyEpochStore inner, CrashController crash)
    {
        _inner = inner;
        _crash = crash;
    }

    public long Read() => _inner.Read();

    public long Advance()
    {
        var phase = _crash.Phase;
        _crash.Fire($"{phase}-before-persist");
        var next = _inner.Advance();
        _crash.Fire($"{phase}-after-persist", new { epoch = next });
        return next;
    }

    public T ExecuteLocked<T>(Func<long, T> action) => _inner.ExecuteLocked(action);
}

internal sealed class CrashCheckpointStore : ISandboxCheckpointStore
{
    private readonly SandboxFileCheckpointStore _inner;
    private readonly CrashController _crash;

    internal CrashCheckpointStore(SandboxFileCheckpointStore inner, CrashController crash)
    {
        _inner = inner;
        _crash = crash;
    }

    public SandboxCheckpointSnapshot Read() => _inner.Read();

    public void Write(SandboxCheckpointSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var phase = _crash.Phase;
        var details = new
        {
            checkpoints = snapshot.Checkpoints.Count,
            continuations = snapshot.Continuations.Count,
        };
        _crash.Fire($"{phase}-write-before", details);
        _inner.Write(snapshot);
        _crash.Fire($"{phase}-write-after", details);
    }
}

internal static class ProbeTokens
{
    internal static Func<int, string> Create(string seed)
    {
        var counter = 0;
        return _ =>
        {
            var next = Interlocked.Increment(ref counter);
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:{next}"));
            return Convert.ToHexStringLower(bytes);
        };
    }
}

public sealed class Handoff
{
    public string InvocationId { get; set; } = ProbeConstants.InvocationId;
    public string SessionId { get; set; } = ProbeConstants.SessionId;
    public string Principal { get; set; } = ProbeConstants.Principal;
    public string ProfileId { get; set; } = ProbeConstants.ProfileId;
    public string Operation { get; set; } = ProbeConstants.Operation;
    public string Step { get; set; } = "step-1";
    public string InputDigest { get; set; } = new string('1', 64);
    public string PlanDigest { get; set; } = new string('a', 64);
    public string Resource { get; set; } = ProbeConstants.Resource;
    public bool DirectTicket { get; set; }
    public string? PlanHandle { get; set; }
    public string? Ticket { get; set; }
    public string? CheckpointHandle { get; set; }
    public string? ContinuationHandle { get; set; }
    public string? ChildInvocationId { get; set; } = ProbeConstants.ChildInvocationId;
    public string? ChildSessionId { get; set; } = ProbeConstants.ChildSessionId;
    public string? CheckpointOperation { get; set; } = ProbeConstants.CheckpointOperation;
    public string? CheckpointResource { get; set; } = ProbeConstants.Resource;

    internal static Handoff Load(string path)
    {
        var text = File.ReadAllText(path);
        var handoff = JsonSerializer.Deserialize<Handoff>(text, ProbeJson.Compact);
        return handoff ?? throw new InvalidDataException($"Handoff '{path}' is empty or invalid.");
    }

    internal void Save(string path) =>
        CrashController.AtomicWriteText(
            path,
            JsonSerializer.Serialize(this, ProbeJson.Compact));
}

internal sealed class Options
{
    internal string Command { get; init; } = string.Empty;
    internal string StateRoot { get; init; } = string.Empty;
    internal string MarkersDir { get; init; } = string.Empty;
    internal string HandoffPath { get; init; } = string.Empty;
    internal string? CrashPoint { get; init; }
    internal int HoldSeconds { get; init; } = 60;
    internal string TokenSeed { get; init; } = "crash-probe";
    internal string? Step { get; init; }
    internal string Operation { get; init; } = ProbeConstants.Operation;
    internal string? InputDigest { get; init; }
    internal string? PlanDigest { get; init; }
    internal bool DirectTicket { get; init; }
    internal int DispatchDelayMs { get; init; }
    internal string? DispatchReleaseFile { get; init; }
    internal string? EffectGateReady { get; init; }
    internal string Domain { get; init; } = "acme";
    internal long Sequence { get; init; } = 1;
    internal string Digest { get; init; } = new string('b', 64);
    internal IReadOnlyList<string> Revoked { get; init; } = [];
    internal IReadOnlyList<string> KnownDomains { get; init; } = ["acme", "beta.example", "z.acme"];
    internal string? Module { get; init; }
    internal int Count { get; init; } = 1;
    internal bool WithContinuation { get; init; }
    internal string? ContinuationOverride { get; init; }
    internal string? Error { get; init; }

    internal static Options Parse(string[] args)
    {
        if (args.Length == 0)
            return Invalid("missing command");

        string? stateRoot = null;
        string? markersDir = null;
        string? handoffPath = null;
        string? crashPoint = null;
        string? step = null;
        string? operation = null;
        string? inputDigest = null;
        string? planDigest = null;
        string? dispatchReleaseFile = null;
        string? effectGateReady = null;
        string? domain = null;
        string? digest = null;
        string? module = null;
        string? continuationOverride = null;
        string? tokenSeed = null;
        var holdSeconds = 60;
        var dispatchDelayMs = 0;
        var count = 1;
        long sequence = 1;
        var directTicket = false;
        var withContinuation = false;
        var revoked = new List<string>();
        var knownDomains = new List<string> { "acme", "beta.example", "z.acme" };
        string? error = null;
        var command = args[0];

        for (var index = 1; index < args.Length; index++)
        {
            var arg = args[index];
            string? NextValue()
            {
                if (index + 1 >= args.Length)
                {
                    error = $"missing value after {arg}";
                    return null;
                }

                index++;
                return args[index];
            }

            switch (arg)
            {
                case "--state-root":
                    stateRoot = NextValue();
                    break;
                case "--markers-dir":
                    markersDir = NextValue();
                    break;
                case "--handoff":
                    handoffPath = NextValue();
                    break;
                case "--crash-point":
                    crashPoint = NextValue();
                    break;
                case "--step":
                    step = NextValue();
                    break;
                case "--operation":
                    operation = NextValue();
                    break;
                case "--input-digest":
                    inputDigest = NextValue();
                    break;
                case "--plan-digest":
                    planDigest = NextValue();
                    break;
                case "--dispatch-release-file":
                    dispatchReleaseFile = NextValue();
                    break;
                case "--effect-gate-ready":
                    effectGateReady = NextValue();
                    break;
                case "--domain":
                    domain = NextValue();
                    break;
                case "--digest":
                    digest = NextValue();
                    break;
                case "--module":
                    module = NextValue();
                    break;
                case "--continuation":
                    continuationOverride = NextValue();
                    break;
                case "--revoked":
                    var revokedValue = NextValue();
                    if (revokedValue is not null)
                        revoked.Add(revokedValue);
                    break;
                case "--known-domains":
                    var domainsValue = NextValue();
                    if (domainsValue is not null)
                    {
                        knownDomains.Clear();
                        foreach (var item in domainsValue.Split(','))
                        {
                            var trimmed = item.Trim();
                            if (trimmed.Length > 0)
                                knownDomains.Add(trimmed);
                        }
                    }
                    break;
                case "--hold-seconds":
                    var holdValue = NextValue();
                    if (holdValue is not null
                        && (!int.TryParse(
                                holdValue,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out holdSeconds)
                            || holdSeconds <= 0))
                    {
                        error = "--hold-seconds must be a positive integer";
                    }
                    break;
                case "--dispatch-delay-ms":
                    var delayValue = NextValue();
                    if (delayValue is not null
                        && (!int.TryParse(
                                delayValue,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out dispatchDelayMs)
                            || dispatchDelayMs < 0))
                    {
                        error = "--dispatch-delay-ms must be a non-negative integer";
                    }
                    break;
                case "--count":
                    var countValue = NextValue();
                    if (countValue is not null
                        && (!int.TryParse(
                                countValue,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out count)
                            || count <= 0))
                    {
                        error = "--count must be a positive integer";
                    }
                    break;
                case "--sequence":
                    var sequenceValue = NextValue();
                    if (sequenceValue is not null
                        && (!long.TryParse(
                                sequenceValue,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out sequence)
                            || sequence <= 0))
                    {
                        error = "--sequence must be a positive integer";
                    }
                    break;
                case "--token-seed":
                    tokenSeed = NextValue();
                    break;
                case "--direct-ticket":
                    directTicket = true;
                    break;
                case "--with-continuation":
                    withContinuation = true;
                    break;
                default:
                    error = $"unknown argument {arg}";
                    break;
            }

            if (error is not null)
                return Invalid(error);
        }

        if (string.IsNullOrWhiteSpace(stateRoot))
            return Invalid("--state-root is required");

        try
        {
            var fullStateRoot = Path.GetFullPath(stateRoot);
            return new Options
            {
                Command = command,
                StateRoot = fullStateRoot,
                MarkersDir = Path.GetFullPath(
                    markersDir ?? Path.Combine(fullStateRoot, "markers")),
                HandoffPath = Path.GetFullPath(
                    handoffPath ?? Path.Combine(fullStateRoot, "probe", "handoff.json")),
                CrashPoint = crashPoint,
                HoldSeconds = holdSeconds,
                TokenSeed = tokenSeed ?? "crash-probe",
                Step = step,
                Operation = operation ?? ProbeConstants.Operation,
                InputDigest = inputDigest,
                PlanDigest = planDigest,
                DirectTicket = directTicket,
                DispatchDelayMs = dispatchDelayMs,
                DispatchReleaseFile = dispatchReleaseFile is null
                    ? null
                    : Path.GetFullPath(dispatchReleaseFile),
                EffectGateReady = effectGateReady is null
                    ? null
                    : Path.GetFullPath(effectGateReady),
                Domain = domain ?? "acme",
                Sequence = sequence,
                Digest = digest ?? new string('b', 64),
                Revoked = revoked,
                KnownDomains = knownDomains,
                Module = module,
                Count = count,
                WithContinuation = withContinuation,
                ContinuationOverride = continuationOverride,
            };
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Invalid(exception.Message);
        }
    }

    private static Options Invalid(string error) => new()
    {
        Error = error,
    };
}
