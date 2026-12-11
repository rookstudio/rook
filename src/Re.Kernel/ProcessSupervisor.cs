using System.Diagnostics;
using System.Text;
using Re.Abi;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Binds an approved process step to the one outside-effect boundary contributed code may
/// call. Binding itself has no effect and writes no intent.</summary>
public interface ISupervisor
{
    /// <summary>Binds one approved step to one operation.</summary>
    IProcessStarter Bind(OperationId operation, StepEnvelope step);
}

/// <summary>Runs one declared process effect through the write-ahead journal. A bound starter is
/// single-use: validation happens before an intent exists, the intent is durable before a handle is
/// issued, and every path that returns after that intent writes one outcome.</summary>
public sealed class ProcessSupervisor : ISupervisor
{
    private readonly IJournal _journal;
    private readonly ICapabilityBroker _broker;
    private readonly IProcessExecutor _executor;
    private readonly IManagedProcessHost? _managedHost;

    /// <summary>Creates process supervision over the same journal, broker and realm as reconciliation.
    /// A managed host, when given, receives a detached child so the session outlives this process;
    /// platform-owned children stay supervised here.</summary>
    public ProcessSupervisor(
        IJournal journal,
        ICapabilityBroker broker,
        ISecretVault secrets,
        LocalRealm realm,
        IManagedProcessHost? managedHost = null)
        : this(journal, broker, new LocalProcessExecutor(secrets, realm), managedHost)
    {
    }

    internal ProcessSupervisor(
        IJournal journal,
        ICapabilityBroker broker,
        IProcessExecutor executor,
        IManagedProcessHost? managedHost = null)
    {
        _journal = journal;
        _broker = broker;
        _executor = executor;
        _managedHost = managedHost;
    }

    /// <summary>Binds one approved step to one operation. No intent is written until contributed
    /// code reaches the returned process boundary.</summary>
    public IProcessStarter Bind(OperationId operation, StepEnvelope step) =>
        new BoundStarter(this, operation, step);

    private async Task<ProcessOutcome> StartAsync(
        OperationId operation, StepEnvelope step, ProcessSpec spec, CancellationToken ct)
    {
        ValidateRequest(step, spec);
        var batch = new[]
        {
            (step, (IReadOnlyDictionary<string, string>)
                new Dictionary<string, string>(StringComparer.Ordinal)),
        };

        // A refused request leaves no intent: it never acquired the right that could reach an
        // outside effect, so recovery has nothing to explain.
        if (_broker.Validate(step) is { } refusal)
            throw new CapabilityRefusedException(refusal);

        await _journal.WriteIntentsAsync(operation, batch, ct);

        ICapability? capability = null;
        ProcessOutcome outcome;
        try
        {
            capability = await _broker.IssueAsync(step, ct);
            outcome = _managedHost is not null && spec.Ownership == ProcessOwnership.Detached
                ? await _executor.StartManagedAsync(spec, capability, _managedHost, ct)
                : await _executor.StartAsync(spec, capability, ct);
        }
        catch (OperationCanceledException)
        {
            outcome = new ProcessOutcome(
                Started: false, Successful: false, ExitCode: null,
                StandardOutput: null, StandardError: null,
                Error: "process start was cancelled", Duration: TimeSpan.Zero);
        }
        catch (CapabilityRefusedException denied)
        {
            outcome = new ProcessOutcome(
                Started: false, Successful: false, ExitCode: null,
                StandardOutput: null, StandardError: null,
                Error: denied.Diagnostic.Code, Duration: TimeSpan.Zero);
        }
        catch (Exception)
        {
            outcome = new ProcessOutcome(
                Started: false, Successful: false, ExitCode: null,
                StandardOutput: null, StandardError: null,
                Error: "process.start-failed", Duration: TimeSpan.Zero);
        }
        finally
        {
            capability?.Dispose();
        }

        // Cancellation cannot leave a cooperative failure looking like a crash. Once an intent is
        // durable, closing it is cleanup and deliberately ignores the caller's cancelled token.
        await _journal.WriteOutcomesAsync(operation, batch, CancellationToken.None);
        return outcome;
    }

