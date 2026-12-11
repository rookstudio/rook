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

    /// <summary>Creates process supervision over every realm the session opened. The default realm
    /// serves steps without a root; a step naming another root is resolved only through this map,
    /// so a process cannot borrow the default world's paths when it declared an external one.</summary>
    internal ProcessSupervisor(
        IJournal journal,
        ICapabilityBroker broker,
        ISecretVault secrets,
        LocalRealm defaultRealm,
        IReadOnlyDictionary<string, LocalRealm> realms,
        IManagedProcessHost? managedHost = null)
        : this(
            journal, broker,
            new LocalProcessExecutor(secrets, defaultRealm, realms),
            managedHost)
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
                ? await _executor.StartManagedAsync(
                    spec, capability, _managedHost, step.Root, ct)
                : await _executor.StartAsync(spec, capability, step.Root, ct);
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

        if (spec.Areas.Keys.Any(string.IsNullOrEmpty) || spec.Secrets.Keys.Any(string.IsNullOrEmpty)
            || spec.Areas.Keys.Intersect(spec.Secrets.Keys, StringComparer.Ordinal).Any())
            throw new CapabilityRefusedException(new Diagnostic(
                "process.placeholders", null, null,
                "process area and secret placeholders must be nonempty and distinct"));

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

    /// <summary>Starts one process in the realm the step names. The default forwards to the
    /// root-agnostic overload so an executor that has only one realm keeps working.</summary>
    Task<ProcessOutcome> StartAsync(
        ProcessSpec spec, ICapability capability, string? root, CancellationToken ct) =>
        StartAsync(spec, capability, ct);

    /// <summary>Starts a detached request through the durable managed-session host. The default
    /// refuses so a test executor can prove it was never asked to reach the host.</summary>
    Task<ProcessOutcome> StartManagedAsync(
        ProcessSpec spec,
        ICapability capability,
        IManagedProcessHost host,
        CancellationToken ct) =>
        Task.FromException<ProcessOutcome>(new NotSupportedException(
            "this executor cannot start a managed detached process"));

    /// <summary>Managed variant that routes to the step's declared realm; see the root-agnostic
    /// overload.</summary>
    Task<ProcessOutcome> StartManagedAsync(
        ProcessSpec spec,
        ICapability capability,
        IManagedProcessHost host,
        string? root,
        CancellationToken ct) =>
        StartManagedAsync(spec, capability, host, ct);
}

internal sealed class LocalProcessExecutor : IProcessExecutor
{
    private const string ProcessKind = "proc";
    private readonly ISecretVault _secrets;
    private readonly LocalRealm _defaultRealm;
    private readonly IReadOnlyDictionary<string, LocalRealm> _realms;
    private readonly LocalProcess _process = new();

    public LocalProcessExecutor(
        ISecretVault secrets,
        LocalRealm realm,
        IReadOnlyDictionary<string, LocalRealm>? realms = null)
    {
        _secrets = secrets;
        _defaultRealm = realm;
        _realms = realms ?? new Dictionary<string, LocalRealm>(StringComparer.Ordinal);
    }

    public Task<ProcessOutcome> StartAsync(
        ProcessSpec spec, ICapability capability, CancellationToken ct) =>
        StartAsync(spec, capability, root: null, ct);

