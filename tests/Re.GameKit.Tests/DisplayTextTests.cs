using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class DisplayTextTests
{
    [Fact]
    public void ShortensOnlyTheHomePrefix()
    {
        var home = Path.Combine(Path.GetTempPath(), "player");
        var separator = Path.DirectorySeparatorChar;
        DisplayText.Home(Path.Combine(home, "Games"), home)
            .Should().Be("~" + separator + "Games");
        DisplayText.Home(home, home + separator).Should().Be("~");
        DisplayText.Home(Path.Combine(home + "2", "x"), home)
            .Should().Be(Path.Combine(home + "2", "x"));
        DisplayText.Home(null, home).Should().BeNull();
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