    private static void ValidateRequest(StepEnvelope step, ProcessSpec spec)
    {
        var processes = step.Effects
            .Where(effect => effect.Kind == "proc" && effect.Write)
            .ToList();
        if (processes.Count != 1
            || !string.Equals(processes[0].Target, spec.Executable, StringComparison.Ordinal))
            throw new CapabilityRefusedException(new Diagnostic(
                "process.shape", null, null,
                $"step '{step.Id.Value}' must declare exactly the executable it requests"));

        var declaredReads = step.Effects
            .Where(effect => effect.Kind == "fs" && !effect.Write)
            .Select(effect => effect.Target)
            .ToHashSet(StringComparer.Ordinal);
        var requestedReads = spec.Areas.Values
            .Append(spec.WorkingArea)
            .ToHashSet(StringComparer.Ordinal);
        if (!requestedReads.SetEquals(declaredReads))
            throw new CapabilityRefusedException(new Diagnostic(
                "process.shape", null, null,
                $"step '{step.Id.Value}' must declare exactly its working and argument areas"));

        if (spec.Ownership == ProcessOwnership.Platform && !spec.WaitForExit)
            throw new CapabilityRefusedException(new Diagnostic(
                "process.ownership", null, null,
                "a platform-owned process must be supervised through exit"));
        if (spec.Ownership != ProcessOwnership.Platform && spec.WaitForExit)
            throw new CapabilityRefusedException(new Diagnostic(
                "process.ownership", null, null,
                "a handed-off process cannot claim platform supervision"));
    }

    private sealed class BoundStarter(
        ProcessSupervisor owner, OperationId operation, StepEnvelope step) : IProcessStarter
    {
        private int _used;

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _used, 1) != 0)
                throw new InvalidOperationException(
                    $"process step '{step.Id.Value}' has already reached its one process boundary");

            return owner.StartAsync(operation, step, spec, ct);
        }
    }
}

/// <summary>The capability-demanding half of process supervision, separated so ordering and forged
/// handle refusal can be tested without creating a child.</summary>
internal interface IProcessExecutor
{
    Task<ProcessOutcome> StartAsync(
        ProcessSpec spec, ICapability capability, CancellationToken ct);

    /// <summary>Starts a detached request through the durable managed-session host. The default
    /// refuses so a test executor can prove it was never asked to reach the host.</summary>
    Task<ProcessOutcome> StartManagedAsync(
        ProcessSpec spec,
        ICapability capability,
        IManagedProcessHost host,
        CancellationToken ct) =>
        Task.FromException<ProcessOutcome>(new NotSupportedException(
            "this executor cannot start a managed detached process"));
}

internal sealed class LocalProcessExecutor(ISecretVault secrets, LocalRealm realm) : IProcessExecutor
{
    private const string ProcessKind = "proc";
    private readonly LocalProcess _process = new();

    public Task<ProcessOutcome> StartAsync(
        ProcessSpec spec, ICapability capability, CancellationToken ct)
    {
        var replacements = ResolveAreas(spec, capability);
        return WithSecretsAsync(
            spec,
            capability,
            replacements,
            spec.Secrets.ToList(),
            index: 0,
            (resolved, sensitive) => _process.StartAsync(resolved, sensitive, ct),
            ct);
    }

    public Task<ProcessOutcome> StartManagedAsync(
        ProcessSpec spec,
        ICapability capability,
        IManagedProcessHost host,
        CancellationToken ct)
    {
        var replacements = ResolveAreas(spec, capability);
        return WithSecretsAsync(
            spec,
            capability,
            replacements,
            spec.Secrets.ToList(),
            index: 0,
            (resolved, _) => RunManagedAsync(resolved, host, ct),
            ct);
    }

    private Dictionary<string, string> ResolveAreas(ProcessSpec spec, ICapability capability)
    {
        // This is the last line before any path can reach Process.Start. A forged, revoked or
        // attenuated handle stops here without asking the OS for anything.
        CapabilityGuard.Demand(capability, ProcessKind, spec.Executable, write: true);

        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (placeholder, target) in spec.Areas)
        {
            var resolved = realm.Locate(capability, target);

            // A materialized area becomes an element of a separator-joined list the moment a launch
            // builds a classpath or a library path, and on Unix that separator is the colon. A path
            // that carries one would split every entry that follows it, so the process would start
            // with a shattered classpath and load nothing - a silent failure the OS reports only as
            // a missing class. Refuse it here, at the boundary, with a reason instead.
            if (resolved.Contains(Path.PathSeparator))
                throw new CapabilityRefusedException(new Diagnostic(
                    "process.area-path-separator", null, null,
                    $"the area '{target}' resolves to a path containing '{Path.PathSeparator}', "
                    + "which is the path-list separator a launch joins on; a process cannot be "
                    + "started with it"));
            replacements[placeholder] = resolved;
        }

