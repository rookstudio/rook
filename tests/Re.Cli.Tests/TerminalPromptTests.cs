using FluentAssertions;
using Re.Cli;

namespace Re.Cli.Tests;

public class TerminalPromptTests
{
    [Fact]
    public async Task ConfirmWritesQuestionAndRetriesInvalidInput()
    {
        var output = new StringWriter();
        var prompt = new TerminalPrompt(new StringReader("maybe\nyes\n"), output);

        var result = await prompt.ConfirmAsync("Continue?");

        result.Should().BeTrue();
        output.ToString().Should().Contain("Continue? [y/N]")
            .And.Contain("Enter yes or no.");
    }

    [Fact]
    public async Task ConfirmAndAskUseDefaultsForEmptyInput()
    {
        var output = new StringWriter();
        var prompt = new TerminalPrompt(new StringReader("\n\n"), output);

        (await prompt.ConfirmAsync("Continue?", defaultValue: true)).Should().BeTrue();
        (await prompt.AskAsync("Name", "Steve")).Should().Be("Steve");

        output.ToString().Should().Contain("Continue? [Y/n]")
            .And.Contain("Name [Steve]:");
    }

    [Fact]
    public async Task SelectWritesOptionsAndRejectsOutOfRangeIndexes()
    {
        var output = new StringWriter();
        var prompt = new TerminalPrompt(new StringReader("0\n3\n2\n"), output);

        var result = await prompt.SelectAsync("Choose a profile", new[] { "Stable", "Preview" });

        result.Should().Be(1);
        output.ToString().Should().Contain("Choose a profile")
            .And.Contain("1. Stable")
            .And.Contain("2. Preview")
            .And.Contain("Enter to skip");
        output.ToString().Split("Enter a number from 1 to 2.").Length.Should().Be(3);
    }

    [Fact]
    public async Task SelectReturnsNullForEmptyInputOrOptions()
    {
        var withOptions = new TerminalPrompt(new StringReader("\n"), new StringWriter());
        var withoutOptionsOutput = new StringWriter();
        var withoutOptions = new TerminalPrompt(new StringReader(string.Empty), withoutOptionsOutput);

        (await withOptions.SelectAsync("Choose", new[] { "Only" })).Should().BeNull();
        (await withoutOptions.SelectAsync("Nothing available", Array.Empty<string>())).Should().BeNull();
        withoutOptionsOutput.ToString().Should().Contain("Nothing available");
    }

    [Fact]
    public async Task ShowWritesTitleAndEveryLine()
    {
        var output = new StringWriter();
        var prompt = new TerminalPrompt(new StringReader(string.Empty), output);

        await prompt.ShowAsync("Details", new[] { "First", "Second" });

        output.ToString().Should().Be($"Details{Environment.NewLine}First{Environment.NewLine}Second{Environment.NewLine}");
    }

    [Fact]
    public async Task OperationsObservePreCanceledTokensBeforeWriting()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var output = new StringWriter();
        var prompt = new TerminalPrompt(new StringReader("yes\n"), output);

        var act = () => prompt.ConfirmAsync("Continue?", ct: source.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        output.ToString().Should().BeEmpty();
    }
}
