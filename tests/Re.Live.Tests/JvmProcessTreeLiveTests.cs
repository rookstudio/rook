using System.Diagnostics;
using FluentAssertions;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;

namespace Re.Live.Tests;

/// <summary>Opt-in proof that the real Linux process boundary can run a non-headless JVM under Xvfb
/// and cancellation removes the wrapper, X server, JVM and a child created by the JVM.</summary>
public sealed class JvmProcessTreeLiveTests
{
    [Fact]
    [Trait("Category", "Live")]
    [Trait("Dependency", "JVM")]
    public async Task CancellationAfterReadinessTerminatesTheWholeXvfbJvmTree()
    {
        OperatingSystem.IsLinux().Should().BeTrue("this smoke test targets the Linux MVP");
        Environment.Is64BitOperatingSystem.Should().BeTrue("the MVP target is linux-x64");

        var java = Required("java");
        var xvfbRun = Required("xvfb-run");
        Required("Xvfb");
        Required("xauth");

        var root = Path.Combine(Path.GetTempPath(), $"re-live-jvm-{Guid.NewGuid():N}");
        var world = Path.Combine(root, "world");
        var subject = Path.Combine(world, "subject");
        var marker = Path.Combine(subject, "ready.marker");
        Directory.CreateDirectory(subject);
        File.Copy(Fixture("ReadyWindow.java"), Path.Combine(subject, "ReadyWindow.java"));

        using var cancellation = new CancellationTokenSource();
        Task<ProcessOutcome>? run = null;
        var observed = new Dictionary<int, ulong>();
        try
        {
            await using var journal = new SqliteJournal(Path.Combine(root, "journal.db"));
            var realm = new LocalRealm(
                world, Path.Combine(root, "stage"), Path.Combine(root, "store"));
            var broker = new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
            {
                ["proc"] = [xvfbRun],
                ["fs"] = ["subject"],
            });
            var supervisor = new ProcessSupervisor(
                journal, broker, new InMemorySecretVault(), realm);
            var step = Step(xvfbRun);
            run = supervisor.Bind(new OperationId("live:jvm"), step).StartAsync(
                Spec(xvfbRun, java, marker), cancellation.Token);

            await WaitForMarkerAsync(marker, run, TimeSpan.FromSeconds(30));
            var ready = await File.ReadAllTextAsync(marker);
            ready.Should().StartWith("READY ");
            var javaPid = Value(ready, "java");
            var leafPid = Value(ready, "leaf");
            var rootPid = AncestorBelowCurrent(javaPid);
            observed = Descendants(rootPid).ToDictionary(pid => pid, StartTime);
            observed.Should().ContainKey(rootPid);
            observed.Should().ContainKey(javaPid);
            observed.Should().ContainKey(leafPid);
            observed.Keys.Should().Contain(pid =>
                CommandLine(pid).Contains("Xvfb", StringComparison.Ordinal));

            cancellation.Cancel();
            var outcome = await run.WaitAsync(TimeSpan.FromSeconds(15));
            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeFalse();
            outcome.Error.Should().Be("process was cancelled and its process tree was terminated");
            outcome.StandardOutput.Should().Contain("READY");
            await WaitUntilGoneAsync(observed, TimeSpan.FromSeconds(10));
            (await journal.UnclosedAsync(CancellationToken.None)).Should().BeEmpty();
        }
        finally
        {
            cancellation.Cancel();
            if (run is not null)
                try { await run.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (Exception) { }
            KillRemaining(observed);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static StepEnvelope Step(string executable) => new(
        new StepId("process:live-jvm"),
        [new Effect("proc", executable, Write: true), new Effect("fs", "subject", Write: false)],
        Reversibility.Irreversible,
        Interruptible: false,
        new Payload("test/live-jvm@1", default));

    private static ProcessSpec Spec(string xvfbRun, string java, string marker) => new(
        xvfbRun,
        ["-a", "-s", "-screen 0 1024x768x24", java, "ReadyWindow.java", marker],
        "subject",
        new Dictionary<string, string>(),
        new Dictionary<string, string>(),
        new Dictionary<string, Re.Abi.SecretRef>(),
        WaitForExit: true,
        new Dictionary<string, string>(),
        ProcessOwnership.Platform);

    private static string Required(string name) => Find(name)
        ?? throw new InvalidOperationException(
            $"live JVM smoke requires '{name}' on PATH; install Xvfb, xauth and a JDK");

    private static string? Find(string name)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        return null;
    }

    private static string Fixture(string name) => Path.Combine(
        AppContext.BaseDirectory, "Fixtures", name);

    private static async Task WaitForMarkerAsync(
        string marker, Task<ProcessOutcome> run, TimeSpan timeout)
    {
        var deadline = Stopwatch.GetTimestamp()
            + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            if (File.Exists(marker))
                return;
            if (run.IsCompleted)
                throw new InvalidOperationException($"JVM exited before readiness: {await run}");
            await Task.Delay(50);
        }
        throw new TimeoutException("JVM did not publish its readiness marker");
    }

    private static int Value(string marker, string name)
    {
        var prefix = name + "=";
        var token = marker.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Single(part => part.StartsWith(prefix, StringComparison.Ordinal));
        return int.Parse(token[prefix.Length..], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int AncestorBelowCurrent(int pid)
    {
        var current = pid;
        while (Parent(current) is { } parent && parent != Environment.ProcessId)
            current = parent;
        return current;
    }

    private static int? Parent(int pid)
    {
        var status = $"/proc/{pid}/status";
        if (!File.Exists(status))
            return null;
        var line = File.ReadLines(status)
            .Single(value => value.StartsWith("PPid:", StringComparison.Ordinal));
        return int.Parse(line[5..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<int> Descendants(int root)
    {
        var children = Directory.EnumerateDirectories("/proc")
            .Select(Path.GetFileName)
            .Where(value => int.TryParse(value, out _))
            .Select(value => int.Parse(value!, System.Globalization.CultureInfo.InvariantCulture))
            .Select(pid => (Pid: pid, Parent: Parent(pid)))
            .Where(pair => pair.Parent.HasValue)
            .ToLookup(pair => pair.Parent!.Value, pair => pair.Pid);
        var result = new List<int> { root };
        for (var index = 0; index < result.Count; index++)
            result.AddRange(children[result[index]]);
        return result;
    }

    private static ulong StartTime(int pid)
    {
        var stat = File.ReadAllText($"/proc/{pid}/stat");
        var afterName = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        return ulong.Parse(afterName[19], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string CommandLine(int pid)
    {
        try { return File.ReadAllText($"/proc/{pid}/cmdline").Replace('\0', ' '); }
        catch (IOException) { return string.Empty; }
        catch (UnauthorizedAccessException) { return string.Empty; }
    }

    private static async Task WaitUntilGoneAsync(
        IReadOnlyDictionary<int, ulong> observed, TimeSpan timeout)
    {
        var deadline = Stopwatch.GetTimestamp()
            + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            if (observed.All(pair => !SameProcess(pair.Key, pair.Value)))
                return;
            await Task.Delay(50);
        }
        observed.Where(pair => SameProcess(pair.Key, pair.Value)).Select(pair => pair.Key)
            .Should().BeEmpty("the cancelled process tree must leave no matching Linux process");
    }

    private static bool SameProcess(int pid, ulong startTime)
    {
        try { return StartTime(pid) == startTime; }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void KillRemaining(IReadOnlyDictionary<int, ulong> observed)
    {
        foreach (var (pid, startTime) in observed)
            if (SameProcess(pid, startTime))
                try { Process.GetProcessById(pid).Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException
                    or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }
}
