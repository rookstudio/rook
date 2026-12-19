using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>Contract 5 accepts only in-process execution. The removed isolated worker mode is
/// refused as manifest metadata before any assembly is loaded or probed.</summary>
public sealed class ModuleExecutionTests
{
    [Theory]
    [InlineData("sandbox")]
    [InlineData("isolated")]
    [InlineData("Isolated")]
    public void RemovedOrUnknownExecutionIsRejectedBeforeAssemblyLoad(string execution)
    {
        using var module = new TemporaryModule($"\"execution\": \"{execution}\"");

        var loaded = LauncherModuleLoader.Load(module.Root, new ModuleServices());

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("manifest schema", StringComparison.Ordinal)
            || error.Contains($"execution '{execution}'", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingExecutionDefaultsToInProcess()
    {
        using var module = new TemporaryModule(executionField: null);

        var loaded = LauncherModuleLoader.Load(module.Root, new ModuleServices());

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Execution.Should().Be(ModuleExecution.InProcess);
    }

    [Theory]
    [InlineData(null, ModuleExecution.InProcess)]
    [InlineData("", ModuleExecution.InProcess)]
    [InlineData(" in-process ", ModuleExecution.InProcess)]
    [InlineData("isolated", "isolated")]
    [InlineData("sandbox", "sandbox")]
    public void TokensNormalizeWithoutCoercingUnknownValues(string? value, string expected) =>
        ModuleExecution.Normalize(value).Should().Be(expected);

    [Theory]
    [InlineData(null, true)]
    [InlineData("In-Process", true)]
    [InlineData("ISOLATED", false)]
    [InlineData("isolated", false)]
    [InlineData("sandbox", false)]
    public void OnlyInProcessIsKnown(string? value, bool expected) =>
        ModuleExecution.IsKnown(value).Should().Be(expected);

    private sealed class TemporaryModule : IDisposable
    {
        public TemporaryModule(string? executionField)
        {
            Base = Path.Combine(
                Path.GetTempPath(),
                "re-sdk-execution-tests",
                Guid.NewGuid().ToString("n"));
            Root = Path.Combine(Base, "modules");
            var moduleDirectory = Path.Combine(Root, "external-sample");
            Directory.CreateDirectory(moduleDirectory);

            var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(moduleDirectory, Path.GetFileName(file)));

            var field = executionField is null ? string.Empty : $",\n  {executionField}";
            File.WriteAllText(
                Path.Combine(moduleDirectory, "module.json"),
                $$"""
                {
                  "schemaVersion": 5,
                  "packageFormat": 2,
                  "id": "external-sample",
                  "assembly": "Re.Sample.ExternalModule.dll",
                  "entry": "Re.Sample.ExternalModule.ExternalModule"{{field}}
                }
                """);
        }

        public string Base { get; }

        public string Root { get; }

        public void Dispose()
        {
            if (Directory.Exists(Base))
                TestDirectory.Delete(Base);
        }
    }
}
