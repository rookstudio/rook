using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class GuardsAndLatencyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task First_page_latency_over_real_socket_is_bounded_and_no_child_process_is_spawned()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        // Warm the connection, generation and caches before measuring.
        (await client.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();
        _ = await client.GetOverviewAsync().WaitAsync(Timeout);

        var childrenBefore = ChildProcessIds();
        const int Samples = 25;
        var durations = new double[Samples];
        for (var index = 0; index < Samples; index++)
        {
            var start = Stopwatch.GetTimestamp();
            var overview = await client.GetOverviewAsync().WaitAsync(Timeout);
            durations[index] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            overview.CatalogGeneration.Should().NotBeNullOrWhiteSpace();
            overview.Games.Should().ContainSingle(
                card => card.GameId == ServerFixtureGame.GameIdValue);
        }
        Array.Sort(durations);
        var p95 = durations[(int)Math.Ceiling(Samples * 0.95) - 1];
        p95.Should().BeLessThanOrEqualTo(50.0,
            "warm typed overview calls over a local socket must stay within the first-page budget");
        var childrenAfter = ChildProcessIds();
        if (!OperatingSystem.IsWindows())
        {
            childrenAfter.Except(childrenBefore).Should().BeEmpty(
                "serving typed daemon requests must never spawn a child process");
        }
    }

    [Fact]
    public void Re_daemon_sources_are_typed_source_generated_and_free_of_cli_or_child_spawn()
    {
        var files = Directory.GetFiles(
                Path.Combine(RepoRoot(), "src", "Re.Daemon"), "*.cs", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        files.Should().NotBeEmpty();
        var literalTokens = new[]
        {
            "Re.Cli",
            "Spectre",
            "Process.Start",
            "ProcessStartInfo",
            "CommandSessionHost",
            "OperationSessionHost",
            "DaemonGateway",
            "LegacyDaemonWireHost",
            "DaemonRequest",
            "CommandEnvelope",
            "JsonSerializerOptions",
            "JsonElement",
            "payloadJson",
            "dataJson",
            "resultJson",
        };
        var wordTokens = new[]
        {
            "DaemonServer",
            "DaemonProtocol",
            "DaemonFrame",
            "Argv",
            "RunCommand",
            "StartCommand",
        };
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var name = Path.GetRelativePath(RepoRoot(), file);
            foreach (var token in literalTokens)
                text.Should().NotContain(token, "{0} must not contain {1}", name, token);
            foreach (var token in wordTokens)
            {
                Regex.IsMatch(text, $@"\b{Regex.Escape(token)}\b").Should().BeFalse(
                    "{0} must not contain the symbol {1}", name, token);
            }
            foreach (Match match in Regex.Matches(
                         text, @"JsonSerializer\.(?:SerializeToUtf8Bytes|Serialize|Deserialize)"))
            {
                var window = text.Substring(
                    match.Index, Math.Min(240, text.Length - match.Index));
                (window.Contains("DaemonProtocolJsonContext", StringComparison.Ordinal)
                    || window.Contains("typeInfo", StringComparison.Ordinal)
                    || window.Contains("typeInfo,", StringComparison.Ordinal))
                    .Should().BeTrue(
                        "{0} must resolve source-generated metadata at {1}", name, match.Value);
            }
        }

        var assembly = typeof(DaemonProcess).Assembly;
        var references = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .ToArray();
        references.Should().NotContain(name =>
            name.StartsWith("Re.Cli", StringComparison.Ordinal)
            || name.StartsWith("Spectre", StringComparison.Ordinal));
        references.Should().Contain("Re.Daemon.Protocol");
        references.Should().Contain("Re.LauncherHost");
        references.Should().Contain("Re.Application");
        references.Should().Contain("Re.Product");

        var capabilities = Enum.GetValues<DaemonCapabilities>()
            .Where(capability => capability != DaemonCapabilities.None)
            .Aggregate(DaemonCapabilities.None, (mask, capability) => mask | capability);
        DaemonProcess.Capabilities.Should().Be(capabilities);
    }

    [Fact]
    public void Project_wiring_and_test_wiring_are_present_without_cli_or_package_dependencies()
    {
        var root = RepoRoot();
        var project = File.ReadAllText(
            Path.Combine(root, "src", "Re.Daemon", "Re.Daemon.csproj"));
        project.Should().Contain("<InternalsVisibleTo Include=\"Re.Daemon.Tests\" />");
        project.Should().Contain("<InternalsVisibleTo Include=\"rl\" />");
        foreach (var reference in new[]
                 {
                     "Re.Daemon.Protocol", "Re.LauncherHost", "Re.Application",
                     "Re.Product", "Re.Kernel",
                 })
        {
            project.Should().Contain($"..\\{reference}\\{reference}.csproj");
        }
        project.Should().NotContain("Re.Cli");
        project.Should().NotContain("PackageReference");

        var testProject = File.ReadAllText(
            Path.Combine(root, "tests", "Re.Daemon.Tests", "Re.Daemon.Tests.csproj"));
        testProject.Should().Contain(
            "..\\..\\src\\Re.Daemon\\Re.Daemon.csproj");

        var solution = File.ReadAllText(Path.Combine(root, "rook.slnx"));
        solution.Should().Contain("src/Re.Daemon/Re.Daemon.csproj");

        var defaults = new DaemonProcessOptions();
        defaults.HandshakeTimeout.Should().Be(DaemonLimits.HandshakeTimeout);
        defaults.WriteTimeout.Should().Be(DaemonLimits.WriteTimeout);
        defaults.MaxConnections.Should().Be(DaemonLimits.MaxConnections);
        defaults.MaxConcurrentCallsPerConnection.Should().Be(
            DaemonLimits.MaxConcurrentCallsPerConnection);
        defaults.MaxStreamsPerConnection.Should().Be(DaemonLimits.MaxStreamsPerConnection);
        defaults.MaxStreamQueueFrames.Should().Be(DaemonLimits.MaxStreamQueueFrames);
        defaults.MaxStreamQueueBytes.Should().Be(DaemonLimits.MaxStreamQueueBytes);
        defaults.MaxConnectionWriteQueueFrames.Should().Be(
            DaemonLimits.MaxConnectionWriteQueueFrames);
        defaults.MaxConnectionWriteQueueBytes.Should().Be(
            DaemonLimits.MaxConnectionWriteQueueBytes);
        defaults.EventHistoryLimit.Should().Be(DaemonLimits.MaxEventHistory);
        defaults.RetainedOperationLimit.Should().Be(DaemonLimits.MaxRetainedOperations);

        var protocol = File.ReadAllText(
            Path.Combine(root, "src", "Re.Daemon.Protocol", "Re.Daemon.Protocol.csproj"));
        var client = File.ReadAllText(
            Path.Combine(root, "src", "Re.Daemon.Client", "Re.Daemon.Client.csproj"));
        protocol.Should().Contain("<IsAotCompatible>true</IsAotCompatible>");
        client.Should().Contain("<IsAotCompatible>true</IsAotCompatible>");
    }

    private static HashSet<int> ChildProcessIds()
    {
        var children = new HashSet<int>();
        if (!OperatingSystem.IsLinux())
            return children;
        try
        {
            var taskRoot = Path.Combine(
                "/proc",
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                "task");
            if (!Directory.Exists(taskRoot))
                return children;
            foreach (var directory in Directory.GetDirectories(taskRoot))
            {
                var file = Path.Combine(directory, "children");
                if (!File.Exists(file))
                    continue;
                foreach (var token in File.ReadAllText(file)
                             .Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid))
                        children.Add(pid);
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
        return children;
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
