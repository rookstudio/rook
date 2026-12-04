using FluentAssertions;
using Re.Abi;
using Re.Application;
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

        public void Register(IModuleBuilder builder) =>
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
