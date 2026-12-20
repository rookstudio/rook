using FluentAssertions;
using Re.Platform;
using Re.Product.Api;

namespace Re.Platform.Local.Tests;

public sealed class ApplicationInstallTriggerSourceTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Adapter_maps_only_sorted_trigger_tokens_timestamp_and_cache_flag()
    {
        var detector = new FakeDetector
        {
            Detection = new ApplicationInstallDetection(
                new HashSet<string>(StringComparer.Ordinal)
                {
                    "app-installed:steam",
                    "app-installed:discord",
                    "app-installed:future",
                },
                [
                    new ApplicationInstallObservation(
                        "app-installed:steam",
                        true,
                        "present"),
                    new ApplicationInstallObservation(
                        "app-installed:discord",
                        true,
                        "present"),
                    new ApplicationInstallObservation(
                        "app-installed:future",
                        true,
                        "present"),
                ],
                At,
                FromCache: true),
        };
        var source = new ApplicationInstallTriggerSource(detector);

        var snapshot = source.Observe(refresh: true);

        snapshot.Triggers.Should().Equal("app-installed:discord", "app-installed:steam");
        snapshot.ObservedAt.Should().Be(At);
        snapshot.FromCache.Should().BeTrue();
        detector.LastRefresh.Should().BeTrue();
        detector.Calls.Should().Be(1);
    }

    [Fact]
    public void Adapter_propagates_cancellation_without_probing()
    {
        var detector = new FakeDetector();
        var source = new ApplicationInstallTriggerSource(detector);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var observe = () => source.Observe(ct: cts.Token);

        observe.Should().Throw<OperationCanceledException>();
        detector.Calls.Should().Be(0);
    }

    private sealed class FakeDetector : IApplicationInstallDetector
    {
        public ApplicationInstallDetection Detection { get; set; } = new(
            new HashSet<string>(StringComparer.Ordinal),
            [],
            At,
            FromCache: false);
        public bool? LastRefresh { get; private set; }
        public int Calls { get; private set; }

        public ApplicationInstallDetection Detect(
            bool refresh = false,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            LastRefresh = refresh;
            return Detection;
        }

        public void Invalidate()
        {
        }
    }
}
