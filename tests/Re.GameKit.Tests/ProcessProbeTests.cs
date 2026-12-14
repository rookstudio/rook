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

    [Fact]
    public void MatchesAManagedRuntimeByCommandLineArguments()
    {
        var query = new ManagedQuery(
            ("dotnet", 501, ["dotnet", "/opt/tModLoader/tModLoader.dll"]));
        var spec = new ProcessQuerySpec(
            ["tModLoader", "tmodloader"],
            [new ProcessCommandLineMatch(["dotnet.exe"], ["tModLoader.dll"])]);

        ProcessProbe.IsRunning(query, spec).Should().BeTrue();
        var sent = query.Queries.Should().ContainSingle().Subject;
        sent.CommandLines.Should().ContainSingle();
        sent.CommandLines![0].ProcessNames.Should().Contain("dotnet.exe").And.Contain("dotnet");
    }

    [Fact]
    public void DoesNotMatchAnUnrelatedRuntimeProcess()
    {
        var query = new ManagedQuery(
            ("dotnet", 502, ["dotnet", "/opt/tools/Other.dll"]));
        var spec = new ProcessQuerySpec(
            ["tModLoader", "tmodloader"],
            [new ProcessCommandLineMatch(["dotnet"], ["tModLoader.dll"])]);

        ProcessProbe.IsRunning(query, spec).Should().BeFalse();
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

    private sealed class ManagedQuery(
        params (string Name, int Pid, string[] Arguments)[] entries) : IProcessQuery
    {
        public List<ProcessQuerySpec> Queries { get; } = [];

        public ProcessQueryResult Find(string processName) =>
            Find(new ProcessQuerySpec([processName]));

        public ProcessQueryResult Find(ProcessQuerySpec query)
        {
            Queries.Add(query);
            var ids = new SortedSet<int>();
            foreach (var entry in entries)
            {
                if (MatchesName(query.Names, entry.Name))
                    ids.Add(entry.Pid);
                foreach (var clause in query.CommandLines ?? [])
                {
                    if (MatchesName(clause.ProcessNames, entry.Name)
                        && clause.Arguments.All(want =>
                            entry.Arguments.Any(argument => MatchesArgument(argument, want))))
                    {
                        ids.Add(entry.Pid);
                    }
                }
            }
            return ids.Count == 0
                ? new ProcessQueryResult(false, [])
                : new ProcessQueryResult(true, [.. ids]);
        }

        private static bool MatchesName(IReadOnlyList<string>? names, string value) =>
            names is not null
            && names.Any(name => string.Equals(name, value, StringComparison.Ordinal));

        private static bool MatchesArgument(string actual, string expected)
        {
            if (string.Equals(actual, expected, StringComparison.Ordinal))
                return true;
            if (actual.Length <= expected.Length
                || !actual.EndsWith(expected, StringComparison.Ordinal))
            {
                return false;
            }
            var separator = actual[actual.Length - expected.Length - 1];
            return separator is '/' or '\\';
        }
    }
}
