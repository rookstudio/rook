using Re.Abi;

namespace Re.Cli;

/// <summary>The ceiling on how much trust a registration may claim: <see cref="TrustLevel.Trusted"/>
/// is reachable only by the platform's own plugins, and nothing else can be raised into it.
///
/// <para>Why a ceiling and not a lookup: trust is claimed by whoever assembles the host — the app root
/// today, a manifest when third-party loading lands — and a claim nobody bounds is not a tier, it is a
/// courtesy. The target model's success sign is that <em>no ecosystem ever needs</em>
/// <see cref="TrustLevel.Trusted"/> (<c>docs/target-and-path.md</c> §3); that sign is a property of
/// this function, so it is checked on every run rather than reviewed at a milestone.</para>
///
/// <para><strong>What this is NOT.</strong> <see cref="TrustLevel.Trusted"/> means "pinned first-party
/// key" in the ABI, and no key is verified anywhere yet — neither here nor in the host, which takes
/// the caller's word (<see cref="Re.Host.PluginHost.AddPlugin"/>). Until signature verification
/// exists, this is a development stand-in that bounds the DAMAGE of a wrong claim without validating
/// a right one. It is deliberately an explicit set and not an <c>re.*</c> prefix: a prefix becomes a
/// spoofing surface the moment ids arrive from a manifest instead of from a compiled root, and a set
/// fails closed — a new platform plugin is refused Trusted until someone adds it here on purpose.</para></summary>
public static class PlatformTrust
{
    /// <summary>The platform's own plugins — the only identities that may hold
    /// <see cref="TrustLevel.Trusted"/>. Both are compiled into the surface and shipped with it; an
    /// ecosystem is never listed here, and adding one would be the moment the model failed.</summary>
    private static readonly PluginId[] PlatformOwned =
    [
        PlatformVocabularyPlugin.PluginId,
        ReCliPlugin.PluginId,
    ];

    /// <summary>Whether <paramref name="id"/> is one of the platform's own plugins.</summary>
    /// <param name="id">The identity a registration claims.</param>
    /// <returns><see langword="true"/> only for an exact match against a shipped platform identity.</returns>
    public static bool IsPlatformOwned(PluginId id) => Array.IndexOf(PlatformOwned, id) >= 0;

    /// <summary>Bounds a claimed trust tier by what <paramref name="id"/> is allowed to hold.</summary>
    /// <param name="id">Who is being registered.</param>
    /// <param name="claimed">The tier the caller claims for it.</param>
    /// <returns><paramref name="claimed"/> for a platform plugin; otherwise <paramref name="claimed"/>
    /// capped at <see cref="TrustLevel.Signed"/>. Never raises a claim: an unsigned package stays
    /// unsigned, because a ceiling that also lifts is a grant.</returns>
    public static TrustLevel Clamp(PluginId id, TrustLevel claimed) =>
        IsPlatformOwned(id) || claimed < TrustLevel.Trusted ? claimed : TrustLevel.Signed;
}
