using System.Text.RegularExpressions;
using FluentAssertions;

namespace Re.Daemon.Tests.Protocol;

public sealed class AotGuardTests
{
    private static readonly string[] ForbiddenTokens =
    [
        "JsonElement",
        "JsonSerializerOptions",
        "payloadJson",
        "dataJson",
        "resultJson",
        "payload_json",
        "data_json",
        "Argv",
        "RunCommand",
        "StartCommand",
        "CommandEnvelope",
        "Process.Start",
        "ProcessStartInfo",
        "DaemonRequest",
        "DaemonCommandResult",
        "DaemonCommandProgress",
        "DaemonOpSummary",
        "BoundedLineReader",
        "DaemonGateway",
        "DaemonServer",
        "DaemonClient",
        "OperationSessionHost",
        "OperationEventHub",
        "OperationLedger",
        "CommandSessionHost",
        "DaemonRecovery",
        "DaemonBackground",
        "LegacyDaemonWireHost",
        "IDaemonLauncher",
        "DaemonStartupLock",
    ];

    [Fact]
    public void Protocol_sources_avoid_reflection_json_argv_and_old_daemon_names()
    {
        var sources = ProtocolSources();
        sources.Should().NotBeEmpty();
        foreach (var file in sources)
        {
            var text = File.ReadAllText(file);
            foreach (var token in ForbiddenTokens)
            {
                text.Should().NotContain(token, "{0} must not contain {1}",
                    Path.GetFileName(file), token);
            }
            Regex.IsMatch(text, @"\b(?:argv|RunCommand|StartCommand)\b", RegexOptions.IgnoreCase)
                .Should().BeFalse("{0} must not carry argv command shapes", Path.GetFileName(file));
            Regex.IsMatch(text, @"\bDaemonProtocol\b").Should().BeFalse(
                "{0} must not revive the old DaemonProtocol type", Path.GetFileName(file));
            Regex.IsMatch(text, @"\bDaemonErrorCode\b").Should().BeFalse(
                "{0} must not revive the old DaemonErrorCode type", Path.GetFileName(file));
            Regex.IsMatch(text, @"^\s*(?:public|internal|private|protected)\s+[^\r\n;=]*?\b\w+Json\s*(?:\{|=>|;|,|\))",
                    RegexOptions.Multiline)
                .Should().BeFalse("{0} must not declare a *Json payload property", Path.GetFileName(file));
            Regex.IsMatch(text, @"JsonSerializer\.(?:Serialize|Deserialize)<").Should().BeFalse(
                "{0} must not use generic reflection serializer overloads", Path.GetFileName(file));
            foreach (Match match in Regex.Matches(text, @"JsonSerializer\.\w+"))
            {
                var window = text.Substring(
                    match.Index, Math.Min(300, text.Length - match.Index));
                (window.Contains("typeInfo", StringComparison.Ordinal)
                    || window.Contains("DaemonProtocolJsonContext.Default", StringComparison.Ordinal))
                    .Should().BeTrue(
                        "{0} must pass source-generated metadata at {1}",
                        Path.GetFileName(file),
                        match.Value);
            }
        }
    }

    [Fact]
    public void Protocol_project_is_aot_compatible_and_references_only_product()
    {
        var projectPath = Path.Combine(
            RepoRoot(), "src", "Re.Daemon.Protocol", "Re.Daemon.Protocol.csproj");
        var project = File.ReadAllText(projectPath);
        project.Should().Contain("<IsAotCompatible>true</IsAotCompatible>");
        project.Should().Contain("<InternalsVisibleTo Include=\"Re.Daemon\" />");
        project.Should().Contain("<InternalsVisibleTo Include=\"Re.Daemon.Client\" />");
        project.Should().Contain("<InternalsVisibleTo Include=\"Re.Daemon.Tests\" />");

        var references = project
            .Split('\n')
            .Where(line => line.Contains("ProjectReference", StringComparison.Ordinal))
            .ToArray();
        references.Should().ContainSingle();
        references[0].Should().Contain("Re.Product.csproj");
        foreach (var forbidden in new[]
                 {
                     "Re.Application", "Re.Cli", "Re.Host", "Re.Kernel", "Re.LauncherHost",
                     "Re.Modules", "Re.Accounts", "Re.Module.Contracts", "Re.Abi",
                     "Re.Contracts", "Re.Vocab", "Re.Daemon.Client", "Re.Daemon.csproj",
                 })
        {
            references.Should().NotContain(
                line => line.Contains(forbidden, StringComparison.Ordinal), forbidden);
        }
        project.Should().NotContain("PackageReference");
    }

    [Fact]
    public void Protocol_sources_use_the_source_generated_context_only()
    {
        var context = File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "Re.Daemon.Protocol", "DaemonProtocolJsonContext.cs"));
        context.Should().Contain("public sealed partial class DaemonProtocolJsonContext");
        context.Should().Contain("PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase");
        context.Should().Contain("DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull");
        context.Should().Contain("JsonSerializable(typeof(DaemonCall))");
        context.Should().Contain("JsonSerializable(typeof(OperationResultValue))");
        context.Should().Contain("JsonSerializable(typeof(DaemonEndpointRecord))");
        context.Should().Contain("JsonSerializable(typeof(DaemonPidRecord))");
    }

    private static string[] ProtocolSources() =>
        Directory.GetFiles(
                Path.Combine(RepoRoot(), "src", "Re.Daemon.Protocol"),
                "*.cs",
                SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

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
