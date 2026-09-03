using Xunit;

namespace Re.Host.Tests;

/// <summary>Honest inventory of ABI/broker promises that are intentionally not implemented yet.
/// Each is a real [Fact] marked Skip so the gap stays visible in test output (and greppable) rather
/// than living only in a comment. Removing a promise means removing its member from the ABI first.
///
/// <para>HasPermission left this list: it no longer grants everything. See
/// <see cref="KernelInvariants.Inv05_APermissionIsDeniedUntilTheUserGrantsIt"/>. Secret scoping
/// and the quarantine circuit breaker left it too:
/// <see cref="BrokerGuaranteesTests.ASecretRefusalOnlyReachesItsOwnersVaultView"/>,
/// <see cref="BrokerGuaranteesTests.RepeatedActivationFailuresQuarantineThePluginUntilALift"/>.</para></summary>
public class PendingInvariants
{
    [Fact(Skip = "v0.2: OnConflict.AskUser has no demand channel during activation — IPrompt exists only on IExecutionContext. Declared 'value for the future' in design doc §4.3; resolves as Fail until then.")]
    public void AskUser_ResolvesConflict() => Assert.Fail("not implemented");
}