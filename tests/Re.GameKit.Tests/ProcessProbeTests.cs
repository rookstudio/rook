using FluentAssertions;
using Re.Platform;

namespace Re.GameKit.Tests;

public sealed class ProcessProbeTests
{
    [Fact]
    public void FindsAnyNameAndStripsExeAsAFallback()
    {
        var query = new Query("Game");
        ProcessProbe.IsRunning(query, ["Game.exe", "other"]).Should().BeTrue();
        query.Names.Should().Contain("Game.exe").And.Contain("Game");
    }

    [Fact]
    public void FindsAWindowsNameWithItsExeSuffix()
    {
        var query = new Query("REPO.exe");
        ProcessProbe.IsRunning(query, ["REPO.exe"]).Should().BeTrue();
        query.Names.Should().Contain("REPO.exe");
    }

    [Fact]
    public void ReturnsFalseWhenNoNameMatches()
    {
        ProcessProbe.IsRunning(new Query(null), ["game"]).Should().BeFalse();
    }

    private sealed class Query(string? running) : IProcessQuery
    {
        public List<string> Names { get; } = [];

        public ProcessQueryResult Find(string processName)
        {
            Names.Add(processName);
            return string.Equals(processName, running, StringComparison.Ordinal)
                ? new ProcessQueryResult(true, [42])
                : new ProcessQueryResult(false, []);
        }
    }
}
