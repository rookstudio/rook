using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Surface;
using Re.Surface.Commands;
using Spectre.Console;

namespace Re.Surface.Spectre.Tests;

/// <summary>Renderer smoke tests: every surface channel renders without throwing, the typed
/// registry is consulted, and the unspecialized result falls back to the property table.</summary>
public class SpectreRendererTests
{
    private sealed class MarkerRenderer : IRenderer<GameShowOutput>
    {
        public Task RenderAsync(GameShowOutput output, CancellationToken ct)
        {
            Console.WriteLine("MARKER_"+output.Game);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task RegisteredTypedRenderer_IsInvoked()
    {
        var registry = new RendererRegistry();
        var marker = new MarkerRenderer();
        registry.Register<GameShowOutput>(marker);

        var captured = await CaptureAsync(() => new SpectreRenderer(registry)
            .RenderResultAsync(new GameShowOutput("minecraft"), typeof(GameShowOutput), CancellationToken.None));

        captured.Should().Contain("MARKER_minecraft");
    }

    [Fact]
    public async Task UnregisteredResultType_FallsBackToPropertyTable()
    {
        var captured = await CaptureAsync(() => new SpectreRenderer(new RendererRegistry())
            .RenderResultAsync(new GameShowOutput("minecraft"), typeof(GameShowOutput), CancellationToken.None));

        captured.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Help_RendersWithoutThrowing()
    {
        var declarations = new[]
        {
            new CommandDeclaration(
                new CommandId("re.cli/game.show"), "Show", Stability.Stable,
                new[] { new ParamDeclaration("game", ParamKind.Option, WireType.String, false, null, "--game", null, null, null, null, null) }),
        };

        var captured = await CaptureAsync(() => new SpectreRenderer(new RendererRegistry())
            .RenderHelpAsync(declarations, CancellationToken.None));

        captured.Should().Contain("re.cli/game.show");
    }

    [Fact]
    public async Task Error_RendersMessage()
    {
        var captured = await CaptureAsync(() => new SpectreRenderer(new RendererRegistry())
            .RenderErrorAsync(new InvalidOperationException("boom"), CancellationToken.None));

        captured.Should().Contain("boom");
    }

    [Fact]
    public async Task Progress_RendersWithoutThrowing()
    {
        var progress = new JobProgress("fetching", Fraction: 0.5, Done: 1, Total: 2);

        var captured = await CaptureAsync(() => new SpectreRenderer(new RendererRegistry())
            .RenderProgressAsync(progress, CancellationToken.None));

        captured.Should().NotBeNull();
    }

    [Fact]
    public async Task Completions_RenderLineByLine()
    {
        var captured = await CaptureAsync(() => new SpectreRenderer(new RendererRegistry())
            .RenderCompletionsAsync(new[] { "alpha", "beta" }, CancellationToken.None));

        captured.Should().Contain("alpha").And.Contain("beta");
    }

    [Fact]
    public async Task Status_RendersMessage()
    {
        var captured = await CaptureAsync(() => new SpectreRenderer(new RendererRegistry())
            .RenderStatusAsync("working...", CancellationToken.None));

        captured.Should().Contain("working...");
    }

    private static async Task<string> CaptureAsync(Func<Task> render)
    {
        var stdout = Console.Out;
        var outWriter = new StringWriter();
        var prevAnsi = AnsiConsole.Console;
        Console.SetOut(outWriter);
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(outWriter),
        });
        try
        {
            await render();
            return outWriter.ToString();
        }
        finally
        {
            Console.SetOut(stdout);
            AnsiConsole.Console = prevAnsi;
        }
    }
}