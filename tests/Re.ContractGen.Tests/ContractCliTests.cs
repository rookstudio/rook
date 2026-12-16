using FluentAssertions;

namespace Re.ContractGen.Tests;

public sealed class ContractCliTests
{
    private static string SamplePath => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..", "..",
        "tools", "Re.ContractGen", "samples", "catalog-preview.schema.json"));

    [Fact]
    public void ValidateAndGenerateReportDigestWithExpectedExitCodes()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "re-contractgen-cli-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var validateOutput = new StringWriter();
            var validateError = new StringWriter();
            ContractCli.Run(["validate", SamplePath], validateOutput, validateError).Should().Be(0);
            validateError.ToString().Should().BeEmpty();
            validateOutput.ToString().Should().Contain("schema OK:");

            var outputDirectory = Path.Combine(root, "out");
            var generateOutput = new StringWriter();
            var generateError = new StringWriter();
            ContractCli.Run(
                ["generate", "csharp", SamplePath, outputDirectory],
                generateOutput,
                generateError).Should().Be(0);
            generateError.ToString().Should().BeEmpty();
            generateOutput.ToString().Should().Contain("digest=");
            File.Exists(Path.Combine(outputDirectory, ContractCodeGenerator.TypesFileName))
                .Should().BeTrue();
            File.Exists(Path.Combine(outputDirectory, ContractCodeGenerator.JsonContextFileName))
                .Should().BeTrue();
            File.Exists(Path.Combine(outputDirectory, ContractCodeGenerator.HandlersFileName))
                .Should().BeTrue();

            var usageOutput = new StringWriter();
            var usageError = new StringWriter();
            ContractCli.Run(
                ["generate", "wit", SamplePath, outputDirectory],
                usageOutput,
                usageError).Should().Be(2);
            usageError.ToString().Should().Contain("usage:");

            var missingOutput = new StringWriter();
            var missingError = new StringWriter();
            ContractCli.Run(
                ["validate", Path.Combine(root, "missing.schema.json")],
                missingOutput,
                missingError).Should().Be(1);
            missingError.ToString().Should().Contain("error:");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }
}
