using FluentAssertions;
using Re.Platform;
using Re.Platform.Local;

namespace Re.Platform.Local.Tests;

public sealed class ProcessSessionsTests
{
    [Fact]
    public async Task CapturesOutputAndReportsExitWithoutInheritingACredential()
    {
        var root = Path.Combine(Path.GetTempPath(), "re-process-sessions", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var inheritedName = "RL_TEST_SESSION_TOKEN";
        var previous = Environment.GetEnvironmentVariable(inheritedName);
        Environment.SetEnvironmentVariable(inheritedName, "do-not-leak");
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                "/bin/sh",
                ["-c", $"printf '%s' \"${{{inheritedName}-unset}}\"; printf '\\nhello-from-child\\n'; exit 3"],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)));

            var result = await session.WaitAsync();

            result.Started.Should().BeTrue();
            result.ExitCode.Should().Be(3);
            result.Successful.Should().BeFalse();
            session.HasExited.Should().BeTrue();
            session.OutputPath.Should().NotBeNull();
            var output = await session.ReadOutputAsync();
            output.Should().Contain("unset");
            output.Should().Contain("hello-from-child");
            output.Should().NotContain("do-not-leak");
        }
        finally
        {
            Environment.SetEnvironmentVariable(inheritedName, previous);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ExplicitEnvironmentAndCensorAreApplied()
    {
        var root = Path.Combine(Path.GetTempPath(), "re-process-sessions", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            await using var sessions = new LocalProcessSessions(root);
            var session = await sessions.StartAsync(new ProcessSessionSpec(
                "/bin/sh",
                ["-c", "printf '%s' \"$RL_TEST_PROJECTED\""],
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["RL_TEST_PROJECTED"] = "visible-value",
                })
            {
                Censor = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["visible-value"] = "[redacted]",
                },
            });

            var result = await session.WaitAsync();

            result.Successful.Should().BeTrue();
            (await session.ReadOutputAsync()).Should().Contain("[redacted]");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
