using System.Reflection;
using FluentAssertions;

namespace Re.Module.Sdk.Tests;

/// <summary>Locks the public surfaces that ship inside the SDK package, not just the SDK assembly.
/// A consumer compiles against these contracts, so an accidental rename or removal must be a
/// deliberate baseline change, not a side effect of an internal refactor.</summary>
public sealed class BundledContractApiTests
{
    [Theory]
    [InlineData("Re.Module.Contracts")]
    [InlineData("Re.Product")]
    [InlineData("Re.Application")]
    [InlineData("Re.Accounts")]
    [InlineData("Re.Contracts.Commands")]
    [InlineData("Re.Contracts.Games")]
    [InlineData("Re.Host")]
    [InlineData("Re.Kernel")]
    [InlineData("Re.Kernel.Contracts")]
    [InlineData("Re.Platform.Local")]
    [InlineData("Re.Cli.UiKit")]
    [InlineData("Re.GameKit")]
    public void BundledContractSurfaceMatchesBaseline(string assemblyName)
    {
        var assembly = Surface(assemblyName);
        var actual = PublicApiTests.Describe(assembly);
        var path = PublicApiTests.BaselinePath($"PublicApi.{assemblyName}.txt");
        if (Environment.GetEnvironmentVariable("RL_UPDATE_SDK_API_BASELINE") == "1")
        {
            File.WriteAllText(path, actual);
            return;
        }

        File.Exists(path).Should().BeTrue(
            $"the bundled contract baseline is missing at {path}; regenerate it deliberately");
        var expected = File.ReadAllText(path).TrimEnd();
        actual.TrimEnd().Should().Be(
            expected,
            $"{assemblyName} is bundled in the SDK package; update its baseline deliberately");
    }

    [Fact]
    public void SteamToolkitIsNotBundledInTheSdk()
    {
        var sdk = Assembly.Load(new AssemblyName("Re.Module.Sdk"));
        sdk.GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .Should().NotContain("Re.Steam");
        File.Exists(Path.Combine(AppContext.BaseDirectory, "Re.Steam.dll"))
            .Should().BeFalse("the Steam toolkit ships with modules, not the SDK package");
        var load = () => Assembly.Load(new AssemblyName("Re.Steam"));
        load.Should().Throw<FileNotFoundException>();
    }

    private static Assembly Surface(string assemblyName) =>
        Assembly.Load(new AssemblyName(assemblyName));
}
