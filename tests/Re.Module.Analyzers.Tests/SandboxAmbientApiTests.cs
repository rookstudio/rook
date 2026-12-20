using FluentAssertions;
using Microsoft.CodeAnalysis;

namespace Re.Module.Analyzers.Tests;

/// <summary>ROOK2001: the opt-in report for ambient OS and network APIs in sandboxed guests.</summary>
public sealed class SandboxAmbientApiTests
{
    private const string FileSource = """
        namespace Probe;

        internal static class Probe
        {
            internal static string Read() => System.IO.File.ReadAllText("probe.txt");
        }
        """;

    [Fact]
    public void AmbientApiIsIgnoredWhenTheGuestOptionIsAbsent()
    {
        var diagnostics = AnalyzerTestHost.Analyze(FileSource);

        diagnostics.Should().NotContain(diagnostic => diagnostic.Id == "ROOK2001");
    }

    [Theory]
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("")]
    [InlineData("yes")]
    public void AmbientApiIsIgnoredWhenTheGuestOptionIsNotEnabled(string value)
    {
        var diagnostics = AnalyzerTestHost.Analyze(
            FileSource,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["build_property.RookSandboxGuest"] = value,
            });

        diagnostics.Should().NotContain(diagnostic => diagnostic.Id == "ROOK2001");
    }

    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData("1")]
    public void FileApiIsReportedWhenTheGuestOptionIsEnabled(string value)
    {
        var diagnostics = AnalyzerTestHost.Analyze(
            FileSource,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["build_property.RookSandboxGuest"] = value,
            });

        var diagnostic = diagnostics.Should().ContainSingle(
                candidate => candidate.Id == "ROOK2001")
            .Which;
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Error);
        diagnostic.GetMessage().Should().Contain("System.IO.File");
    }

    [Theory]
    [InlineData("System.IO.File.ReadAllText(\"probe.txt\")", "System.IO.File")]
    [InlineData("new System.Net.Http.HttpClient()", "System.Net.Http.HttpClient")]
    [InlineData("System.Diagnostics.Process.Start(\"probe\")", "System.Diagnostics.Process")]
    [InlineData("new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)", "System.Net.Sockets.Socket")]
    [InlineData("Microsoft.Win32.Registry.CurrentUser", "Microsoft.Win32.Registry")]
    [InlineData("typeof(System.IO.DirectoryInfo)", "System.IO.DirectoryInfo")]
    public void ReportsAmbientApisForGuestModules(string expression, string typeName)
    {
        var source = $$"""
            namespace Probe;

            internal static class Probe
            {
                internal static object Touch() => {{expression}};
            }
            """;

        var diagnostics = AnalyzerTestHost.Analyze(source, sandboxGuest: true);

        var diagnostic = diagnostics.Should().ContainSingle(
                candidate => candidate.Id == "ROOK2001")
            .Which;
        diagnostic.GetMessage().Should().Contain(typeName);
    }

    [Fact]
    public void CleanGuestModuleIsAccepted()
    {
        var diagnostics = AnalyzerTestHost.Analyze("""
            using Re.Module.Sdk;

            [assembly: LauncherModuleContract(ModuleContract.Version)]

            namespace Probe;

            public sealed class ProbeModule : ILauncherModule
            {
                public string Id => "probe.module";

                public IReadOnlyList<ModuleCommandGroup> Groups =>
                    Array.Empty<ModuleCommandGroup>();

                public void Configure(IModuleConfiguration builder)
                {
                }

                public static string Join(string left, string right) =>
                    System.IO.Path.Combine(left, right);
            }
            """, sandboxGuest: true);

        diagnostics.Should().NotContain(diagnostic => diagnostic.Id == "ROOK2001");
        diagnostics.Should().NotContain(diagnostic => diagnostic.Id == "ROOK1010");
    }
}
