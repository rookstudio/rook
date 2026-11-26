using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Product;

namespace Re.Acceptance.Tests.Product;

/// <summary>The GUI's machine-readable progress stream: one JSON frame per line on stderr, with
/// terminal frames preserved and identical running frames throttled.</summary>
public sealed class JsonProgressTests
{
    [Fact]
    public void RunningAndTerminalFramesAreJsonLines()
    {
        var writer = new StringWriter();
        var progress = new JsonOperationProgress(writer);
        progress.Report(new OperationProgress(
            "install", OperationStatus.Running, "download", "Downloading",
            0.42, 4, 10, 420, 1000));
        progress.Report(new OperationProgress(
            "install", OperationStatus.Succeeded, "download", "Downloading",
            1, 10, 10, 1000, 1000));

        var lines = writer.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line))
            .ToArray();
        lines.Should().HaveCount(2);
        lines[0].RootElement.GetProperty("type").GetString().Should().Be("progress");
        lines[0].RootElement.GetProperty("stage").GetString().Should().Be("Downloading");
        lines[0].RootElement.GetProperty("fraction").GetDouble().Should().Be(0.42);
        lines[0].RootElement.GetProperty("completedFiles").GetInt64().Should().Be(4);
        lines[1].RootElement.GetProperty("status").GetString().Should().Be("Succeeded");
        lines[1].RootElement.GetProperty("fraction").GetDouble().Should().Be(1);
    }

    [Fact]
    public void IdenticalRunningFramesAreThrottledButStageChangesPass()
    {
        var writer = new StringWriter();
        var progress = new JsonOperationProgress(writer);
        var snapshot = new OperationProgress(
            "install", OperationStatus.Running, "download", "Downloading",
            0.5, 1, 2, 10, 20);
        progress.Report(snapshot);
        progress.Report(snapshot);
        progress.Report(snapshot with { Stage = "Verifying", StageKey = "verify" });

        writer.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Should().HaveCount(2);
    }
}
