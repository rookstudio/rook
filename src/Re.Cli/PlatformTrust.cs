using Re.Abi;
using Re.Host;

namespace Re.Cli;

/// <summary>The ceiling on how much trust a registration may claim: <see cref="TrustLevel.Trusted"/>
/// is reachable only by the platform's own plugins, and a claim is never raised. No key is verified
/// anywhere yet (<see cref="Re.Host.PluginHost.AddPlugin"/> takes the caller's word), so this bounds
/// the damage of a wrong claim without validating a right one. Deliberately an explicit set, not an
/// <c>re.*</c> prefix: a prefix becomes a spoofing surface when ids arrive from a manifest, and a set
/// fails closed. The success sign — no ecosystem ever needs Trusted (<c>docs/app-invariants.md</c>) — is a
/// property of this function, checked on every run.</summary>
public static class PlatformTrust
{
    /// <summary>The platform's own plugins — the only identities that may hold
    /// <see cref="TrustLevel.Trusted"/>; an ecosystem is never listed here.</summary>
    private static readonly PluginId[] PlatformOwned =
    [
        PlatformVocabularyPlugin.PluginId,
        ReCliPlugin.PluginId,
    ];

    /// <summary>Whether <paramref name="id"/> is one of the platform's own plugins.</summary>
    public static bool IsPlatformOwned(PluginId id) => Array.IndexOf(PlatformOwned, id) >= 0;

    /// <summary>Bounds a claimed trust tier by what <paramref name="id"/> is allowed to hold: the
    /// claim itself for a platform plugin, otherwise capped at <see cref="TrustLevel.Signed"/> —
    /// never raised, because a ceiling that also lifts is a grant.</summary>
    public static TrustLevel Clamp(PluginId id, TrustLevel claimed) =>
        IsPlatformOwned(id) || claimed < TrustLevel.Trusted ? claimed : TrustLevel.Signed;
}
