using FluentAssertions;

namespace Re.Application.Tests;

public sealed class OperationThroughputTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_single_sample_has_no_rate_or_estimate()
    {
        var estimator = new ThroughputEstimator();

        var estimate = estimator.Observe(Start, completedBytes: 100, totalBytes: 1_000);

        estimate.BytesPerSecond.Should().Be(0);
        estimate.Remaining.Should().BeNull();
    }

    [Fact]
    public void Two_samples_derive_rate_and_project_remaining_time()
    {
        var estimator = new ThroughputEstimator();
        estimator.Observe(Start, completedBytes: 0, totalBytes: 1_000);

        var estimate = estimator.Observe(Start.AddSeconds(2), completedBytes: 200, totalBytes: 1_000);

        // 200 bytes in 2 seconds is 100 B/s; 800 bytes remain, so about 8 seconds.
        estimate.BytesPerSecond.Should().BeApproximately(100, 0.001);
        estimate.Remaining.Should().NotBeNull();
        estimate.Remaining!.Value.TotalSeconds.Should().BeApproximately(8, 0.001);
    }

    [Fact]
    public void An_unknown_total_gives_a_rate_but_no_estimate()
    {
        var estimator = new ThroughputEstimator();
        estimator.Observe(Start, completedBytes: 0, totalBytes: 0);

        var estimate = estimator.Observe(Start.AddSeconds(1), completedBytes: 50, totalBytes: 0);

        estimate.BytesPerSecond.Should().BeApproximately(50, 0.001);
        estimate.Remaining.Should().BeNull();
    }

    [Fact]
    public void A_regressing_report_is_clamped_to_the_high_water_mark()
    {
        var estimator = new ThroughputEstimator();
        estimator.Observe(Start, completedBytes: 0, totalBytes: 1_000);
        estimator.Observe(Start.AddSeconds(1), completedBytes: 400, totalBytes: 1_000);

        // Out-of-order concurrent reports may regress; the estimate must not run backwards.
        var estimate = estimator.Observe(Start.AddSeconds(2), completedBytes: 100, totalBytes: 1_000);

        estimate.BytesPerSecond.Should().BeApproximately(200, 0.001);
        estimate.Remaining!.Value.TotalSeconds.Should().BeApproximately(3, 0.001);
    }

    [Fact]
    public void Samples_older_than_the_window_stop_dominating_the_rate()
    {
        var estimator = new ThroughputEstimator(TimeSpan.FromSeconds(2));
        estimator.Observe(Start, completedBytes: 0, totalBytes: 10_000);
        // A long stall early on must not drag the rate down once it ages out of the window.
        estimator.Observe(Start.AddSeconds(10), completedBytes: 1_000, totalBytes: 10_000);
        estimator.Observe(Start.AddSeconds(11), completedBytes: 3_000, totalBytes: 10_000);

        var estimate = estimator.Observe(Start.AddSeconds(12), completedBytes: 5_000, totalBytes: 10_000);

        // Only the recent 2-second window counts: 2000 B/s, not the stalled long-run average.
        estimate.BytesPerSecond.Should().BeApproximately(2_000, 0.001);
    }

    [Fact]
    public void A_stalled_operation_reports_zero_rate_and_no_estimate()
    {
        var estimator = new ThroughputEstimator();
        estimator.Observe(Start, completedBytes: 500, totalBytes: 1_000);

        var estimate = estimator.Observe(Start.AddSeconds(3), completedBytes: 500, totalBytes: 1_000);

        estimate.BytesPerSecond.Should().Be(0);
        estimate.Remaining.Should().BeNull();
    }
}
