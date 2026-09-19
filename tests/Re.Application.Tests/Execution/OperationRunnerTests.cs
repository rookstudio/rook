using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application.Execution;

namespace Re.Application.Tests.Execution;

public sealed class OperationRunnerTests
{
    [Fact]
    public async Task Success_preserves_operation_id_and_monotonic_progress()
    {
        var progress = new CapturingProgress();
        var runner = new OperationRunner(new InlineJobs(), progress: progress);
        var plan = Plan("stable-operation");

        var result = await runner.RunAsync(
            plan,
            "Install",
            (execution, _) =>
            {
                execution.Report("files", 2, 80, "client.jar");
                execution.Report("files", 1, 30, "library.jar");
                return Task.FromResult(OperationWorkResult<string>.Success("installed"));
            });

        result.OperationId.Should().Be("stable-operation");
        result.Status.Should().Be(OperationStatus.Succeeded);
        result.Value.Should().Be("installed");
        progress.Items.Select(item => item.Fraction).Should().BeInAscendingOrder();
        progress.Items.Last().Fraction.Should().Be(1);
        progress.Items.Should().OnlyContain(item => item.OperationId == "stable-operation");
    }

    [Fact]
    public async Task Cancellation_runs_cleanup_with_none_and_returns_canceled()
    {
        var cleanupToken = new CancellationToken(true);
        var cleanupCalled = false;
        var runner = new OperationRunner(new InlineJobs());
        using var cancellation = new CancellationTokenSource();

        var result = await runner.RunAsync<string>(
            Plan("cancel-op"),
            "Install",
            (_, token) =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException();
            },
            (_, token) =>
            {
                cleanupCalled = true;
                cleanupToken = token;
                return Task.CompletedTask;
            },
            cancellation.Token);

        result.Status.Should().Be(OperationStatus.Canceled);
        cleanupCalled.Should().BeTrue();
        cleanupToken.Should().Be(CancellationToken.None);
    }

    [Fact]
    public async Task Failure_does_not_copy_exception_message()
    {
        const string sentinel = "refresh-token-sentinel";
        var runner = new OperationRunner(new InlineJobs());

        var result = await runner.RunAsync<string>(
            Plan("failed-op"),
            "Install",
            (_, _) => throw new InvalidOperationException(sentinel));

        result.Status.Should().Be(OperationStatus.Failed);
        var json = JsonSerializer.Serialize(result);
        json.Should().NotContain(sentinel);
        result.Diagnostics.Should().ContainSingle().Which.Code.Should().Be("operation.failed");
    }

    [Fact]
    public async Task Diagnostics_are_bounded_to_the_latest_entries()
    {
        var runner = new OperationRunner(new InlineJobs(), diagnosticLimit: 3);

        var result = await runner.RunAsync(
            Plan("diagnostic-op"),
            "Install",
            (execution, _) =>
            {
                for (var i = 0; i < 5; i++)
                {
                    execution.AddDiagnostic(new OperationDiagnostic(
                        OperationDiagnosticSeverity.Warning,
                        $"warning.{i}",
                        "A bounded warning."));
                }
                return Task.FromResult(OperationWorkResult<string>.Failure());
            });

        result.Diagnostics.Select(item => item.Code)
            .Should().Equal("warning.2", "warning.3", "warning.4");
    }

    [Fact]
    public async Task Diagnostics_are_sanitized_and_field_lengths_are_bounded()
    {
        var runner = new OperationRunner(new InlineJobs());

        var result = await runner.RunAsync(
            Plan("sanitized-diagnostic"),
            "Install",
            (execution, _) =>
            {
                execution.AddDiagnostic(new OperationDiagnostic(
                    OperationDiagnosticSeverity.Warning,
                    "code\r\n" + new string('c', 200),
                    "message\0" + new string('m', 600),
                    "item\t" + new string('i', 300)));
                return Task.FromResult(OperationWorkResult<string>.Failure());
            });

        var diagnostic = result.Diagnostics.Should().ContainSingle().Subject;
        diagnostic.Code.Should().HaveLength(128).And.NotContain("\r").And.NotContain("\n");
        diagnostic.Message.Should().HaveLength(512).And.NotContain("\0");
        diagnostic.Item.Should().HaveLength(256).And.NotContain("\t");
    }

    [Fact]
    public async Task Cleanup_failure_requires_explicit_recovery()
    {
        var runner = new OperationRunner(new InlineJobs());

        var result = await runner.RunAsync<string>(
            Plan("recovery-op"),
            "Install",
            (_, _) => throw new IOException("private path"),
            (_, _) => throw new IOException("secret cleanup detail"));

        result.Status.Should().Be(OperationStatus.RecoveryRequired);
        result.Diagnostics.Select(item => item.Code)
            .Should().Contain(["operation.failed", "cleanup.failed"]);
        JsonSerializer.Serialize(result).Should().NotContain("secret cleanup detail");
    }

    private static OperationPlan Plan(string id) =>
        new(id, [new OperationStage("files", "Files", 1, 4, 100)]);

    private sealed class CapturingProgress : IProgress<OperationProgress>
    {
        public List<OperationProgress> Items { get; } = [];

        public void Report(OperationProgress value) => Items.Add(value);
    }

    private sealed class InlineJobs : IJobs
    {
        public Task<T> RunAsync<T>(
            string title,
            Func<IJobContext, CancellationToken, Task<T>> work,
            CancellationToken ct = default) => work(new Context(), ct);

        private sealed class Context : IJobContext
        {
            public JobId Id { get; } = new("job-id");

            public ILogger Log { get; } = NullLogger.Instance;

            public void Report(JobProgress progress)
            {
            }

            public IJobContext Child(string title, double weight = 1.0) => this;
        }
    }
}
