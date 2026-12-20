using Re.Product;
using Re.Product.Api;

namespace Re.Platform.Local;

/// <summary>Adapts the host-owned cached application-install detector to the neutral product
/// trigger seam. It maps only closed trigger tokens, observation time and cache flag; per-probe
/// diagnostics and candidate paths never cross the typed API.</summary>
public sealed class ApplicationInstallTriggerSource : IApplicationTriggerSource
{
    private readonly IApplicationInstallDetector _detector;

    /// <summary>Creates the adapter over one host-owned detector.</summary>
    public ApplicationInstallTriggerSource(IApplicationInstallDetector detector)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
    }

    /// <inheritdoc />
    public ApplicationInstallTriggerSnapshot Observe(bool refresh = false, CancellationToken ct = default)
    {
        var detection = _detector.Detect(refresh, ct);
        return ApplicationInstallTriggerVocabulary.Canonicalize(
            detection.Triggers,
            detection.ObservedAt,
            detection.FromCache);
    }
}
