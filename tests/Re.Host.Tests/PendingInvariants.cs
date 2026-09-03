using Xunit;

namespace Re.Host.Tests;

/// <summary>Broker promises once parked here as red Skips — per-plugin secret scoping, the plugin
/// quarantine circuit breaker, the AskUser demand channel — are all real now, in
/// <see cref="BrokerGuaranteesTests"/>. The file stays (empty of facts, not of purpose): the next
/// promise the platform cannot keep yet lands here as a Skip with its reason, so a gap stays in
/// test output and greppable rather than living only in a comment. Removing a promise means
/// removing its member from the ABI first.</summary>
public class PendingInvariants
{
}