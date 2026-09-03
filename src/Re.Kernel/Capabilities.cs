using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>A handle the kernel itself issued. Only these authorize anything: a fabricated
/// <see cref="ICapability"/> is not one, so forging the interface gains nothing. This is the
/// unforgeability property stated directly rather than hoped for.</summary>
internal interface IAuthorizingCapability
{
    /// <summary>Whether this handle authorizes the access.</summary>
    bool Authorizes(string kind, string target, bool write);
}

/// <summary>An area declared un-writable: user data, a foreign payload, a DRM-protected install.
///
/// <para>A seal is not a narrow right and does not duplicate attenuation. The difference is
/// operational: a narrow handle enumerates what is ALLOWED, and that list grows with every new thing
/// a step wants to do — a forgotten entry becomes a refusal at run time. A seal enumerates what is
/// FORBIDDEN, and that list does not grow: saves stay saves. A seal therefore protects against
/// operations that did not exist when it was placed, which a narrow handle cannot do.</para>
///
/// <para>It is also not obtainable. Rights attenuate downward, so a wide right can always be narrowed;
/// a seal is removed only by the person who owns the data, never by anything holding a handle.</para></summary>
/// <param name="Kind">The effect family this seal applies within.</param>
/// <param name="Prefix">Opaque target prefix that is sealed. Compared by prefix, never parsed.</param>
/// <param name="Reason">Stable code saying why, surfaced verbatim when a plan is refused.</param>
public readonly record struct Seal(string Kind, string Prefix, string Reason);

/// <summary>Decides what a step may reach. The enforcement point is the existence of a handle, not a
/// check inside a call: a plan whose write set meets a seal is refused before the first byte, and a
/// handle covers exactly the declared effects so a wider reach fails at the moment of the call.</summary>
public sealed class CapabilityBroker : ICapabilityBroker
{
    private readonly IReadOnlyList<Seal> _seals;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _granted;

    /// <summary>Creates a broker over the areas the user granted and the areas nothing may write.</summary>
    /// <param name="granted">Per effect kind, the opaque target prefixes the user allowed. A step
    /// reaching outside every granted prefix is refused: there is no ambient permission.</param>
    /// <param name="seals">Areas nothing may write, whatever it holds.</param>
    public CapabilityBroker(
        IReadOnlyDictionary<string, IReadOnlyList<string>> granted,
        IReadOnlyList<Seal>? seals = null)
    {
        _granted = granted;
        _seals = seals ?? Array.Empty<Seal>();
    }

    /// <summary>Why a step may not act. Null when it may.</summary>
    /// <param name="step">The step to validate.</param>
    /// <returns>The refusal, or null.</returns>
    public Diagnostic? Validate(StepEnvelope step)
    {
        foreach (var effect in step.Effects)
        {
            // Checked before any grant or seal, because a relative target is not a place: the realm's
            // path resolution would collapse it somewhere other than where this prefix reasoning is
            // about to approve, and the checked path would not be the written path.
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

    /// <summary>Whether a target carries a whole segment equal to '.' or '..' — a component the
    /// realm's path resolution would collapse, on either separator, before the write lands. Dots
    /// inside a filename ('config.json') are not this and stay legal.</summary>
    internal static bool IsRelative(string target)
    {
        foreach (var segment in target.Split('/', '\\'))
            if (segment is "." or "..")
                return true;
        return false;
    }

    /// <summary>Prefix containment on opaque targets: the kernel's only spatial reasoning. It compares
    /// strings and requires a separator boundary, so 'area/one' never covers 'area/oneother'.
    ///
    /// <para>A target with relative components is covered by nothing — not by a grant, a seal, or a
    /// handle's declared effects. Without this the raw string 'area/x/../elsewhere' is prefix-wise
    /// inside 'area' while the path it resolves to is not, and every check above would validate a
    /// different location than the one the realm writes.</para></summary>
    internal static bool Covers(string prefix, string target) =>
        !IsRelative(target)
        && (target == prefix
            || (target.StartsWith(prefix, StringComparison.Ordinal)
                && (prefix.EndsWith('/') || target[prefix.Length] == '/')));

    /// <summary>A handle over exactly the effects a step declared, minus anything sealed. Attenuation
    /// narrows and never widens; disposal revokes, and a revoked handle authorizes nothing.</summary>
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
                                         && Covers(held.Target, effect.Target)))
                    throw new InvalidOperationException(
                        $"attenuation may only narrow; {effect.Kind} '{effect.Target}' is not held");

            return new Handle(subset, seals);
        }

        /// <summary>Whether this handle authorizes <paramref name="kind"/> on
        /// <paramref name="target"/>. The question a realm asks before it touches anything.</summary>
        /// <param name="kind">Effect family.</param>
        /// <param name="target">Opaque target.</param>
        /// <param name="write">Whether the access mutates.</param>
        /// <returns>True when authorized.</returns>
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

        public void Dispose() => IsRevoked = true;
    }
}

/// <summary>Thrown when a step asks for what it was never granted, or reaches into a seal. Carries the
/// diagnostic verbatim so the refusal is attributable rather than a bare failure.</summary>
public sealed class CapabilityRefusedException : Exception
{
    /// <summary>Creates the exception around its diagnostic.</summary>
    /// <param name="diagnostic">Why the capability was refused.</param>
    public CapabilityRefusedException(Diagnostic diagnostic)
        : base($"{diagnostic.Code}: {diagnostic.JournalRef}") => Diagnostic = diagnostic;

    /// <summary>The machine-readable refusal.</summary>
    public Diagnostic Diagnostic { get; }
}

/// <summary>Asks a handle before acting. A realm calls this first, every time.</summary>
public static class CapabilityGuard
{
    /// <summary>Throws unless <paramref name="capability"/> authorizes the access.
    ///
    /// <para>Only a handle the kernel issued can authorize anything. Anything else — including a
    /// plugin's own <see cref="ICapability"/> implementation declaring every effect in the world — is
    /// refused here. That is what makes the handle unforgeable: not secrecy, but the fact that
    /// authorization is answered by the kernel's own type and nothing can impersonate it into
    /// granting access.</para></summary>
    /// <param name="capability">The handle presented.</param>
    /// <param name="kind">Effect family.</param>
    /// <param name="target">Opaque target.</param>
    /// <param name="write">Whether the access mutates.</param>
    public static void Demand(ICapability? capability, string kind, string target, bool write)
    {
        if (capability is IAuthorizingCapability issued && issued.Authorizes(kind, target, write))
            return;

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
