using FluentAssertions;
using Re.Application;
using Re.Product;
using Respect.CommandLine;
using Spectre.Console;

namespace Re.Cli.Tests;

public sealed class InlineTerminalTests
{
    [Fact]
    public async Task LongChoiceLabelsReflowWithoutMovingTheInputCursorOrSwallowingLiteralBrackets()
    {
        using var writer = new StringWriter();
        var prompt = new TerminalPrompt(new StringReader("2\n"), writer, TerminalCapabilities.Plain with { Width = 25 });
        (await prompt.SelectAsync("Pick [profile]", ["A long first choice that wraps", "Second choice"])).Should().Be(1);
        var text = writer.ToString().Replace("\r\n", "\n");
        text.Should().Contain("[profile]").And.Contain("1. A long first").And.Contain("2. Second choice").And.EndWith(" ");
        text.Should().NotContain("\u001b").And.NotContain("\r");
        text.Split('\n').Should().OnlyContain(line => line.GetCellWidth() <= 25);
    }

    [Fact]
    public void TransferTotalsSurviveLongStagesAndFileNames()
    {
        using var writer = new StringWriter();
        var view = new ConsoleOperationProgress(writer, null, true, () => 68);
        view.Report(new OperationProgress("op", OperationStatus.Running, null, new string('x', 100),
            .5, 0, 0, 1024, 2048, new string('y', 80)));
        writer.ToString().Should().Contain("50%").And.Contain("1.0 KiB/2.0 KiB");
        writer.ToString().TrimStart('\r').GetCellWidth().Should().BeLessThan(68);
    }

    [Fact]
    public void LiveProgressReservesTheLastCellAndSurvivesAShrinkingTerminal()
    {
        using var writer = new StringWriter();
        var width = 34;
        var view = new ConsoleOperationProgress(writer, null, true, () => width);
        var step = new OperationProgress("op", OperationStatus.Running, null, "Stage 界界界界界界界界界界界界界界界界界界", .5, 4, 8, 0, 0);
        view.Report(step);
        var first = writer.ToString();
        first.Should().StartWith("\r50%  Stage").And.EndWith("…");
        first.TrimStart('\r').GetCellWidth().Should().BeLessThan(width);
        writer.GetStringBuilder().Clear();
        width = 16;
        view.Report(step with { Status = OperationStatus.Succeeded, Stage = "ok\nnow", Fraction = 1 });
        var last = writer.ToString();
        last.Should().Contain("Done").And.NotContain("\nnow");
        last.Trim('\r', '\n').GetCellWidth().Should().BeLessThan(width);
        view.Report(step);
        writer.ToString().Should().Be(last);
    }
}
