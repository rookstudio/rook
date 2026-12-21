using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Marks a handle the kernel itself issued; a fabricated <see cref="ICapability"/> is not one.</summary>
internal interface IAuthorizingCapability
{
    /// <summary>Whether this handle authorizes the access.</summary>
    bool Authorizes(string kind, string target, bool write);

    /// <summary>Whether this handle declared this exact bounded effect.</summary>
    bool AuthorizesExact(Effect effect);
}

/// <summary>An area declared un-writable: a forbidden list that never grows, so it covers operations that did not exist when it was placed; removable only by the data's owner, never by a handle.</summary>
/// <param name="Kind">The effect family this seal applies within.</param>
/// <param name="Prefix">Opaque target prefix that is sealed. Compared by prefix, never parsed.</param>
/// <param name="Reason">Stable code saying why, surfaced verbatim when a plan is refused.</param>
public readonly record struct Seal(string Kind, string Prefix, string Reason);

/// <summary>Decides what a step may reach: a plan meeting a seal is refused before the first byte, and a handle covers exactly the declared effects.</summary>
public sealed class CapabilityBroker : ICapabilityBroker
{
    private readonly IReadOnlyList<Seal> _seals;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _granted;
    private readonly IReadOnlyList<string> _roots;

    /// <summary>Creates a broker over the areas the user granted and the areas nothing may write.</summary>
    /// <param name="granted">Per effect kind, the allowed target prefixes; outside every granted prefix is refused (no ambient permission).</param>
    /// <param name="seals">Areas nothing may write, whatever it holds.</param>
    public CapabilityBroker(
        IReadOnlyDictionary<string, IReadOnlyList<string>> granted,
        IReadOnlyList<Seal>? seals = null)
        : this(granted, seals, roots: null)
    {
    }

    /// <summary>Creates a broker that also knows the session's additional realm roots. An effect
    /// routed to one of those roots needs no separate prefix grant for the filesystem family: the
    /// root is declared by host composition, so declaring it is the grant, and the realm's own
    /// escape check still confines every target beneath it. Grants for every other family (network,
    /// process, store) are unchanged.</summary>
    /// <param name="granted">Per effect kind, the allowed target prefixes for the default root.</param>
    /// <param name="seals">Areas nothing may write, whatever it holds.</param>
    /// <param name="roots">Opaque ids of the additional declared roots.</param>
    public CapabilityBroker(
        IReadOnlyDictionary<string, IReadOnlyList<string>> granted,
        IReadOnlyList<Seal>? seals,
        IReadOnlyList<string>? roots)
    {
        _granted = granted;
        _seals = seals ?? Array.Empty<Seal>();
        _roots = roots ?? Array.Empty<string>();
    }

    /// <summary>Why a step may not act. Null when it may.</summary>
    public Diagnostic? Validate(StepEnvelope step)
    {
        if (CheckRoot(step.Root) is { } unknownRoot)
            return unknownRoot;

        foreach (var effect in step.Effects)
        {
            // Checked first: a relative target would collapse somewhere other than what this prefix
            // reasoning approves, so the validated path must be the written path.
            if (IsRelative(effect.Target))
                return new Diagnostic(
                    "capability.relative-target", null, null,
                    $"'{effect.Target}' contains relative path components ('.'/'..'); a declared " +
                    "target must be canonical so the validated path is the written path");

            if (EffectKinds.IsDelete(effect) && !effect.Write)
                return new Diagnostic(
                    "capability.delete-read", null, null,
                    $"'{effect.Target}' is declared as a delete; a delete mutates its target and " +
                    "must carry Write=true");

            if (effect.Write && FindSeal(effect) is { } seal)
                return new Diagnostic(
                    "capability.sealed", null, null,
                    $"'{effect.Target}' is inside sealed '{seal.Prefix}' ({seal.Reason})");

            if (!IsGranted(effect, step.Root))
                return new Diagnostic(
                    "capability.ungranted", null, null,
                    $"no grant covers {effect.Kind} '{effect.Target}'");
        }

        return null;
    }

