using FluentAssertions;
using Re.Abi;

namespace Re.Module.Analyzers.Tests;

/// <summary>ROOK1001 and ROOK1002: the two command errors the host otherwise raises only while
/// registering the module.</summary>
public sealed class CommandRulesTests
{
    [Fact]
    public void RegisteredCommandWithoutTheAttributeIsAnError()
    {
        var diagnostics = AnalyzerTestHost.Analyze("""
            using Re.Abi;
            using Re.Product;

            namespace Probe;

            internal sealed class ProbePlugin : IPlugin
            {
                public void Configure(IPluginBuilder builder) =>
                    builder.AddCommand<MissingCommand, ProbeInput, ProductCommandResult>();

                public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
                    Task.CompletedTask;

                public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
            }

            internal sealed class MissingCommand : ICommand<ProbeInput, ProductCommandResult>
            {
                public Task<ProductCommandResult> HandleAsync(
                    ProbeInput input, IExecutionContext context, CancellationToken ct) =>
                    Task.FromResult(ProductCommandResult.Success("Probe", "ok"));
            }

            internal sealed record ProbeInput;
            """);

        diagnostics.Should().ContainSingle()
            .Which.Id.Should().Be("ROOK1001");
    }

    [Fact]
    public void RegisteredCommandWithTheAttributeIsClean()
    {
        var diagnostics = AnalyzerTestHost.Analyze("""
            using Re.Abi;
            using Re.Product;

            namespace Probe;

            internal sealed class ProbePlugin : IPlugin
            {
                public void Configure(IPluginBuilder builder) =>
                    builder.AddCommand<DeclaredCommand, ProbeInput, ProductCommandResult>();

                public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
                    Task.CompletedTask;

                public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
            }

            [Command("re.product/probe.hello", Summary = "Probe.")]
            internal sealed class DeclaredCommand : ICommand<ProbeInput, ProductCommandResult>
            {
                public Task<ProductCommandResult> HandleAsync(
                    ProbeInput input, IExecutionContext context, CancellationToken ct) =>
                    Task.FromResult(ProductCommandResult.Success("Probe", "ok"));
            }

            internal sealed record ProbeInput;
            """);

        diagnostics.Should().NotContain(diagnostic => diagnostic.Id == "ROOK1001");
    }

    [Theory]
    [InlineData("re.product/rimworld.status")]
    [InlineData("re.product/rimworld")]
    [InlineData("re.cli/game.select")]
    [InlineData("re.product")]
    [InlineData("a")]
    [InlineData("1/b2")]
    [InlineData("a.b-c/d-e.f")]
    [InlineData("0.1")]
    public void AcceptsWellFormedIds(string id)
    {
        AnalyzerTestHost.AnalyzeCommandId(id)
            .Should().NotContain(diagnostic => diagnostic.Id == "ROOK1002");
    }

    [Theory]
    [InlineData("")]
    [InlineData("re.product/Bad")]
    [InlineData("re.product/")]
    [InlineData("/re.product")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("a..b")]
    [InlineData("a.")]
    [InlineData(".a")]
    [InlineData("a/b/c")]
    [InlineData("a b")]
    [InlineData("a_b")]
    [InlineData("a/-b")]
    [InlineData("a/B")]
    public void RejectsMalformedIds(string id)
    {
        AnalyzerTestHost.AnalyzeCommandId(id)
            .Should().ContainSingle()
            .Which.Id.Should().Be("ROOK1002");
    }

    [Theory]
    [InlineData("re.product/rimworld.status")]
    [InlineData("re.product/rimworld")]
    [InlineData("re.cli/game.select")]
    [InlineData("re.product")]
    [InlineData("a")]
    [InlineData("1/b2")]
    [InlineData("a.b-c/d-e.f")]
    [InlineData("0.1")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("re.product/Bad")]
    [InlineData("re.product/")]
    [InlineData("/re.product")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("a..b")]
    [InlineData("a.")]
    [InlineData(".a")]
    [InlineData("a/b/c")]
    [InlineData("a b")]
    [InlineData("a_b")]
    [InlineData("a/-b")]
    [InlineData("a/B")]
    public void GrammarMatchesTheHostRule(string? id)
    {
        var host = CommandIdRules.TryValidate(id, out _);
        CommandIdGrammar.IsValid(id).Should().Be(
            host,
            $"the analyzer copy must accept exactly what CommandIdRules accepts for '{id}'");
    }
}
