using Spectre.Console;

namespace Re.Cli.Tests;

/// <summary>Renders one presenter into plain text for assertions, without touching the ambient
/// terminal.</summary>
internal static class PresenterTestSupport
{
    public static (ICliResult Presented, string Text) Render<T>(
        ICliPresenter presenter,
        T result,
        int width = 200,
        IReadOnlyList<Respect.CommandLine.NextCommand>? nextCommands = null)
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer),
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
        });
        console.Profile.Width = width;
        console.Profile.Capabilities.Unicode = true;
        var presented = presenter.ToResult(result!);
        presenter.Render(
            console,
            result!,
            presented,
            new CliRenderContext(
                "rl-test", "test", null, nextCommands ?? Array.Empty<Respect.CommandLine.NextCommand>()));
        return (presented, writer.ToString());
    }
}
