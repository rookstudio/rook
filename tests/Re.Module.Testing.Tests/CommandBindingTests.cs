using FluentAssertions;
using Re.Abi;
using Re.Application;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Module.Testing.Tests;

public sealed class CommandBindingTests
{
    [Fact]
    public async Task PassthroughReceivesTheTailAfterTheSeparatorAndHiddenStillRoutes()
    {
        await using var host = await ModuleTestHost.StartAsync(new EchoModule());
        host.Commands.Should().ContainSingle(command => command.Id.Value == "test.echo");

        var run = await host.RunAsync("echo", "--", "-a", "--flag", "value");

        run.ExitCode.Should().Be(0, run.StandardError + run.StandardOutput);
        run.StandardOutput.Should().Contain("-a|--flag|value");
    }

    [Fact]
    public async Task GameProgressIsASeparateRecordedSink()
    {
        await using var host = await ModuleTestHost.StartAsync(new EchoModule());
        var options = host.Services.Find<ModuleOptions>()!;

        options.Report(new GameProgress("engine", "Installing engine", 0.5, 1, 2, 10, 20, "file"));

        var sink = options.GameProgress.Should().BeOfType<RecordingGameProgress>().Subject;
        sink.Events.Should().ContainSingle().Which.Should().Be(
            new GameProgress("engine", "Installing engine", 0.5, 1, 2, 10, 20, "file"));
    }

    private sealed class EchoModule : ILauncherModule
    {
        public string Id => "test.echo.module";
        public IReadOnlyList<ModuleCommandGroup> Groups => [new("test", "Test commands")];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("test.echo.plugin"), new EchoPlugin());
    }

    private sealed class EchoPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<EchoCommand, EchoInput, ProductCommandResult>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;
        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Command("test.echo", Summary = "Echo the passthrough tail",
        Visibility = CommandVisibility.Hidden)]
    private sealed class EchoCommand : ICommand<EchoInput, ProductCommandResult>
    {
        public Task<ProductCommandResult> HandleAsync(
            EchoInput input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(new ProductCommandResult(
                true,
                [new ResultField("Tail", string.Join('|', input.Tail))]));
    }

    private sealed record EchoInput(
        [property: Passthrough] string[] Tail);
}

/// <summary>Consent metadata is enforced before the handler runs: an option that declares a
/// dependency cannot reach the command without it.</summary>
public sealed class ConsentBindingTests
{
    [Fact]
    public async Task RequiresIsEnforcedBeforeTheHandlerRuns()
    {
        ConsentCommand.Invoked = false;
        await using var host = await ModuleTestHost.StartAsync(new ConsentModule());

        var refused = await host.RunAsync("consent", "--apply");

        refused.ExitCode.Should().Be(2, refused.StandardOutput + refused.StandardError);
        refused.StandardError.Should().Contain("requires '--yes'");
        ConsentCommand.Invoked.Should().BeFalse();

        var allowed = await host.RunAsync("consent", "--apply", "--yes");

        allowed.ExitCode.Should().Be(0, allowed.StandardOutput + allowed.StandardError);
        ConsentCommand.Invoked.Should().BeTrue();
    }

    private sealed class ConsentModule : ILauncherModule
    {
        public string Id => "test.consent.module";
        public IReadOnlyList<ModuleCommandGroup> Groups => [new("test", "Test commands")];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("test.consent.plugin"), new ConsentPlugin());
    }

    private sealed class ConsentPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.AddCommand<ConsentCommand, ConsentInput, ProductCommandResult>();

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Command("test.consent", Summary = "Exercise consent dependency enforcement")]
    private sealed class ConsentCommand : ICommand<ConsentInput, ProductCommandResult>
    {
        public static bool Invoked { get; set; }

        public Task<ProductCommandResult> HandleAsync(
            ConsentInput input,
            IExecutionContext context,
            CancellationToken ct)
        {
            Invoked = true;
            return Task.FromResult(ProductCommandResult.Success("Applied", "yes"));
        }
    }

    private sealed record ConsentInput(
        [property: Flag("--apply", Effect = ParamEffect.Write, Requires = ["--yes"])] bool Apply,
        [property: Flag("--yes")] bool Yes);
}
