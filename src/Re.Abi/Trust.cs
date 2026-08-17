namespace Re.Abi;

/// <summary>Trust tiers. <see cref="Trusted"/> means pinned first-party keys.</summary>
public enum TrustLevel
{
    /// <summary>Not signed.</summary>
    Unsigned,

    /// <summary>Validly signed.</summary>
    Signed,

    /// <summary>Pinned first-party key.</summary>
    Trusted
}

/// <summary>Outcome of a contribution during resolve.</summary>
public enum ContributionVerdict
{
    /// <summary>Accepted into the extension point.</summary>
    Honored,

    /// <summary>Targeting an extension point nothing declared.</summary>
    UnknownToHost,

    /// <summary>Rejected because the source's trust is below the point's minimum.</summary>
    DeniedByTrust,

    /// <summary>Rejected due to a configuration error (e.g. type mismatch).</summary>
    Misconfigured,

    /// <summary>Competing for a single slot; rejected by conflict policy.</summary>
    Conflicted,

    /// <summary>Superseded by a higher-priority winner on a single slot.</summary>
    Superseded
}

/// <summary>Diagnostic verdict for one contribution of one plugin. Basis for <c>rl plugins
/// doctor</c> and graceful self-degradation.</summary>
public sealed record ContributionStatus(
    ExtensionPointId Point, PluginId Source, ContributionVerdict Verdict, string? Reason);