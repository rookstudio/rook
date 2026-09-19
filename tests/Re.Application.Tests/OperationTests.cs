using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;

namespace Re.Application.Tests;

public sealed class OperationTests
{
    [Fact]
    public void Plan_computes_deterministic_totals_and_copies_input()
    {
        var stages = new List<OperationStage>
        {
            new("resolve", "Resolve", 1, 2, 100),
            new("install", "Install", 3, 5, 900),
        };

        var plan = new OperationPlan("op-1", stages);
        stages.Clear();

        plan.Stages.Select(stage => stage.Key).Should().Equal("resolve", "install");
        plan.TotalFiles.Should().Be(7);
        plan.TotalBytes.Should().Be(1_000);
    }

    [Fact]
    public void Reporter_keeps_stage_and_overall_progress_monotonic()
    {
        var job = new RecordingJobContext();
        var reporter = new OperationProgressReporter(
            new OperationPlan("op-2", [new("download", "Download", 1, 4, 100)]),
            job);

        var first = reporter.Report("download", 2, 75, "client.jar");
        var second = reporter.Report("download", 1, 40, "library.jar");

        first.Fraction.Should().Be(0.75);
        second.Fraction.Should().Be(0.75);
        second.CompletedFiles.Should().Be(2);
        second.CompletedBytes.Should().Be(75);
        job.Reports.Select(report => report.Fraction).Should().OnlyContain(value => value >= 0);
    }

    [Fact]
    public void Reporter_weights_stage_progress_and_reports_job_children()
    {
        var job = new RecordingJobContext();
        var plan = new OperationPlan(
            "op-3",
            [new("meta", "Metadata", 1, 1, 0), new("files", "Files", 3, 0, 300)]);
        var reporter = new OperationProgressReporter(plan, job);

        reporter.Report("meta", completedFiles: 1);
        var progress = reporter.Report("files", completedBytes: 150);

        progress.Fraction.Should().Be(0.625);
        progress.CompletedFiles.Should().Be(1);
        progress.CompletedBytes.Should().Be(150);
        job.Children.Select(child => child.Weight).Should().Equal(1, 3);
        job.Children.Select(child => child.Context.Reports.Last().Total).Should().Equal(1, 300);
    }

    [Fact]
    public void Reporter_represents_cancellation_as_data()
    {
        var reporter = new OperationProgressReporter(
            new OperationPlan("op-4", [new("apply", "Apply", 1, 10, 0)]),
            new RecordingJobContext());

        var progress = reporter.Report("apply", completedFiles: 3, status: OperationStatus.Canceled);
        var result = OperationResult<string>.Canceled("op-4");

        progress.Status.Should().Be(OperationStatus.Canceled);
        progress.Fraction.Should().Be(0.3);
        result.Status.Should().Be(OperationStatus.Canceled);
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Results_distinguish_success_failure_and_recovery()
    {
        var diagnostic = new OperationDiagnostic(
            OperationDiagnosticSeverity.Error,
            "artifact.missing",
            "A required artifact is unavailable.",
            Recoverable: true);

        var success = OperationResult<string>.Success("op-5", "installed");
        var failure = OperationResult<string>.Failure("op-6", [diagnostic]);
        var recovery = OperationResult<string>.Failure("op-7", [diagnostic], recoveryRequired: true);

        success.IsSuccess.Should().BeTrue();
        success.Value.Should().Be("installed");
        failure.Status.Should().Be(OperationStatus.Failed);
        failure.Diagnostics.Should().ContainSingle().Which.Should().Be(diagnostic);
        recovery.Status.Should().Be(OperationStatus.RecoveryRequired);
    }

    private sealed class RecordingJobContext : IJobContext
    {
        public JobId Id { get; } = new("test-job");
        public ILogger Log { get; } = NullLogger.Instance;
        public List<JobProgress> Reports { get; } = [];
        public List<ChildEntry> Children { get; } = [];

        public void Report(JobProgress progress) => Reports.Add(progress);

        public IJobContext Child(string title, double weight = 1.0)
        {
            var context = new RecordingJobContext();
            Children.Add(new ChildEntry(title, weight, context));
            return context;
        }
    }

    private sealed record ChildEntry(string Title, double Weight, RecordingJobContext Context);
}
