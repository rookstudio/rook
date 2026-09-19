using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application.Execution;

namespace Re.Application.Tests.Execution;

public sealed class OperationOrchestratorTests
{
    [Fact]
    public async Task Existing_delegate_preserves_operation_progress_and_bounded_diagnostics()
    {
        var progress = new CapturingProgress();
        var jobs = new ControllableJobs();
        var orchestrator = new OperationOrchestrator(jobs, diagnosticLimit: 2, progress);
        var plan = new OperationPlan(
            "install-42",
            [
                new OperationStage("resolve", "Resolve", 1, 2, 0),
                new OperationStage("download", "Download", 3, 1, 100),
            ]);

        var result = await orchestrator.RunAsync(
            plan,
            "Install",
            (execution, _) =>
            {
                execution.Report("resolve", completedFiles: 1, currentItem: "manifest.json");
                execution.Report("resolve", completedFiles: 2, currentItem: "version.json");
                execution.Report("download", completedFiles: 1, completedBytes: 40, currentItem: "client.jar");
                execution.AddDiagnostic(Diagnostic("diagnostic.0"));
                execution.AddDiagnostic(Diagnostic("diagnostic.1"));
                execution.AddDiagnostic(Diagnostic("diagnostic.2"));
                return Task.FromResult("installed");
            });

        result.OperationId.Should().Be("install-42");
        result.Status.Should().Be(OperationStatus.Succeeded);
        result.Value.Should().Be("installed");
        result.Diagnostics.Select(item => item.Code)
            .Should().Equal("diagnostic.1", "diagnostic.2");

        progress.Items.Select(item => item.OperationId).Should().OnlyContain(id => id == "install-42");
        progress.Items.Select(item => item.StageKey)
            .Should().Equal("resolve", "resolve", "download", "download");
        progress.Items[2].Should().Match<OperationProgress>(item =>
            item.Stage == "Download" &&
            item.CompletedFiles == 3 &&
            item.TotalFiles == 3 &&
            item.CompletedBytes == 40 &&
            item.TotalBytes == 100 &&
            item.CurrentItem == "client.jar");
        progress.Items.Select(item => item.Fraction).Should().BeInAscendingOrder();
        progress.Items.Last().Should().Match<OperationProgress>(item =>
            item.Status == OperationStatus.Succeeded && item.Fraction == 1);
        jobs.RunCount.Should().Be(1);
    }

    [Fact]
    public async Task Cancellation_stops_new_work_and_cleanup_ignores_cancellation()
    {
        var progress = new CapturingProgress();
        var jobs = new ControllableJobs();
        var orchestrator = new OperationOrchestrator(jobs, progress: progress);
        using var cancellation = new CancellationTokenSource();
        var startedItems = new List<string>();
        CancellationToken cleanupToken = default;
        var cleanupCalled = false;

        var result = await orchestrator.RunAsync(
            Plan("cancel-42"),
            "Install",
            (execution, token) =>
            {
                foreach (var item in new[] { "first", "second", "third" })
                {
                    token.ThrowIfCancellationRequested();
                    startedItems.Add(item);
                    execution.Report("files", startedItems.Count, startedItems.Count * 10, item);
                    if (item == "first")
                        jobs.Cancel();
                }

                return Task.FromResult("unreachable");
            },
            (_, token) =>
            {
                cleanupCalled = true;
                cleanupToken = token;
                return Task.CompletedTask;
            },
            cancellation.Token);

        result.OperationId.Should().Be("cancel-42");
        result.Status.Should().Be(OperationStatus.Canceled);
        result.Value.Should().BeNull();
        startedItems.Should().Equal("first");
        cleanupCalled.Should().BeTrue();
        cleanupToken.Should().Be(CancellationToken.None);
        progress.Items.Last().Should().Match<OperationProgress>(item =>
            item.Status == OperationStatus.Canceled &&
            item.CurrentItem == "first" &&
            item.CompletedFiles == 1 &&
            item.CompletedBytes == 10);
    }

    private static OperationDiagnostic Diagnostic(string code) =>
        new(OperationDiagnosticSeverity.Warning, code, "Bounded diagnostic.");

    private static OperationPlan Plan(string id) =>
        new(id, [new OperationStage("files", "Files", 1, 3, 30)]);

    private sealed class CapturingProgress : IProgress<OperationProgress>
    {
        public List<OperationProgress> Items { get; } = [];

        public void Report(OperationProgress value) => Items.Add(value);
    }

    private sealed class ControllableJobs : IJobs
    {
        private CancellationTokenSource? _active;

        public int RunCount { get; private set; }

        public void Cancel() => _active?.Cancel();

        public async Task<T> RunAsync<T>(
            string title,
            Func<IJobContext, CancellationToken, Task<T>> work,
            CancellationToken ct = default)
        {
            RunCount++;
            using var local = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, local.Token);
            _active = local;
            try
            {
                return await work(new Context(), linked.Token);
            }
            finally
            {
                _active = null;
            }
        }

        private sealed class Context : IJobContext
        {
            public JobId Id { get; } = new("job-42");

            public ILogger Log { get; } = NullLogger.Instance;

            public void Report(JobProgress progress)
            {
            }

            public IJobContext Child(string title, double weight = 1.0) => this;
        }
    }
}
