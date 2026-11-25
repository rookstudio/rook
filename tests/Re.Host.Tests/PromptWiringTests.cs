using FluentAssertions;
using NSubstitute;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Testing;

namespace Re.Host.Tests;

public class PromptWiringTests
{
    private static readonly PluginId PluginId = new("test.prompt");
    private static readonly CommandId CommandId = new("test.prompt.read");
    private static readonly CommandId CapabilityCommandId = new("test.prompt.capability");

    [Fact]
    public async Task ConfiguredPromptReachesCommandExecutionContext()
    {
        var prompt = Substitute.For<IPrompt>();
        prompt.AskAsync("Name", null, Arg.Any<CancellationToken>()).Returns("Alex");
        var host = CreateHost(prompt);
        host.AddPlugin(PluginId, new PromptPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();

        var result = await host.DispatchAsync<PromptInput, string>(
            PluginId, CommandId, new PromptInput());

        result.Should().Be("Alex");
        await prompt.Received(1).AskAsync("Name", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SurfaceProvidedPromptReportsInteractiveWithoutATerminal()
    {
        var prompt = Substitute.For<IPrompt>();
        prompt.IsInteractive.Returns(true);
        var host = CreateHost(prompt);
        host.AddPlugin(PluginId, new PromptPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();

        var result = await host.DispatchAsync<CapabilityInput, bool>(
            PluginId, CapabilityCommandId, new CapabilityInput());

        result.Should().BeTrue(
            "a GUI prompt is usable even when the process has no interactive console");
    }

    [Fact]
    public async Task OmittedPromptUsesHeadlessUnavailablePrompt()
    {
        var host = CreateHost();
        host.AddPlugin(PluginId, new PromptPlugin(), TrustLevel.Trusted);
        await host.BuildAsync();

        var act = () => host.DispatchAsync<PromptInput, string>(
            PluginId, CommandId, new PromptInput());

        await act.Should().ThrowAsync<NotSupportedException>()
            .Where(exception => exception.Message.Contains("prompt is not available"));

        var capability = await host.DispatchAsync<CapabilityInput, bool>(
            PluginId, CapabilityCommandId, new CapabilityInput());
        capability.Should().BeFalse();
    }

    private static PluginHost CreateHost(IPrompt? prompt = null)
        => new(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault(),
            prompt: prompt);

    private sealed class PromptPlugin : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
        {
            builder.AddCommand<PromptCommand, PromptInput, string>();
            builder.AddCommand<CapabilityCommand, CapabilityInput, bool>();
        }
    }

    [Command("test.prompt.read", Summary = "Read a prompt value")]
    private sealed class PromptCommand : ICommand<PromptInput, string>
    {
        public async Task<string> HandleAsync(
            PromptInput input, IExecutionContext context, CancellationToken ct)
            => await context.Prompt.AskAsync("Name", ct: ct) ?? string.Empty;
    }

    [Command("test.prompt.capability", Summary = "Read prompt availability")]
    private sealed class CapabilityCommand : ICommand<CapabilityInput, bool>
    {
        public Task<bool> HandleAsync(
            CapabilityInput input, IExecutionContext context, CancellationToken ct)
            => Task.FromResult(context.CanPrompt);
    }

    private sealed record PromptInput;

    private sealed record CapabilityInput;
}
