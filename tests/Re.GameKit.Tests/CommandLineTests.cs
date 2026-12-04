using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class CommandLineTests
{
    [Fact]
    public void SplitsQuotesAndKeepsWindowsBackslashes()
    {
        CommandLine.Split("--foo \"two words\" 'three words' C:\\Games\\foo.exe")
            .Should().Equal("--foo", "two words", "three words", "C:\\Games\\foo.exe");
    }

    [Fact]
    public void EmptyInputHasNoTokens()
    {
        CommandLine.Split(null).Should().BeEmpty();
        CommandLine.Split("   ").Should().BeEmpty();
    }
}
