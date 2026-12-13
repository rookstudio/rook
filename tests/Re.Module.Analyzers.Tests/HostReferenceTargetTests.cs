using FluentAssertions;

namespace Re.Module.Analyzers.Tests;

/// <summary>ROOK0001 is an MSBuild target, not a Roslyn diagnostic: only MSBuild sees the
/// difference between a direct reference and one a package flows in. These tests evaluate the
/// shipped targets file directly, the same way the package's <c>build/</c> folder imports it.</summary>
public sealed class HostReferenceTargetTests
{
    [Theory]
    [InlineData("<ProjectReference Include=\"../Re.Host/Re.Host.csproj\" />")]
    [InlineData("<PackageReference Include=\"Re.Cli\" Version=\"1.0.0\" />")]
    [InlineData("<Reference Include=\"Re.Kernel\" />")]
    public void DirectForbiddenReferenceFailsTheBuild(string reference)
    {
        var result = Build("<ItemGroup>" + reference + "</ItemGroup>");

        result.ExitCode.Should().NotBe(0, result.Output);
        result.Output.Should().Contain("ROOK0001");
    }

    [Fact]
    public void ContractAndExtensionPackagesPass()
    {
        var result = Build("""
            <ItemGroup>
              <PackageReference Include="Re.Module.Contracts" Version="1.0.0" />
              <PackageReference Include="Re.Module.Sdk" Version="1.0.0" />
              <PackageReference Include="Re.GameKit" Version="1.0.0" />
              <PackageReference Include="Re.Steam" Version="1.0.0" />
              <ProjectReference Include="../Re.Kernel.Contracts/Re.Kernel.Contracts.csproj" />
            </ItemGroup>
            """);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().NotContain("ROOK0001");
    }

    private static (int ExitCode, string Output) Build(string items)
    {
        var root = Path.Combine(
            Path.GetTempPath(), "rook-analyzer-msbuild", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var targets = Path.Combine(
                AnalyzerTestHost.RepoRoot(),
                "src",
                "Re.Module.Analyzers",
                "build",
                "Re.Module.Analyzers.targets");
            File.Exists(targets).Should().BeTrue();
            var project = Path.Combine(root, "probe.proj");
            File.WriteAllText(project, $$"""
                <Project>
                  <Import Project="{{Xml(targets)}}" />
                  {{items}}
                </Project>
                """);
            return AnalyzerTestHost.Run(
                "dotnet",
                $"msbuild \"{project}\" -t:RookCheckForbiddenHostReferences -nologo -v:minimal",
                root);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static string Xml(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);
}
