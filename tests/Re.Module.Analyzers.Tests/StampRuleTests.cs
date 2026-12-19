using FluentAssertions;

namespace Re.Module.Analyzers.Tests;

/// <summary>ROOK1010: an assembly that defines a module but does not stamp the contract.</summary>
public sealed class StampRuleTests
{
    [Fact]
    public void MissingAssemblyStampIsAnError()
    {
        var diagnostics = AnalyzerTestHost.Analyze(ModuleSource(stamp: null));

        diagnostics.Should().ContainSingle()
            .Which.Id.Should().Be("ROOK1010");
    }

    [Fact]
    public void MatchingAssemblyStampIsAccepted()
    {
        var diagnostics = AnalyzerTestHost.Analyze(
            ModuleSource("ModuleContract.Version"));

        diagnostics.Should().NotContain(diagnostic => diagnostic.Id == "ROOK1010");
    }

    [Fact]
    public void DifferentAssemblyStampIsAnError()
    {
        var diagnostics = AnalyzerTestHost.Analyze(ModuleSource("ModuleContract.Version - 1"));

        diagnostics.Should().ContainSingle()
            .Which.Id.Should().Be("ROOK1010");
    }

    [Fact]
    public void AssemblyWithoutAModuleIsNotObligedToStamp()
    {
        var diagnostics = AnalyzerTestHost.Analyze("""
            namespace Probe;

            internal sealed class PlainService
            {
            }
            """);

        diagnostics.Should().NotContain(diagnostic => diagnostic.Id == "ROOK1010");
    }

    private static string ModuleSource(string? stamp)
    {
        var stampLine = stamp is null
            ? string.Empty
            : $"[assembly: LauncherModuleContract({stamp})]";
        return $$"""
            using Re.Module.Sdk;

            {{stampLine}}

            namespace Probe;

            public sealed class ProbeModule : ILauncherModule
            {
                public string Id => "probe.module";

                public IReadOnlyList<ModuleCommandGroup> Groups =>
                    Array.Empty<ModuleCommandGroup>();

                public void Configure(IModuleConfiguration builder)
                {
                }
            }
            """;
    }
}
