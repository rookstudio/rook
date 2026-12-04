using System.Text.Json;
using FluentAssertions;
using Re.Cli;

namespace Re.Cli.Tests;

public sealed class JsonPromptTests
{
    [Fact]
    public async Task ConfirmWritesAFrameAndReadsTheMatchingAnswer()
    {
        var requests = new StringWriter();
        var prompt = new JsonPrompt(
            new StringReader(
                """{"type":"promptAnswer","id":"prompt-1","confirmed":true}"""),
            requests);

        var answer = await prompt.ConfirmAsync("Proceed?", defaultValue: false);

        answer.Should().BeTrue();
        using var frame = JsonDocument.Parse(requests.ToString().Trim());
        frame.RootElement.GetProperty("type").GetString().Should().Be("prompt");
        frame.RootElement.GetProperty("id").GetString().Should().Be("prompt-1");
        frame.RootElement.GetProperty("kind").GetString().Should().Be("confirm");
        frame.RootElement.GetProperty("requiresAnswer").GetBoolean().Should().BeTrue();
        frame.RootElement.GetProperty("defaultConfirmed").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task AskUsesTheDefaultWhenTheAnswerIsEmpty()
    {
        var requests = new StringWriter();
        var prompt = new JsonPrompt(
            new StringReader("""{"type":"promptAnswer","id":"prompt-1","text":""}"""),
            requests);

        var answer = await prompt.AskAsync("Name", defaultValue: "Steve");

        answer.Should().Be("Steve");
        using var frame = JsonDocument.Parse(requests.ToString().Trim());
        frame.RootElement.GetProperty("kind").GetString().Should().Be("ask");
        frame.RootElement.GetProperty("defaultText").GetString().Should().Be("Steve");
    }

    [Fact]
    public async Task SecretNamesTheRequestSoTheSurfaceCanObscureIt()
    {
        var requests = new StringWriter();
        var prompt = new JsonPrompt(
            new StringReader("""{"type":"promptAnswer","id":"prompt-1","text":"s3cret"}"""),
            requests);

        var answer = await prompt.AskSecretAsync("Password");

        answer.Should().Be("s3cret");
        using var frame = JsonDocument.Parse(requests.ToString().Trim());
        frame.RootElement.GetProperty("kind").GetString().Should().Be("secret");
        frame.RootElement.GetProperty("requiresAnswer").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task SelectRequiresAnExplicitInRangeSelection()
    {
        var requests = new StringWriter();
        var prompt = new JsonPrompt(
            new StringReader(
                """{"type":"promptAnswer","id":"prompt-1","hasSelection":true,"selectedIndex":1}"""),
            requests);

        var answer = await prompt.SelectAsync("Loader", ["vanilla", "fabric"]);

        answer.Should().Be(1);
        using var frame = JsonDocument.Parse(requests.ToString().Trim());
        frame.RootElement.GetProperty("kind").GetString().Should().Be("select");
        frame.RootElement.GetProperty("options").EnumerateArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task ShowDoesNotWaitForAnAnswer()
    {
        var requests = new StringWriter();
        var prompt = new JsonPrompt(new StringReader(string.Empty), requests);

        await prompt.ShowAsync("Sign in", ["Open the URL and enter the code."]);

        using var frame = JsonDocument.Parse(requests.ToString().Trim());
        frame.RootElement.GetProperty("kind").GetString().Should().Be("show");
        frame.RootElement.GetProperty("requiresAnswer").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task ClosedChannelFailsInsteadOfChoosingSilently()
    {
        var prompt = new JsonPrompt(new StringReader(string.Empty), new StringWriter());

        var act = () => prompt.ConfirmAsync("Proceed?", defaultValue: true);

        await act.Should().ThrowAsync<IOException>();
    }
}
