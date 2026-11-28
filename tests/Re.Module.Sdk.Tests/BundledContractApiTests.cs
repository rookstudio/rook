using System.Reflection;
using FluentAssertions;

namespace Re.Module.Sdk.Tests;

/// <summary>Locks the public surfaces that ship inside the SDK package, not just the SDK assembly.
/// A consumer compiles against these contracts, so an accidental rename or removal must be a
/// deliberate baseline change, not a side effect of an internal refactor.</summary>
public sealed class BundledContractApiTests
{
    [Theory]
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

    private static Assembly Surface(string assemblyName) => assemblyName switch
    {
        "Re.Product" => typeof(Re.Product.ProductCommandResult).Assembly,
        "Re.Application" => typeof(Re.Application.OperationProgress).Assembly,
        "Re.Accounts" => typeof(Re.Accounts.Account).Assembly,
        "Re.Contracts.Commands" => typeof(Re.Contracts.Commands.ArgumentAttribute).Assembly,
        "Re.Contracts.Games" => typeof(Re.Contracts.Games.GameDefinition).Assembly,
        "Re.Host" => typeof(Re.Host.PluginHost).Assembly,
        "Re.Kernel" => typeof(Re.Kernel.KernelWorkspace).Assembly,
        "Re.Kernel.Contracts" => typeof(Re.Kernel.Contracts.Effect).Assembly,
        "Re.Platform.Local" => typeof(Re.Platform.Local.ProductPaths).Assembly,
        "Re.Cli.UiKit" => typeof(Re.Cli.UiKit.Theme).Assembly,
        _ => throw new ArgumentOutOfRangeException(nameof(assemblyName), assemblyName, null),
    };
}
