using FluentAssertions;

namespace Re.Kernel.Tests;

public sealed class AdaptiveConcurrencyTests
{
    [Fact]
    public void SlowBatchesLowerTheNextTargetAndFastBatchesRaiseIt()
    {
        var policy = new AdaptiveBarrierPolicy(
            maximum: 4,
            slowThreshold: TimeSpan.FromMilliseconds(50),
            fastThreshold: TimeSpan.FromMilliseconds(10));

        policy.Target.Should().Be(4);
        policy.Observe(TimeSpan.FromMilliseconds(100));
        policy.Target.Should().Be(3);
        policy.Observe(TimeSpan.FromMilliseconds(100));
        policy.Target.Should().Be(2);
        policy.Observe(TimeSpan.FromMilliseconds(1));
        policy.Target.Should().Be(3);
    }

    [Fact]
    public void TheTargetNeverLeavesTheConfiguredBounds()
    {
        var policy = new AdaptiveBarrierPolicy(
            maximum: 2,
            minimum: 1,
            slowThreshold: TimeSpan.FromMilliseconds(1),
            fastThreshold: TimeSpan.FromMilliseconds(1));
        for (var index = 0; index < 10; index++)
            policy.Observe(TimeSpan.FromMilliseconds(5));
        policy.Target.Should().Be(1);
        for (var index = 0; index < 10; index++)
            policy.Observe(TimeSpan.Zero);
        policy.Target.Should().Be(2);
    }
}
