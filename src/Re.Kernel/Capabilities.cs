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

    /// <summary>Creates a broker over the areas the user granted and the areas nothing may write.</summary>
    /// <param name="granted">Per effect kind, the allowed target prefixes; outside every granted prefix is refused (no ambient permission).</param>
    /// <param name="seals">Areas nothing may write, whatever it holds.</param>
    public CapabilityBroker(
        IReadOnlyDictionary<string, IReadOnlyList<string>> granted,
        IReadOnlyList<Seal>? seals = null)
    {
        _granted = granted;
        _seals = seals ?? Array.Empty<Seal>();
    }

    /// <summary>Why a step may not act. Null when it may.</summary>
    public Diagnostic? Validate(StepEnvelope step)
    {
        foreach (var effect in step.Effects)
        {
            // Checked first: a relative target would collapse somewhere other than what this prefix
            // reasoning approves, so the validated path must be the written path.
            if (IsRelative(effect.Target))
                return new Diagnostic(
                    "capability.relative-target", null, null,
                    $"'{effect.Target}' contains relative path components ('.'/'..'); a declared " +
                    "target must be canonical so the validated path is the written path");

            if (effect.Write && FindSeal(effect) is { } seal)
                return new Diagnostic(
                    "capability.sealed", null, null,
                    $"'{effect.Target}' is inside sealed '{seal.Prefix}' ({seal.Reason})");

            if (!IsGranted(effect))
                return new Diagnostic(
                    "capability.ungranted", null, null,
                    $"no grant covers {effect.Kind} '{effect.Target}'");
        }

        return null;
    }

    /// <inheritdoc />
    public Task<ICapability> IssueAsync(StepEnvelope step, CancellationToken ct)
    {
        if (Validate(step) is { } refusal)
            throw new CapabilityRefusedException(refusal);

        return Task.FromResult<ICapability>(new Handle(step.Effects, _seals));
    }

    private Seal? FindSeal(Effect effect)
    {
        foreach (var seal in _seals)
            if (seal.Kind == effect.Kind && Covers(seal.Prefix, effect.Target))
                return seal;
        return null;
    }

    private bool IsGranted(Effect effect) =>
        _granted.TryGetValue(effect.Kind, out var prefixes)
        && prefixes.Any(prefix => Covers(prefix, effect.Target));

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
        !IsRelative(target)
        && (target == prefix
            || (target.StartsWith(prefix, StringComparison.Ordinal)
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
            if (write && seals.Any(s => s.Kind == kind && Covers(s.Prefix, target)))
                return false;
            return Effects.Any(e => e.Kind == kind
                                    && (e.Write || !write)
                                    && Covers(e.Target, target));
        }

        public bool AuthorizesExact(Effect effect) =>
            !IsRevoked
            && (!effect.Write
                || !seals.Any(s => s.Kind == effect.Kind && Covers(s.Prefix, effect.Target)))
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
