using System.Diagnostics;
using FluentAssertions;
using Re.Kernel.Contracts;
using Re.Platform;
using Re.Platform.Local;

namespace Re.Platform.Local.Tests;

public sealed class ProcessSessionsTests
{
    [Fact]
    public async Task CapturesOutputAndReportsExitWithoutInheritingACredential()
    {
        var root = Path.Combine(Path.GetTempPath(), "re-process-sessions", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var inheritedName = "RL_TEST_SESSION_TOKEN";
        var previous = Environment.GetEnvironmentVariable(inheritedName);
        Environment.SetEnvironmentVariable(inheritedName, "do-not-leak");
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                $"env {inheritedName}",
                "out hello-from-child",
                "exit 3");
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                executable,
                [],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)));

            var result = await session.WaitAsync();

            result.Started.Should().BeTrue();
            result.ExitCode.Should().Be(3);
            result.Successful.Should().BeFalse();
            session.HasExited.Should().BeTrue();
            session.OutputPath.Should().NotBeNull();
            var output = await session.ReadOutputAsync();
            output.Should().Contain($"{inheritedName}=");
            output.Should().Contain("hello-from-child");
            output.Should().NotContain("do-not-leak");
        }
        finally
        {
            Environment.SetEnvironmentVariable(inheritedName, previous);
            try { TestDirectory.Delete(root); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ARecordCannotNameALogOrIdOutsideTheLedger()
    {
        var root = NewRoot();
        var victim = Path.Combine(
            Path.GetTempPath(), "re-session-victim-" + Guid.NewGuid().ToString("n"));
        File.WriteAllText(victim, "private");
        try
        {
            var forged = new ProcessSessionRecord(
                LocalProcessSessions.SchemaVersion,
                "../victim",
                Environment.ProcessId,
                DateTimeOffset.UtcNow,
                "sh",
                root,
                victim,
                DateTimeOffset.UtcNow,
                LocalProcessSessions.ExitedState,
                0,
                null,
                Environment.ProcessId,
                null);
            File.WriteAllText(
                Path.Combine(root, "forged.json"),
                System.Text.Json.JsonSerializer.Serialize(
                    forged, new System.Text.Json.JsonSerializerOptions(
                        System.Text.Json.JsonSerializerDefaults.Web)));
            if (!OperatingSystem.IsWindows())
            {
                File.CreateSymbolicLink(
                    Path.Combine(root, "linked.json"),
                    Path.Combine(root, "forged.json"));
            }

            await using var sessions = new LocalProcessSessions(root);

            sessions.Find("forged").Should().BeNull();
            sessions.Find("../victim").Should().BeNull();
            sessions.List().Should().BeEmpty();
            File.ReadAllText(victim).Should().Be("private");
        }
        finally
        {
            File.Delete(victim);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task CensoringSurvivesASecretSplitAcrossPipeReads()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-process-sessions", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var filler = new string('a', 4090);
            var shell = TestProcess.Executable(root, $"out {filler}SECRET-TOKEN");
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                shell,
                [],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal))
            {
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["SECRET-TOKEN"] = "[secret]",
                },
            });

            await session.WaitAsync();
            var output = await session.ReadOutputAsync();

            output.Should().Contain("[secret]");
            output.Should().NotContain("SECRET");
            output.Should().NotContain("-TOKEN");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task OverlappingCensorLiteralsAreMaskedAsOneSpan()
    {
        var root = NewRoot();
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var shell = TestProcess.Executable(root, "out SECRETALPHABETA");
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                shell,
                [],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal))
            {
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["SECRETALPHA"] = "[one]",
                    ["ALPHABETA"] = "[two]",
                },
            });

            await session.WaitAsync();
            var output = await session.ReadOutputAsync();

            output.TrimEnd().Should().Be("[one]");
            await using (var log = new FileStream(
                session.OutputPath!,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(log))
            {
                (await reader.ReadToEndAsync()).TrimEnd().Should().Be("[one]");
            }
            output.Should().NotContain("SECRETALPHA").And.NotContain("ALPHABETA");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ACensorReplacementIsNotRescannedForOtherLiterals()
    {
        var root = NewRoot();
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var shell = TestProcess.Executable(root, "out ALPHA");
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                shell,
                [],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal))
            {
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ALPHA"] = "REPLACED",
                    ["REPLACED"] = "[double]",
                },
            });

            await session.WaitAsync();
            var output = await session.ReadOutputAsync();

            output.TrimEnd().Should().Be("REPLACED");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CapturedOutputIsOwnerOnly()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            Path.GetTempPath(), "re-process-sessions", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                "/bin/sh",
                ["-c", "printf 'session-output'"],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)));

            await session.WaitAsync();

            File.GetUnixFileMode(session.OutputPath!).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                "captured command output can contain user or secret-bearing data");
            File.GetUnixFileMode(Path.Combine(root, session.Id + ".json")).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ExplicitEnvironmentAndCensorAreApplied()
    {
        var root = Path.Combine(Path.GetTempPath(), "re-process-sessions", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                "env RL_TEST_PROJECTED");
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                executable,
                [],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_TEST_PROJECTED"] = "visible-value",
                })
            {
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["visible-value"] = "[redacted]",
                },
            });

            var result = await session.WaitAsync();

            result.Successful.Should().BeTrue();
            (await session.ReadOutputAsync()).Should().Contain("[redacted]");
        }
        finally
        {
            try { TestDirectory.Delete(root); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ADurableRecordIsListedAndStoppedFromASecondInstance()
    {
        var root = NewRoot();
        try
        {
            var owner = new LocalProcessSessions(root, leaveRunningOnDispose: true);
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                "out durable-output",
                "sleep 60000");
            var started = await owner.StartAsync(new ProcessSessionSpec(
                executable,
                [],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)));
            var id = started.Id;
            var pid = started.ProcessId;
            pid.Should().NotBeNull();

            await owner.DisposeAsync();

            await using var second = new LocalProcessSessions(root);
            var found = second.Find(id);
            found.Should().NotBeNull();
            found!.ProcessId.Should().Be(pid);
            found.HasExited.Should().BeFalse(
                "the child outlives the owner because the host leaves running sessions alive");

            var log = await WaitForOutputAsync(found);
            log.Should().Contain("durable-output");

            await found.StopAsync();

            found.HasExited.Should().BeTrue();
            IsAlive(pid!.Value).Should().BeFalse();

            await using var third = new LocalProcessSessions(root);
            third.Find(id)!.HasExited.Should().BeTrue(
                "the stopped state is durable, not a first-instance memory");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task AReusedPidWhoseStartTimeChangedIsNotKilled()
    {
        var root = NewRoot();
        try
        {
            var pid = Environment.ProcessId;
            var logPath = Path.Combine(root, "proc-reused.log");
            await File.WriteAllTextAsync(logPath, "recorded");
            LocalProcessSessions.WriteRecord(root, new ProcessSessionRecord(
                LocalProcessSessions.SchemaVersion,
                "proc-reused",
                pid,
                DateTimeOffset.UtcNow.AddHours(-1),
                "sh",
                root,
                logPath,
                DateTimeOffset.UtcNow.AddHours(-1),
                LocalProcessSessions.RunningState,
                null,
                null,
                Environment.ProcessId,
                null));

            await using var sessions = new LocalProcessSessions(root);
            var session = sessions.Find("proc-reused");
            session.Should().NotBeNull();
            await session!.StopAsync();

            // The test process is the real owner of that pid; a start-time mismatch means the
            // record names a process that no longer exists, never this one.
            IsAlive(pid).Should().BeTrue();
            session.HasExited.Should().BeTrue("the recorded process is gone even though its pid lives");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task AnUnprovableStartTimeIsNotTreatedAsALiveOwnedProcess()
    {
        var root = NewRoot();
        try
        {
            var pid = Environment.ProcessId;
            var logPath = Path.Combine(root, "proc-unknown-start.log");
            await File.WriteAllTextAsync(logPath, "recorded");
            LocalProcessSessions.WriteRecord(root, new ProcessSessionRecord(
                LocalProcessSessions.SchemaVersion,
                "proc-unknown-start",
                pid,
                DateTimeOffset.UtcNow.AddHours(-1),
                "sh",
                root,
                logPath,
                DateTimeOffset.UtcNow.AddHours(-1),
                LocalProcessSessions.RunningState,
                null,
                null,
                Environment.ProcessId,
                null));

            await using var sessions = new LocalProcessSessions(root);
            var session = sessions.Find("proc-unknown-start");
            session.Should().NotBeNull();
            await session!.StopAsync();

            IsAlive(pid).Should().BeTrue("the test process must not be killed");
            session.HasExited.Should().BeTrue(
                "a record without a provable start time cannot own a live pid");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task TheManagedHostExposesTheSameDurableSession()
    {
        var root = NewRoot();
        try
        {
            await using var sessions = new LocalProcessSessions(root, leaveRunningOnDispose: true);
            var host = new ManagedProcessHost(sessions);
            var executable = TestProcess.Executable(
                Path.Combine(root, "fixture"),
                "out managed-output",
                "sleep 60000");
            var status = await host.StartAsync(new ManagedProcessSpec(
                executable,
                [],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)));

            status.SessionId.Should().StartWith("proc-");
            status.ProcessId.Should().NotBeNull();
            status.Running.Should().BeTrue();
            status.StartedAt.Should().BeAfter(DateTimeOffset.UtcNow.AddMinutes(-1));

            var log = await WaitForManagedOutputAsync(host, status.SessionId);
            log.Should().Contain("managed-output");

            await host.StopAsync(status.SessionId);
            host.Find(status.SessionId)!.Running.Should().BeFalse();
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task StandardInputIsDeliveredClosedAndNotPersistedOrRendered()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = NewRoot();
        var secret = "stdin-secret-value-" + Guid.NewGuid().ToString("n");
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var spec = new ProcessSessionSpec(
                "/bin/cat",
                [],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ENV_SECRET"] = "environment-secret-value",
                })
            {
                StandardInput = secret + "\n",
            };
            var session = await sessions.StartAsync(spec);

            var result = await session.WaitAsync();

            result.Started.Should().BeTrue();
            result.Successful.Should().BeTrue();
            (await session.ReadOutputAsync()).Should().Be(secret + "\n");
            var record = await File.ReadAllTextAsync(
                Path.Combine(root, session.Id + ".json"));
            record.Should().NotContain(secret);
            record.Should().NotContain("StandardInput");
            var rendered = spec.ToString();
            rendered.Should().NotContain(secret);
            rendered.Should().NotContain("environment-secret-value");
            rendered.Should().NotContain("StandardInput");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task StandardInputBrokenPipeDoesNotFailASession()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = NewRoot();
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                "/bin/sh",
                ["-c", "exit 0"],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal))
            {
                StandardInput = new string('x', 256 * 1024),
            });

            var result = await session.WaitAsync().WaitAsync(TimeSpan.FromSeconds(8));

            result.Started.Should().BeTrue();
            result.Successful.Should().BeTrue();
            result.ExitCode.Should().Be(0);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task APipeHoldingDescendantDoesNotHangCompletionOrStop()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = NewRoot();
        var pidFile = Path.Combine(root, "descendant.pid");
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                "/bin/sh",
                ["-c", $"sleep 30 & echo $! > '{pidFile}'; exit 0"],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)));

            var result = await session.WaitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));

            result.Started.Should().BeTrue();
            result.ExitCode.Should().Be(0);
            session.HasExited.Should().BeTrue();
            File.Exists(pidFile).Should().BeTrue();
            var childPid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
            try
            {
                using var child = Process.GetProcessById(childPid);
                if (!child.HasExited)
                    child.Kill();
            }
            catch (ArgumentException)
            {
                // The descendant already exited.
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static string NewRoot()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "re-process-sessions",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static async Task<string> WaitForOutputAsync(IProcessSession session)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var output = await session.ReadOutputAsync();
            if (output.Contains("durable-output", StringComparison.Ordinal))
                return output;
            await Task.Delay(50);
        }

        return await session.ReadOutputAsync();
    }

    private static async Task<string> WaitForManagedOutputAsync(
        IManagedProcessHost host, string sessionId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var output = await host.ReadOutputAsync(sessionId);
            if (output.Contains("managed-output", StringComparison.Ordinal))
                return output;
            await Task.Delay(50);
        }

        return await host.ReadOutputAsync(sessionId);
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void TryDelete(string root)
    {
        try
        {
            TestDirectory.Delete(root);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