    /// <summary>Refuses a root this session never opened, naming it; a plan cannot reach a
    /// directory by guessing its id.</summary>
    private Diagnostic? CheckRoot(string? root)
    {
        if (root is null
            || string.Equals(root, KernelRealmRoot.DefaultId, StringComparison.Ordinal)
            || _roots.Contains(root, StringComparer.Ordinal))
            return null;

        return new Diagnostic(
            "realm.unknown-root", null, null,
            $"root '{root}' is not open in this session; the host composition declares which roots " +
            "a plan may reach");
    }

    /// <summary>Resolves a root's id to the grants that apply. An additional declared root grants
    /// its whole filesystem subtree by declaration, so the only thing left is the realm's escape
    /// check; every other family is still granted by prefix.</summary>
    private static string Family(string kind) =>
        string.Equals(kind, EffectKinds.FileDelete, StringComparison.Ordinal)
            ? EffectKinds.FileSystem
            : kind;

    private bool IsWritableRoot(string? root) =>
        root is not null
        && !string.Equals(root, KernelRealmRoot.DefaultId, StringComparison.Ordinal)
        && _roots.Contains(root, StringComparer.Ordinal);

    private bool IsGranted(Effect effect, string? root)
    {
        if (IsWritableRoot(root)
            && string.Equals(Family(effect.Kind), EffectKinds.FileSystem, StringComparison.Ordinal))
            return true;

        return _granted.TryGetValue(Family(effect.Kind), out var prefixes)
            && prefixes.Any(prefix => CoversPath(prefix, effect.Target));
    }

    private Seal? FindSeal(Effect effect)
    {
        foreach (var seal in _seals)
            if (string.Equals(Family(seal.Kind), Family(effect.Kind), StringComparison.Ordinal)
                && CoversSeal(seal.Prefix, effect.Target))
                return seal;
        return null;
    }

    /// <inheritdoc />
    public Task<ICapability> IssueAsync(StepEnvelope step, CancellationToken ct)
    {
        if (Validate(step) is { } refusal)
            throw new CapabilityRefusedException(refusal);

        return Task.FromResult<ICapability>(new Handle(step.Effects, _seals));
    }

    /// <summary>Whether a target has a whole segment equal to '.' or '..' on either separator; dots inside a filename are not this.</summary>
    internal static bool IsRelative(string target)
    {
        foreach (var segment in target.Split('/', '\\'))
            if (segment is "." or "..")
                return true;
        return false;
    }

    /// <summary>Prefix containment requiring a separator boundary ('area/one' never covers 'area/oneother'); a target with relative components is covered by nothing.</summary>
    internal static bool Covers(string prefix, string target) =>
        CoversCore(prefix, target, StringComparison.Ordinal);

    /// <summary>Prefix containment using the host path comparison for filesystem grants, so a
    /// Windows drive or case-insensitive host does not reject the same directory spelled with a
    /// different case.</summary>
    internal static bool CoversPath(string prefix, string target) =>
        CoversCore(prefix, target, PathComparison);

    /// <summary>Seals are always compared case-insensitively: a case-insensitive filesystem must
    /// not let a differently-cased path reach sealed data, and over-blocking a distinct-case name
    /// on a case-sensitive filesystem is the safe direction.</summary>
    internal static bool CoversSeal(string prefix, string target) =>
        CoversCore(prefix, target, StringComparison.OrdinalIgnoreCase);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static bool CoversCore(string prefix, string target, StringComparison comparison) =>
        !IsRelative(target)
        && (string.Equals(target, prefix, comparison)
            || (target.StartsWith(prefix, comparison)
                && (prefix.EndsWith('/') || target[prefix.Length] == '/')));

