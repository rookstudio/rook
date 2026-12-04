using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class DisplayTextTests
{
    [Fact]
    public void ShortensOnlyTheHomePrefix()
    {
        DisplayText.Home("/home/player/Games", "/home/player").Should().Be("~/Games");
        DisplayText.Home("/home/player", "/home/player/").Should().Be("~");
        DisplayText.Home("/home/player2/x", "/home/player").Should().Be("/home/player2/x");
        DisplayText.Home(null, "/home/player").Should().BeNull();
    }

    [Fact]
    public void FormatsPlaytimeWithCallerChosenZero()
    {
        DisplayText.Playtime(0).Should().Be("0m");
        DisplayText.Playtime(0, "never", padMinutes: true).Should().Be("never");
        DisplayText.Playtime(65).Should().Be("1m");
        DisplayText.Playtime(3665).Should().Be("1h 1m");
        DisplayText.PlaytimeOrNever(0).Should().Be("never");
    }
}
