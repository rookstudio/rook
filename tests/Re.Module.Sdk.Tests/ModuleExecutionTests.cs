using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>Execution mode is manifest metadata: the loader keeps loading and registering the
/// module in-process, but an unknown value must be refused before assembly load and the declared
/// mode must reach <see cref="LoadedModule"/>.</summary>
public sealed class ModuleExecutionTests
{
    [Fact]
    public void UnknownExecutionIsRejectedBeforeAssemblyLoad()
    {
        using var module = new TemporaryModule("\"execution\": \"sandbox\"");

        var loaded = LauncherModuleLoader.Load(module.Root, new ModuleServices());

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("execution 'sandbox'", StringComparison.Ordinal)
            && error.Contains($"'{ModuleExecution.Isolated}'", StringComparison.Ordinal));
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

    [Fact]
    public void IsolatedManifestLoadsAndExposesItsExecutionMode()
    {
        using var module = new TemporaryModule("\"execution\": \"Isolated\"");

        var loaded = LauncherModuleLoader.Load(module.Root, new ModuleServices());

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Execution.Should().Be(ModuleExecution.Isolated);
    }

    [Theory]
    [InlineData(null, ModuleExecution.InProcess)]
    [InlineData("", ModuleExecution.InProcess)]
    [InlineData(" isolated ", ModuleExecution.Isolated)]
    [InlineData("sandbox", "sandbox")]
    public void TokensNormalizeWithoutCoercingUnknownValues(string? value, string expected) =>
        ModuleExecution.Normalize(value).Should().Be(expected);

    [Theory]
    [InlineData(null, true)]
    [InlineData("In-Process", true)]
    [InlineData("ISOLATED", true)]
    [InlineData("sandbox", false)]
    public void SupportedTokensAreKnown(string? value, bool expected) =>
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
                  "schemaVersion": 1,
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
                Directory.Delete(Base, recursive: true);
        }
    }
}
