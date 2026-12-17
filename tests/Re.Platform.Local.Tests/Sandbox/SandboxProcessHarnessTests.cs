using System.Diagnostics;
using System.Text.Json;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxProcessHarnessTests : IDisposable
{
    private static readonly SandboxHandshake Handshake = new(
        "linux-x64-managed",
        1,
        new string('a', 64),
        "harness-invocation",
        "harness-session");

    private readonly List<SandboxFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    [Fact]
    public async Task RealProcessHarnessCompletesAndSecondProcessReturnsExistingSuccessWithoutDispatch()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var fixture = NewFixture();
        var root = fixture.Root;
        var countPath = Path.Combine(root, "dispatch-count");
        var helper = WriteNormalHelper(fixture, countPath);
        Assert.True(File.Exists(helper));

        var stateRoot = Path.Combine(root, "state");
        var first = await RunProbeAsync(fixture, stateRoot, "step-1");
        Assert.Equal(0, first.ExitCode);
        using (var json = JsonDocument.Parse(first.Stdout))
        {
            Assert.Equal("completed", json.RootElement.GetProperty("outcome").GetString());
            Assert.Equal("Success", json.RootElement.GetProperty("entryState").GetString());
            Assert.True(json.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.Equal("harness-ok", json.RootElement.GetProperty("value").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("dispatched").GetInt32());
        }
        Assert.Equal("x", File.ReadAllText(countPath));

        var second = await RunProbeAsync(fixture, stateRoot, "step-1");
        Assert.Equal(0, second.ExitCode);
        using (var json = JsonDocument.Parse(second.Stdout))
        {
            Assert.Equal("existing-success", json.RootElement.GetProperty("outcome").GetString());
            Assert.Equal("Success", json.RootElement.GetProperty("entryState").GetString());
            Assert.Equal(0, json.RootElement.GetProperty("dispatched").GetInt32());
        }
        Assert.Equal("x", File.ReadAllText(countPath));
    }

    [Fact]
    public async Task KilledRealProcessHarnessLeavesIntentRecoveredAsIndeterminateAndNeverRedispatches()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var fixture = NewFixture();
        var root = fixture.Root;
        var countPath = Path.Combine(root, "dispatch-count");
        var helperPidPath = Path.Combine(root, "helper.pid");
        var childPidPath = Path.Combine(root, "child.pid");
        var readyPath = Path.Combine(root, "ready.bin");
        var frames = await EncodeFramesAsync(SandboxFrames.Ready(Handshake, 1));
        File.WriteAllBytes(readyPath, frames);
        fixture.WriteHelper(
            "while IFS= read -r line; do\n"
            + "  case \"$line\" in cgroup-parent*) break;; esac\n"
            + "done\n"
            + $"printf '%s\\n' $$ > '{Escape(helperPidPath)}'\n"
            + $"printf x >> '{Escape(countPath)}'\n"
            + "sleep 30 &\n"
            + "child=$!\n"
            + $"printf '%s\\n' \"$child\" > '{Escape(childPidPath)}'\n"
            + $"cat '{Escape(readyPath)}'\n"
            + "cat >/dev/null\n"
            + "kill \"$child\" 2>/dev/null || true\n"
            + "wait \"$child\" 2>/dev/null || true\n"
            + "exit 7\n");

        var stateRoot = Path.Combine(root, "state");
        using (var process = StartProbe(fixture, stateRoot, "step-crash"))
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            Assert.True(
                await WaitForFileAsync(helperPidPath, TimeSpan.FromSeconds(10)),
                "helper must start before the harness is killed");
            Assert.True(
                await WaitForFileAsync(childPidPath, TimeSpan.FromSeconds(10)),
                "worker child must start before the harness is killed");
            var helperPid = int.Parse((await File.ReadAllTextAsync(helperPidPath)).Trim());
            var childPid = int.Parse((await File.ReadAllTextAsync(childPidPath)).Trim());
            var ledger = await File.ReadAllTextAsync(Path.Combine(stateRoot, "ledger.json"));
            Assert.Contains("\"state\":\"intent\"", ledger, StringComparison.Ordinal);

            process.Kill(entireProcessTree: false);
            await process.WaitForExitAsync();
            _ = await stdoutTask;
            _ = await stderrTask;

            Assert.True(
                await WaitForProcessExitAsync(helperPid, TimeSpan.FromSeconds(10)),
                $"helper pid {helperPid} must exit when the killed host closes its channel");
            Assert.True(
                await WaitForProcessExitAsync(childPid, TimeSpan.FromSeconds(10)),
                $"worker child pid {childPid} must be cleaned up by the helper");
        }
        Assert.Equal("x", File.ReadAllText(countPath));

        var recovered = await RunProbeAsync(fixture, stateRoot, "step-crash");
        Assert.Equal(1, recovered.ExitCode);
        using (var json = JsonDocument.Parse(recovered.Stdout))
        {
            Assert.Equal("existing-indeterminate", json.RootElement.GetProperty("outcome").GetString());
            Assert.Equal("Indeterminate", json.RootElement.GetProperty("entryState").GetString());
            Assert.Equal(0, json.RootElement.GetProperty("dispatched").GetInt32());
            var recoveredEntries = json.RootElement.GetProperty("recovered");
            Assert.Equal(JsonValueKind.Array, recoveredEntries.ValueKind);
            var entry = Assert.Single(recoveredEntries.EnumerateArray().ToArray());
            Assert.Equal("step-crash", entry.GetProperty("Step").GetString());
            Assert.Equal("Indeterminate", entry.GetProperty("state").GetString());
        }
        Assert.Equal("x", File.ReadAllText(countPath));
    }

    [Fact]
    public async Task ConcurrentRealProcessHarnessesCompleteThroughSharedHelperAndChannels()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var fixture = NewFixture();
        var countPath = Path.Combine(fixture.Root, "dispatch-count");
        WriteNormalHelper(fixture, countPath);

        var tasks = Enumerable.Range(0, 4)
            .Select(index => RunProbeAsync(
                fixture,
                Path.Combine(fixture.Root, $"state-{index}"),
                $"step-{index}"))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, result =>
        {
            Assert.Equal(0, result.ExitCode);
            using var json = JsonDocument.Parse(result.Stdout);
            Assert.Equal("completed", json.RootElement.GetProperty("outcome").GetString());
            Assert.Equal("Success", json.RootElement.GetProperty("entryState").GetString());
        });
        Assert.Equal(4, File.ReadAllText(countPath).Length);
    }

    [Fact]
    public async Task RepeatedKillsConvergeToIndeterminateWithoutOrphansOrReplay()
    {
        if (!OperatingSystem.IsLinux())
            return;
        for (var trial = 0; trial < 3; trial++)
        {
            var fixture = NewFixture();
            var root = fixture.Root;
            var countPath = Path.Combine(root, "dispatch-count");
            var helperPidPath = Path.Combine(root, "helper.pid");
            var childPidPath = Path.Combine(root, "child.pid");
            var readyPath = Path.Combine(root, "ready.bin");
            File.WriteAllBytes(readyPath, await EncodeFramesAsync(SandboxFrames.Ready(Handshake, 1)));
            fixture.WriteHelper(
                "while IFS= read -r line; do\n"
                + "  case \"$line\" in cgroup-parent*) break;; esac\n"
                + "done\n"
                + $"printf '%s\\n' $$ > '{Escape(helperPidPath)}'\n"
                + $"printf x >> '{Escape(countPath)}'\n"
                + "sleep 30 &\n"
                + "child=$!\n"
                + $"printf '%s\\n' \"$child\" > '{Escape(childPidPath)}'\n"
                + $"cat '{Escape(readyPath)}'\n"
                + "cat >/dev/null\n"
                + "kill \"$child\" 2>/dev/null || true\n"
                + "wait \"$child\" 2>/dev/null || true\n"
                + "exit 7\n");
            var stateRoot = Path.Combine(root, "state");
            using (var process = StartProbe(fixture, stateRoot, $"trial-{trial}"))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                Assert.True(await WaitForFileAsync(helperPidPath, TimeSpan.FromSeconds(10)));
                Assert.True(await WaitForFileAsync(childPidPath, TimeSpan.FromSeconds(10)));
                var helperPid = int.Parse((await File.ReadAllTextAsync(helperPidPath)).Trim());
                var childPid = int.Parse((await File.ReadAllTextAsync(childPidPath)).Trim());
                process.Kill(entireProcessTree: false);
                await process.WaitForExitAsync();
                _ = await stdout;
                _ = await stderr;
                Assert.True(await WaitForProcessExitAsync(helperPid, TimeSpan.FromSeconds(10)));
                Assert.True(await WaitForProcessExitAsync(childPid, TimeSpan.FromSeconds(10)));
            }

            var recovered = await RunProbeAsync(fixture, stateRoot, $"trial-{trial}");
            Assert.Equal(1, recovered.ExitCode);
            using var json = JsonDocument.Parse(recovered.Stdout);
            Assert.Equal("existing-indeterminate", json.RootElement.GetProperty("outcome").GetString());
            Assert.Equal(0, json.RootElement.GetProperty("dispatched").GetInt32());
            Assert.Equal("x", File.ReadAllText(countPath));
        }
    }

    private SandboxFixture NewFixture()
    {
        var fixture = new SandboxFixture();
        _fixtures.Add(fixture);
        var worker = Path.Combine(fixture.RuntimeRoot, "Re.Sandbox.Worker");
        File.Copy(fixture.Executable, worker, overwrite: true);
        SandboxFixture.MakeExecutable(worker);
        return fixture;
    }

    private static string WriteNormalHelper(SandboxFixture fixture, string countPath)
    {
        var framesPath = Path.Combine(fixture.Root, "frames.bin");
        var frames = EncodeFramesAsync(
                SandboxFrames.Ready(Handshake, 1),
                SandboxFrames.Result(Handshake.InvocationId, 1, "harness-ok", 2))
            .GetAwaiter()
            .GetResult();
        File.WriteAllBytes(framesPath, frames);
        return fixture.WriteHelper(
            "while IFS= read -r line; do\n"
            + "  case \"$line\" in cgroup-parent*) break;; esac\n"
            + "done\n"
            + $"printf x >> '{Escape(countPath)}'\n"
            + $"cat '{Escape(framesPath)}'\n"
            + "cat >/dev/null\n");
    }

    private static Process StartProbe(SandboxFixture fixture, string stateRoot, string step)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(ProbePath());
        startInfo.ArgumentList.Add("harness");
        startInfo.ArgumentList.Add("--state-root");
        startInfo.ArgumentList.Add(stateRoot);
        startInfo.ArgumentList.Add("--release-root");
        startInfo.ArgumentList.Add(fixture.HelperReleaseRoot);
        startInfo.ArgumentList.Add("--worker-root");
        startInfo.ArgumentList.Add(fixture.RuntimeRoot);
        startInfo.ArgumentList.Add("--step");
        startInfo.ArgumentList.Add(step);
        startInfo.ArgumentList.Add("--fixture-snapshot");
        var process = new Process { StartInfo = startInfo };
        Assert.True(process.Start());
        return process;
    }

    private static async Task<ProbeResult> RunProbeAsync(
        SandboxFixture fixture,
        string stateRoot,
        string step)
    {
        using var process = StartProbe(fixture, stateRoot, step);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new ProbeResult(process.ExitCode, await stdout, await stderr);
    }

    private static async Task<byte[]> EncodeFramesAsync(params SandboxFrame[] frames)
    {
        using var stream = new MemoryStream();
        foreach (var frame in frames)
        {
            var result = await SandboxChannelCodec.WriteFrameAsync(
                stream,
                frame,
                SandboxChannelLimits.Default,
                CancellationToken.None);
            Assert.True(result.Succeeded, result.Error?.Code);
        }
        return stream.ToArray();
    }

    private static string ProbePath()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = here.Name;
        var configuration = here.Parent!.Name;
        var current = here;
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "rook.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        var path = Path.Combine(
            current.FullName,
            "tools",
            "Re.SandboxProbe",
            "bin",
            configuration,
            framework,
            "Re.SandboxProbe.dll");
        Assert.True(File.Exists(path), $"sandbox probe was not built at {path}");
        return path;
    }

    private static string Escape(string path) => path.Replace("'", "'\\''");

    private static async Task<bool> WaitForFileAsync(string path, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                return true;
            await Task.Delay(10);
        }
        return false;
    }

    private static async Task<bool> WaitForProcessExitAsync(int pid, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            var statusPath = $"/proc/{pid}/status";
            if (!File.Exists(statusPath))
                return true;
            try
            {
                var status = await File.ReadAllTextAsync(statusPath);
                var stateLine = status.Split('\n')
                    .FirstOrDefault(line => line.StartsWith("State:", StringComparison.Ordinal));
                if (stateLine is not null && stateLine.Contains('Z'))
                    return true;
            }
            catch (IOException)
            {
                return true;
            }
            await Task.Delay(10);
        }
        return false;
    }

    private sealed record ProbeResult(int ExitCode, string Stdout, string Stderr);
}
