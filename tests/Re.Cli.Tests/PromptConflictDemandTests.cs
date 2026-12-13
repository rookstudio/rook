using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Host;

namespace Re.Cli.Tests;

public sealed class PromptConflictDemandTests
{
    private static readonly ExtensionPointId Point = new("test/conflict");
    private static readonly PluginId Alpha = new("test.alpha");
    private static readonly PluginId Beta = new("test.beta");

    [Fact]
    public async Task InteractiveChoiceReturnsTheSelectedPlugin()
    {
        var prompt = new RecordingPrompt(interactive: true, choice: 1);
        var demand = new PromptConflictDemand(prompt);

        var chosen = await demand.ChooseAsync(
            Point,
            [
                new ConflictCandidate(Alpha, "first"),
                new ConflictCandidate(Beta, "second"),
            ],
            CancellationToken.None);

        chosen.Should().Be(Beta);
        prompt.Options.Should().Equal("test.alpha — first", "test.beta — second");
        prompt.Label.Should().Contain(Point.Value);
    }

    [Fact]
    public async Task NonInteractiveRunDoesNotAskAndYieldsNoCandidate()
    {
        var prompt = new RecordingPrompt(interactive: false, choice: 0);
        var demand = new PromptConflictDemand(prompt);

        var chosen = await demand.ChooseAsync(
            Point,
            [new ConflictCandidate(Alpha, null)],
            CancellationToken.None);

        chosen.Should().BeNull();
        prompt.Options.Should().BeEmpty("a headless run must not block on a question");
    }

    [Fact]
    public async Task OutOfRangeAnswerYieldsNoCandidate()
    {
        var demand = new PromptConflictDemand(
            new RecordingPrompt(interactive: true, choice: 9));

        var chosen = await demand.ChooseAsync(
            Point,
            [new ConflictCandidate(Alpha, null)],
            CancellationToken.None);

        chosen.Should().BeNull();
    }

    private sealed class RecordingPrompt(bool interactive, int? choice) : IPrompt
    {
        public string? Label { get; private set; }
        public IReadOnlyList<string> Options { get; private set; } = [];

        public bool IsInteractive => interactive;

        public Task<bool> ConfirmAsync(
            string question, bool defaultValue = false, CancellationToken ct = default) =>
            Task.FromResult(defaultValue);

        public Task<string?> AskAsync(
            string label, string? defaultValue = null, CancellationToken ct = default) =>
            Task.FromResult(defaultValue);

        public Task<string?> AskSecretAsync(
            string label, string? defaultValue = null, CancellationToken ct = default) =>
            Task.FromResult(defaultValue);

        public Task<int?> SelectAsync(
            string label, IReadOnlyList<string> options, CancellationToken ct = default)
        {
            Label = label;
            Options = options;
            return Task.FromResult(choice);
        }

        public Task ShowAsync(
            string title, IReadOnlyList<string> lines, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
