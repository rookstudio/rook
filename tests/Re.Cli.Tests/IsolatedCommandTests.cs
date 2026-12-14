using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Host;
using Respect.CommandLine;

namespace Re.Cli.Tests;

/// <summary>An isolated module keeps its command declaration in the host and runs the handler in
/// a worker. These tests exercise the boundary with a scripted worker so no module assembly or
/// real CLI process is involved.</summary>
public sealed class IsolatedCommandTests
{
    [Fact]
    public async Task Text_output_is_replayed_and_the_worker_exit_code_is_returned()
    {
        if (OperatingSystem.IsWindows())
            return;

        var worker = await WriteWorkerAsync(
            "head -n 1 >/dev/null\nprintf '%s\\n' '{\"protocol\":1,\"type\":\"writeLine\",\"text\":\"worker line\"}' "
            + "'{\"protocol\":1,\"type\":\"result\",\"id\":\"1\",\"exitCode\":7}'\n");
        try
        {
            var harness = await BuildIsolatedAsync(worker);
            var captured = await harness.RunAsync(["echo", "hi"]);

            captured.Exit.Should().Be(7);
            captured.Written.Should().Contain("worker line");
            captured.Error.Should().BeEmpty();
        }
        finally
        {
            TestDirectory.Delete(Path.GetDirectoryName(worker)!);
        }
    }

    [Fact]
    public async Task Json_envelope_data_and_diagnostics_cross_the_boundary()
    {
        if (OperatingSystem.IsWindows())
            return;

        var worker = await WriteWorkerAsync(
            "head -n 1 >/dev/null\nprintf '%s\\n' '{\"protocol\":1,\"type\":\"setData\",\"data\":{\"message\":\"worker\"}}' "
            + "'{\"protocol\":1,\"type\":\"diagnostic\",\"diagnostic\":{\"code\":\"W1\",\"severity\":\"Warning\",\"message\":\"note\"}}' "
            + "'{\"protocol\":1,\"type\":\"result\",\"id\":\"1\",\"exitCode\":0}'\n");
        try
        {
            var harness = await BuildIsolatedAsync(worker);
            var captured = await harness.RunAsync(["--json", "echo", "hi"]);

            captured.Exit.Should().Be(0);
            using var document = JsonDocument.Parse(captured.Written);
            var root = document.RootElement;
            root.GetProperty("data").GetProperty("message").GetString().Should().Be("worker");
            root.GetProperty("diagnostics").EnumerateArray()
                .Should().Contain(diagnostic =>
                    diagnostic.GetProperty("code").GetString() == "W1");
        }
        finally
        {
            TestDirectory.Delete(Path.GetDirectoryName(worker)!);
        }
    }

    [Fact]
    public async Task A_malformed_worker_frame_is_a_visible_failure()
    {
        if (OperatingSystem.IsWindows())
            return;

        var worker = await WriteWorkerAsync("head -n 1 >/dev/null\nprintf 'not json\\n'\n");
        try
        {
            var harness = await BuildIsolatedAsync(worker);
            var captured = await harness.RunAsync(["--json", "echo", "hi"]);

            captured.Exit.Should().Be(1);
            using var document = JsonDocument.Parse(captured.Written);
            document.RootElement.GetProperty("diagnostics").EnumerateArray()
                .Should().Contain(diagnostic =>
                    diagnostic.GetProperty("code").GetString() == DiagnosticCodes.TransportFailed);
        }
        finally
        {
            TestDirectory.Delete(Path.GetDirectoryName(worker)!);
        }
    }

    [Fact]
    public async Task The_worker_side_serves_an_isolated_plugin_command_over_the_protocol()
    {
        var host = SurfaceFixture.NewHost(
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        await host.BuildAsync();
        var worker = ReCliApplication.CreateIsolatedWorker(
            host,
            new HashSet<string>([SurfaceFixture.TestPlugin.Id.Value]),
            new ApplicationOptions
            {
                Name = "rl-test",
                Summary = PlatformStatusCommand.ApplicationSummary,
                Description = PlatformStatusCommand.ApplicationDescription,
                Terminal = TerminalCapabilities.Plain,
            });

        var request =
            "{\"protocol\":1,\"type\":\"invoke\",\"id\":\"1\",\"commandId\":\"test.echo\","
            + "\"commandPath\":[\"echo\"],\"values\":{\"entries\":[{\"name\":\"message\","
            + "\"source\":\"CommandLine\",\"occurrences\":1,\"values\":[{\"kind\":\"string\","
            + "\"text\":\"hi\"}]}]}}";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request + "\n"));
        using var output = new MemoryStream();

        var exit = await worker.RunAsync(input, output, CancellationToken.None);

        exit.Should().Be(0);
        var lines = Encoding.UTF8.GetString(output.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var written = new StringBuilder();
        var resultExit = -1;
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var type = root.GetProperty("type").GetString();
            if (type == "write" || type == "writeLine" || type == "writeError" || type == "writeErrorLine")
                written.Append(root.GetProperty("text").GetString());
            else if (type == "result")
                resultExit = root.GetProperty("exitCode").GetInt32();
        }
        resultExit.Should().Be(0);
        written.ToString().Should().Contain("hi");
    }

    private static async Task<SurfaceFixture.CliHarness> BuildIsolatedAsync(string worker)
    {
        var host = SurfaceFixture.NewHost(
            (SurfaceFixture.TestPlugin.Id, new SurfaceFixture.TestPlugin(), TrustLevel.Trusted));
        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(
            host,
            new ApplicationOptions
            {
                Name = "rl-test",
                Summary = PlatformStatusCommand.ApplicationSummary,
                Description = PlatformStatusCommand.ApplicationDescription,
                StandardOutput = output,
                StandardError = error,
                Terminal = TerminalCapabilities.Plain,
            },
            isolatedPluginIds: new HashSet<string>([SurfaceFixture.TestPlugin.Id.Value]),
            isolatedInvoker: new ProcessInvoker(ReCliApplication.IsolatedWorkerName, new ProcessStartInfo(worker)));

        return new SurfaceFixture.CliHarness(app, host, output, error);
    }

    private static async Task<string> WriteWorkerAsync(string body)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "rl-isolated-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "worker");
        await File.WriteAllTextAsync(path, "#!/bin/sh\n" + body);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }
}