        return replacements;
    }

    private static async Task<ProcessOutcome> RunManagedAsync(
        ResolvedProcess spec, IManagedProcessHost host, CancellationToken ct)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var status = await host.StartAsync(
            new ManagedProcessSpec(
                spec.Executable,
                spec.Arguments,
                spec.WorkingDirectory,
                spec.Environment)
            {
                Censor = spec.Censor,
                ScrubSensitiveEnvironment = spec.ScrubSensitiveEnvironment,
            },
            ct);
        return new ProcessOutcome(
            Started: status.ProcessId is not null,
            Successful: status.ProcessId is not null && status.Error is null,
            ExitCode: null,
            StandardOutput: null,
            StandardError: null,
            Error: status.Error,
            Duration: Stopwatch.GetElapsedTime(startedAt),
            ProcessId: status.ProcessId,
            ProcessStartedAt: status.ProcessStartedAt,
            SessionId: status.SessionId);
    }

    private Task<ProcessOutcome> WithSecretsAsync(
        ProcessSpec spec,
        ICapability capability,
        Dictionary<string, string> replacements,
        IReadOnlyList<KeyValuePair<string, SecretRef>> secretEntries,
        int index,
        Func<ResolvedProcess, IEnumerable<string>, Task<ProcessOutcome>> start,
        CancellationToken ct)
    {
        if (index == secretEntries.Count)
            return start(
                Resolve(spec, capability, replacements),
                secretEntries.Select(entry => replacements[entry.Key]));

        var (placeholder, reference) = secretEntries[index];
        return secrets.UseAsync(
            reference,
            value =>
            {
                replacements[placeholder] = value;
                return WithSecretsAsync(
                    spec, capability, replacements, secretEntries, index + 1, start, ct);
            },
            ct);
    }

    private ResolvedProcess Resolve(
        ProcessSpec spec,
        ICapability capability,
        IReadOnlyDictionary<string, string> replacements)
    {
        string Replace(string value)
        {
            foreach (var (placeholder, replacement) in replacements)
                value = value.Replace(placeholder, replacement, StringComparison.Ordinal);
            return value;
        }

        var censor = new Dictionary<string, string>(spec.Censor, StringComparer.Ordinal);
        foreach (var secret in spec.Secrets.Keys)
            if (replacements.TryGetValue(secret, out var value))
                censor[value] = "[secret]";

        return new ResolvedProcess(
            ResolveExecutable(spec.Executable),
            spec.Arguments.Select(Replace).ToList(),
            WorkingDirectory(capability, spec.WorkingArea),
            spec.Environment.ToDictionary(p => p.Key, p => Replace(p.Value), StringComparer.Ordinal),
            spec.WaitForExit,
            censor,
            spec.ScrubSensitiveEnvironment);
    }

    // A discovered or explicit runtime is an absolute path the OS launches verbatim; a managed
    // runtime lives inside the world at a realm-relative target, so it is resolved to its concrete
    // path only here, after the proc capability above already authorized exactly this executable.
    // The realm keeps its escape and relative-component refusals, so a target that is neither a
    // clean absolute path nor a confined world address never reaches Process.Start.
    private string ResolveExecutable(string executable) =>
        Path.IsPathRooted(executable) ? executable : realm.Inspect(executable);

    // The working directory is where the child starts, not a file the platform writes. An external
    // ecosystem may own its game folder outside the realm; the step's fs
    // effect has already been checked against the capability, so the realm only has to resolve
    // targets it owns. A realm-relative target keeps the confined path.
    private string WorkingDirectory(ICapability capability, string workingArea) =>
        Path.IsPathRooted(workingArea)
            ? workingArea
            : realm.Locate(capability, workingArea);
}

internal sealed record ResolvedProcess(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment,
    bool WaitForExit,
    IReadOnlyDictionary<string, string> Censor,
    bool ScrubSensitiveEnvironment);

internal sealed class LocalProcess
{
    private const int OutputLimit = 64 * 1024;