    /// <summary>A handle over exactly the declared effects, minus anything sealed; attenuation only narrows, disposal revokes.</summary>
    private sealed class Handle(IReadOnlyList<Effect> effects, IReadOnlyList<Seal> seals)
        : ICapability, IAuthorizingCapability
    {
        public IReadOnlyList<Effect> Effects { get; } = effects;

        public bool IsRevoked { get; private set; }

        public ICapability Attenuate(IReadOnlyList<Effect> subset)
        {
            if (IsRevoked)
                throw new InvalidOperationException("a revoked handle cannot be attenuated");

            foreach (var effect in subset)
                if (!Effects.Any(held => held.Kind == effect.Kind
                                         && held.Write == effect.Write
                                         && held.ExactBytes == effect.ExactBytes
                                         && Covers(held.Target, effect.Target)))
                    throw new InvalidOperationException(
                        $"attenuation may only narrow; {effect.Kind} '{effect.Target}' is not held");

            return new Handle(subset, seals);
        }

        /// <summary>Whether this handle authorizes <paramref name="kind"/> on <paramref name="target"/>.</summary>
        public bool Authorizes(string kind, string target, bool write)
        {
            if (IsRevoked)
                return false;
            // A seal names the family it protects ('fs'), so a delete in that family is refused by
            // a seal on 'fs' exactly as a write is; a delete must never be the way around a seal.
            if (write && seals.Any(s =>
                    string.Equals(Family(s.Kind), Family(kind), StringComparison.Ordinal)
                    && CoversSeal(s.Prefix, target)))
                return false;
            return Effects.Any(e => e.Kind == kind
                                    && (e.Write || !write)
                                    && CoversPath(e.Target, target));
        }

        public bool AuthorizesExact(Effect effect) =>
            !IsRevoked
            && (!effect.Write
                || !seals.Any(s =>
                    string.Equals(Family(s.Kind), Family(effect.Kind), StringComparison.Ordinal)
                    && CoversSeal(s.Prefix, effect.Target)))
            && Effects.Contains(effect);

        public void Dispose() => IsRevoked = true;
    }
}

/// <summary>Thrown when a step is refused a capability; carries the diagnostic verbatim so the refusal is attributable.</summary>
public sealed class CapabilityRefusedException : Exception
{
    /// <summary>Creates the exception around its diagnostic.</summary>
    public CapabilityRefusedException(Diagnostic diagnostic)
        : base($"{diagnostic.Code}: {diagnostic.JournalRef}") => Diagnostic = diagnostic;

    /// <summary>The machine-readable refusal.</summary>
    public Diagnostic Diagnostic { get; }
}

/// <summary>Asks a handle before acting. A realm calls this first, every time.</summary>
public static class CapabilityGuard
{
    /// <summary>Throws unless <paramref name="capability"/> authorizes the access; only a kernel-issued handle can, which is what makes handles unforgeable.</summary>
    public static void Demand(ICapability? capability, string kind, string target, bool write)
    {
        if (capability is IAuthorizingCapability issued && issued.Authorizes(kind, target, write))
            return;

        Refuse(capability, kind, target, write);
    }

    /// <summary>Throws unless the handle carries this exact declared effect, including its byte
    /// bound.</summary>
    public static void DemandExact(ICapability? capability, Effect effect)
    {
        if (capability is IAuthorizingCapability issued && issued.AuthorizesExact(effect))
            return;

        Refuse(capability, effect.Kind, effect.Target, effect.Write);
    }

    private static void Refuse(ICapability? capability, string kind, string target, bool write)
    {
        var why = capability switch
        {
            null => "no handle was presented",
            { IsRevoked: true } => "the handle is revoked",
            IAuthorizingCapability => $"the handle does not cover {kind} '{target}'",
            _ => "the handle was not issued by the kernel",
        };

        throw new CapabilityRefusedException(new Diagnostic(
            "capability.denied", null, null,
            $"{(write ? "write" : "read")} of {kind} '{target}' refused: {why}"));
    }
}
