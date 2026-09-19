using Xunit;

namespace Re.Host.Tests;

/// <summary>A promise the platform cannot keep yet lands here as a Skip with its reason, so the
/// gap stays greppable; the promises once parked here are real now in
/// <see cref="BrokerGuaranteesTests"/>. Removing a promise means removing its ABI member first.</summary>
public class PendingInvariants
{
}