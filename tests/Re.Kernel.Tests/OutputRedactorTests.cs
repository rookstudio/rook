using System.Text;
using FluentAssertions;
using Xunit;

namespace Re.Kernel.Tests;

public sealed class OutputRedactorTests
{
    [Theory]
    [InlineData("<abcdef>", "<[second]>")]
    [InlineData("abc!abcab", "[first]![first]ab")]
    [InlineData("abcabcdef", "[first][second]")]
    [InlineData("unmatched abcab", "unmatched [first]ab")]
    public void CaptureIsIndependentOfChunkBoundaries(string input, string expected)
    {
        var rules = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["abc"] = "[first]",
            ["cdef"] = "[second]",
            ["[first]"] = "[must-not-replace]",
            [string.Empty] = "[ignored]",
        };
        OutputRedactor.Redact(input, rules).Should().Be(expected);
        for (var split = 0; split <= input.Length; split++)
        {
            var redactor = new OutputRedactor(rules);
            (redactor.Feed(input[..split]) + redactor.Feed(input[split..]) + redactor.Flush())
                .Should().Be(expected, "the stream was split at {0}", split);
        }

        var streamed = new OutputRedactor(rules);
        var output = new StringBuilder();
        foreach (var character in input)
            output.Append(streamed.Feed(character.ToString()));
        output.Append(streamed.Flush());
        output.ToString().Should().Be(expected);
    }

    [Fact]
    public void AnOverlapChainCanCrossArbitrarilyManyChunks()
    {
        var redactor = new OutputRedactor(new Dictionary<string, string> { ["aba"] = "[masked]" });
        redactor.Feed("aba").Should().BeEmpty();
        for (var i = 0; i < 1000; i++)
            redactor.Feed("ba").Should().BeEmpty();
        redactor.Flush().Should().Be("[masked]");
        redactor.Flush().Should().BeEmpty();
    }
}
