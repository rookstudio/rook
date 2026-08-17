using Xunit;

namespace Re.Host.Tests;

/// <summary>Honest inventory of ABI/broker promises that are intentionally not implemented yet.
/// Each is a real [Fact] marked Skip so the gap stays visible in test output (and greppable) rather
/// than living only in a comment. Removing a promise means removing its member from the ABI first.</summary>
public class PendingInvariants
{
    [Fact(Skip = "v0.2: PluginState.Quarantined is never set by the broker. Component quarantine exists (ComponentStore); plugin quarantine needs a circuit-breaker surface (§7).")]
    public void PluginQuarantine_IsSet() => Assert.Fail("not implemented");

    [Fact(Skip = "v0.2: OnConflict.AskUser has no demand channel during activation — IPrompt exists only on IExecutionContext. Declared 'value for the future' in design doc §4.3; resolves as Fail until then.")]
    public void AskUser_ResolvesConflict() => Assert.Fail("not implemented");

    [Fact(Skip = "v1 advisory: HasPermission currently grants everything; the consent ladder arrives with the permission surface (design §8).")]
    public void Permissions_AreEnforced() => Assert.Fail("not implemented");

    [Fact(Skip = "v1: secrets are not scoped per plugin yet; InMemorySecretVault shares one dictionary (design §4.11 ownership invariant).")]
    public void Secrets_AreScopedPerPlugin() => Assert.Fail("not implemented");
}