    public async Task<ProcessOutcome> StartAsync(
        ResolvedProcess spec, IEnumerable<string> sensitive, CancellationToken ct)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var censor = MergeCensor(spec.Censor, sensitive);
        using var process = new Process
        {
            StartInfo = StartInfo(spec),
        };

        try
        {
            ct.ThrowIfCancellationRequested();
            if (!process.Start())
                return Failed("the operating system declined to start the process", startedAt);

            var processId = process.Id;
            var processStartedAt = TryStartTime(process);
            if (!spec.WaitForExit)
                return new ProcessOutcome(
                    Started: true, Successful: true, ExitCode: null,
                    StandardOutput: null, StandardError: null, Error: null,
                    Duration: Stopwatch.GetElapsedTime(startedAt),
                    ProcessId: processId,
                    ProcessStartedAt: processStartedAt);

            var stdout = ReadRedactedTailAsync(
                process.StandardOutput, new OutputRedactor(censor));
            var stderr = ReadRedactedTailAsync(
                process.StandardError, new OutputRedactor(censor));
            try
            {
                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            var output = await stdout;
            var error = await stderr;
            var cancelled = ct.IsCancellationRequested;
            return new ProcessOutcome(
                Started: true,
                Successful: !cancelled && process.ExitCode == 0,
                ExitCode: process.ExitCode,
                StandardOutput: output,
                StandardError: error,
                Error: cancelled
                    ? "process was cancelled and its process tree was terminated"
                    : process.ExitCode == 0 ? null : $"process exited with code {process.ExitCode}",
                Duration: Stopwatch.GetElapsedTime(startedAt),
                ProcessId: processId,
                ProcessStartedAt: processStartedAt);
        }
        catch (OperationCanceledException)
        {
            return Failed("process start was cancelled", startedAt);
        }
        catch (Exception error) when (
            error is InvalidOperationException or System.ComponentModel.Win32Exception
                or IOException or UnauthorizedAccessException)
        {
            return Failed(OutputRedactor.Redact(error.Message, censor), startedAt);
        }
    }

    private static ProcessStartInfo StartInfo(ResolvedProcess spec)
    {
        var start = new ProcessStartInfo
        {
            FileName = spec.Executable,
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = spec.WaitForExit,
            RedirectStandardError = spec.WaitForExit,
        };
        foreach (var argument in spec.Arguments)
            start.ArgumentList.Add(argument);
        if (spec.ScrubSensitiveEnvironment)
        {
            foreach (var name in start.Environment.Keys.ToArray())
                if (SensitiveEnvironment.IsSensitive(name)
                    && !spec.Environment.ContainsKey(name))
                    start.Environment.Remove(name);
        }
        foreach (var (name, value) in spec.Environment)
            start.Environment[name] = value;
        return start;
    }

    private static IReadOnlyDictionary<string, string> MergeCensor(
        IReadOnlyDictionary<string, string> censor, IEnumerable<string> sensitive)
    {
        var merged = new Dictionary<string, string>(censor, StringComparer.Ordinal);
        foreach (var literal in sensitive)
            if (literal.Length > 0)
                merged[literal] = "[secret]";
        return merged;
    }

    private static async Task<string> ReadRedactedTailAsync(
        StreamReader reader, OutputRedactor redactor)
    {
        // The tail is bounded on the masked text, not the raw text: a short secret that expands to
        // a long replacement must not push the captured stream past its retention bound.
        var tail = new StringBuilder(OutputLimit);
        var buffer = new char[4096];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), CancellationToken.None);
            if (read == 0)
                break;
            AppendTail(tail, redactor.Feed(new string(buffer, 0, read)));
        }
        AppendTail(tail, redactor.Flush());
        return tail.ToString();
    }

    private static void AppendTail(StringBuilder tail, string text)
    {
        if (text.Length == 0)
            return;
        tail.Append(text);
        if (tail.Length > OutputLimit)
            tail.Remove(0, tail.Length - OutputLimit);
    }

    private static DateTimeOffset? TryStartTime(Process process)
    {
        try
        {
            return new DateTimeOffset(process.StartTime.ToUniversalTime());
        }
        catch (Exception exception) when (exception is
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static ProcessOutcome Failed(string error, long startedAt) => new(
        Started: false, Successful: false, ExitCode: null,
        StandardOutput: null, StandardError: null, Error: error,
        Duration: Stopwatch.GetElapsedTime(startedAt));
}
