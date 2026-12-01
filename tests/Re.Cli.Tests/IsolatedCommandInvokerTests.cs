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
public sealed class IsolatedCommandInvokerTests
{
    [Fact]
    public async Task Text_output_is_replayed_and_the_worker_exit_code_is_returned()
    {
        if (OperatingSystem.IsWindows())
            return;

        var worker = await WriteWorkerAsync("printf 'worker line\\n'\nexit 7\n");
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
            Directory.Delete(Path.GetDirectoryName(worker)!, recursive: true);
        }
    }

    [Fact]
    public async Task Json_envelope_data_and_diagnostics_cross_the_boundary()
    {
        if (OperatingSystem.IsWindows())
            return;

        var worker = await WriteWorkerAsync(
            "printf '%s' '{\"contractVersion\":1,\"status\":\"Success\",\"exitCode\":0,"
            + "\"data\":{\"message\":\"worker\"},\"diagnostics\":[{\"code\":\"W1\","
            + "\"severity\":\"Warning\",\"message\":\"note\"}]}'\n");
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
            Directory.Delete(Path.GetDirectoryName(worker)!, recursive: true);
        }
    }

    [Fact]
    public async Task A_worker_without_a_json_envelope_is_a_visible_failure()
    {
        if (OperatingSystem.IsWindows())
            return;

        var worker = await WriteWorkerAsync("printf 'not json\\n'\n");
        try
        {
            var harness = await BuildIsolatedAsync(worker);
            var captured = await harness.RunAsync(["--json", "echo", "hi"]);

            captured.Exit.Should().Be(1);
            using var document = JsonDocument.Parse(captured.Written);
            document.RootElement.GetProperty("diagnostics").EnumerateArray()
                .Should().Contain(diagnostic =>
                    diagnostic.GetProperty("code").GetString() == IsolatedCommandInvoker.FailureCode);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(worker)!, recursive: true);
        }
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
            isolatedInvoker: new IsolatedCommandInvoker(worker));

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