    public Task<ProcessOutcome> StartAsync(
        ProcessSpec spec, ICapability capability, string? root, CancellationToken ct)
    {
        var realm = RealmFor(root);
        var replacements = ResolveAreas(spec, capability, realm);
        return WithSecretsAsync(
            spec,
            capability,
            realm,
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
        CancellationToken ct) =>
        StartManagedAsync(spec, capability, host, root: null, ct);

    public Task<ProcessOutcome> StartManagedAsync(
        ProcessSpec spec,
        ICapability capability,
        IManagedProcessHost host,
        string? root,
        CancellationToken ct)
    {
        var realm = RealmFor(root);
        var replacements = ResolveAreas(spec, capability, realm);
        return WithSecretsAsync(
            spec,
            capability,
            realm,
            replacements,
            spec.Secrets.ToList(),
            index: 0,
            (resolved, _) => RunManagedAsync(resolved, host, ct),
            ct);
    }

    private LocalRealm RealmFor(string? root)
    {
        if (string.IsNullOrEmpty(root)
            || string.Equals(root, KernelRealmRoot.DefaultId, StringComparison.Ordinal))
            return _defaultRealm;
        if (_realms.TryGetValue(root, out var realm))
            return realm;
        throw new CapabilityRefusedException(new Diagnostic(
            "realm.unknown-root", null, null,
            $"process step names realm root '{root}', which this session never opened"));
    }

    private static Dictionary<string, string> ResolveAreas(
        ProcessSpec spec, ICapability capability, LocalRealm realm)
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
        LocalRealm realm,
        Dictionary<string, string> replacements,
        IReadOnlyList<KeyValuePair<string, SecretRef>> secretEntries,
        int index,
        Func<ResolvedProcess, IEnumerable<string>, Task<ProcessOutcome>> start,
        CancellationToken ct)
    {
        if (index == secretEntries.Count)
            return start(
                Resolve(spec, capability, realm, replacements),
                secretEntries.Select(entry => replacements[entry.Key]));

        var (placeholder, reference) = secretEntries[index];
        return _secrets.UseAsync(
            reference,
            value =>
            {
                replacements[placeholder] = value;
                return WithSecretsAsync(
                    spec, capability, realm, replacements, secretEntries, index + 1, start, ct);
            },
            ct);
    }

    private static ResolvedProcess Resolve(
        ProcessSpec spec,
        ICapability capability,
        LocalRealm realm,
        IReadOnlyDictionary<string, string> replacements)
    {
        // Match the longest placeholder at each position in the original template. An inserted
        // path or plaintext is never scanned, even if it contains another placeholder.
        var ordered = replacements.OrderByDescending(pair => pair.Key.Length).ToArray();
        string Replace(string template)
        {
            if (ordered.Length == 0)
                return template;

            var result = new StringBuilder(template.Length);
            for (var offset = 0; offset < template.Length;)
            {
                var found = false;
                foreach (var (placeholder, replacement) in ordered)
                {
                    if (placeholder.Length == 0 || !template.AsSpan(offset).StartsWith(placeholder, StringComparison.Ordinal))
                        continue;

                    result.Append(replacement);
                    offset += placeholder.Length;
                    found = true;
                    break;
                }

                if (!found)
                    result.Append(template[offset++]);
            }
            return result.ToString();
        }

        var censor = new Dictionary<string, string>(spec.Censor, StringComparer.Ordinal);
        foreach (var secret in spec.Secrets.Keys)
            if (replacements.TryGetValue(secret, out var value))
                censor[value] = "[secret]";

        return new ResolvedProcess(
            ResolveExecutable(realm, spec.Executable),
            spec.Arguments.Select(Replace).ToList(),
            WorkingDirectory(realm, capability, spec.WorkingArea),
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
    private static string ResolveExecutable(LocalRealm realm, string executable) =>
        Path.IsPathRooted(executable) ? executable : realm.Inspect(executable);

    // The working directory is where the child starts, not a file the platform writes. An external
    // ecosystem may own its game folder outside the realm; the step's fs
    // effect has already been checked against the capability, so the realm only has to resolve
    // targets it owns. A realm-relative target keeps the confined path.
    private static string WorkingDirectory(
        LocalRealm realm, ICapability capability, string workingArea) =>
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
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(2);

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

            // The direct child can exit while a descendant it spawned still holds the inherited
            // stdout/stderr pipes. Waiting for EOF would then hang the operation forever; bound
            // the drain and keep only a tail that actually completed.
            try
            {
                await Task.WhenAll(stdout, stderr).WaitAsync(DrainGrace);
            }
            catch (TimeoutException)
            {
                Observe(stdout);
                Observe(stderr);
            }
            var output = stdout.IsCompletedSuccessfully ? await stdout : string.Empty;
            var error = stderr.IsCompletedSuccessfully ? await stderr : string.Empty;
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

    private static void Observe(Task task) =>
        _ = task.ContinueWith(
            completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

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
