using Re.Product.Api;

namespace Re.Product;

/// <summary>Product-layer seam for the host-owned application-install trigger detector. The host
/// probes lazily only when queried (or refreshed explicitly) and returns a canonical snapshot;
/// implementations must honor cancellation and never read paths from modules. A missing source
/// fails closed at the typed API with <c>api.capability-unavailable</c>.</summary>
public interface IApplicationTriggerSource
{
    /// <summary>Returns the current bounded trigger snapshot, using the host's cache unless
    /// <paramref name="refresh"/> is true. Cancellation must be honored and propagated.</summary>
    ApplicationInstallTriggerSnapshot Observe(bool refresh = false, CancellationToken ct = default);
}
