using FluentAssertions;
using Re.Abi;

namespace Re.Acceptance.Tests.Product;

/// <summary>A GUI host has no terminal, but it still supplies a prompt surface. The product must ask
/// through that surface instead of probing <c>Console.IsInputRedirected</c>.</summary>
public sealed class GuiPromptTests
{
    [Fact]
    public async Task PlayAsksAndHonoursAConfirmationFromASurfacePrompt()
    {
        var prompt = new RecordingPrompt();
        await using var rl = await Launcher.StartAsync(
            Vanilla.Transport(), [Vanilla.Component()], prompt: prompt);

        var play = await rl.RunAsync(
            "minecraft", "play", "--game-version", Vanilla.Version, "--offline-name", "Gui_User");

        play.Exit.Should().Be(1, play.Output + play.Error);
        play.Output.Should().Contain("Downloads were not approved");
        prompt.Confirmations.Should().ContainSingle()
            .Which.Should().Contain("Install Main from")
            .And.Contain("https://piston-meta.mojang.com/");
    }

    private sealed class RecordingPrompt : IPrompt
    {
        public List<string> Confirmations { get; } = [];

        public bool IsInteractive => true;

        public Task<bool> ConfirmAsync(
            string question, bool defaultValue = false, CancellationToken ct = default)
        {
            Confirmations.Add(question);
            return Task.FromResult(false);
        }

        public Task<string?> AskAsync(
            string label, string? defaultValue = null, CancellationToken ct = default) =>
            Task.FromResult(defaultValue);

        public Task<int?> SelectAsync(
            string label, IReadOnlyList<string> options, CancellationToken ct = default) =>
            Task.FromResult<int?>(0);

        public Task ShowAsync(
            string title, IReadOnlyList<string> lines, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
