using System.Runtime.InteropServices;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>Host-owned placement policy for official add-on modules. Publisher/third-party
/// registry packages are guest-only by default (with a valid per-module unsandboxed grant as the
/// exception) and protected release members stay in-process. The policy is resolved by composition
/// from product settings, never by a module, guest or per-invocation toggle.</summary>
internal enum ModulePlacementPolicy
{
    /// <summary>Official add-ons with sandbox grants run in the guest; official add-ons without
    /// grants run in-process (the default).</summary>
    OfficialGuest,

    /// <summary>Official add-ons run trusted in-process even when they carry sandbox grants, as
    /// the fast path.</summary>
    OfficialInProcess,

    /// <summary>Official add-ons must run in the guest; a package without sandbox grants is
    /// refused with no in-process fallback.</summary>
    ForceGuest,
}

/// <summary>The canonical product-setting tokens for <see cref="ModulePlacementPolicy"/>.</summary>
internal static class ModulePlacementPolicyText
{
    internal const string OfficialGuest = "official-guest";
    internal const string OfficialInProcess = "official-in-process";
    internal const string ForceGuest = "force-guest";

    internal static readonly IReadOnlyList<string> Allowed =
        [OfficialGuest, OfficialInProcess, ForceGuest];

    internal static ModulePlacementPolicy Parse(string value) =>
        value switch
        {
            OfficialGuest => ModulePlacementPolicy.OfficialGuest,
            OfficialInProcess => ModulePlacementPolicy.OfficialInProcess,
            ForceGuest => ModulePlacementPolicy.ForceGuest,
            _ => throw new InvalidOperationException(
                $"Module placement policy '{value}' is not valid. Expected one of: "
                + string.Join(", ", Allowed) + "."),
        };
}

/// <summary>The admission role the loader resolves before asking the host for a placement
/// decision. Role is derived from verified admission authority, never from a manifest claim.</summary>
internal enum ModulePlacementRole
{
    /// <summary>An authority-free bundled development module outside any registry/allowlist.</summary>
    Bundled,

    /// <summary>An exact member of the verified protected host release inventory.</summary>
    HostRelease,

    /// <summary>An exact admitted entry of the verified official add-on inventory.</summary>
    OfficialAddon,

    /// <summary>A registry package admitted from an external guest directory outside the release
    /// root with a sandbox declaration.</summary>
    ExternalGuest,

    /// <summary>A publisher/third-party registry package discovered without official or host
    /// authority.</summary>
    PublisherRegistry,
}

internal enum ModulePlacementDecisionKind
{
    InProcess,
    Guest,
    Refused,
}

/// <summary>The host's placement answer for one admitted module. A refusal carries a bounded
/// reason; guest placement never falls back to in-process when the guest runtime is unavailable.</summary>
/// <summary>Stable refusal codes emitted by host placement rules. They stay separate from
/// admission, trust and revocation codes so a placement refusal is machine-identifiable.</summary>
internal static class ModulePlacementRefusalCodes
{
    internal const string ForceGuestNoGrants = "module.placement.force-guest-no-grants";
    internal const string PublisherGrantsRequired = "module.placement.grants-required";
    internal const string GuestUnavailable = "module.placement.guest-unavailable";
}

/// <summary>Host-owned platform capability signal for pre-placement guest decisions. Guest
/// placement is qualified only on Linux x64; other platforms have no guest runtime and must
/// resolve placement before dispatch. Missing Linux sandbox controls still fail closed when a
/// guest call is dispatched.</summary>
internal static class ModuleGuestPlacementCapability
{
    internal static bool IsGuestRuntimeAvailable =>
        OperatingSystem.IsLinux()
        && RuntimeInformation.ProcessArchitecture == Architecture.X64;
}

/// <summary>Why the host placement rules chose one decision. The reason is observation only and
/// never grants authority by itself; <see cref="ModulePlacementReason.UnsandboxedGrant"/> is set
/// only after a verified active grant matched the exact admitted package identity.</summary>
internal enum ModulePlacementReason
{
    None,
    HostRelease,
    Bundled,
    OfficialGuestWithoutGrants,
    OfficialGuestWithGrants,
    OfficialInProcess,
    PublisherGuestOnly,
    PublisherDevelopmentAdmission,
    ForceGuestGrants,
    ForceGuestNoGrants,
    UnsandboxedGrant,
    GuestUnavailable,
    GuestUnavailableOfficial,
}

/// <summary>The host's placement answer for one admitted module. A refusal carries a bounded
/// reason and typed refusal code. Placement is resolved before dispatch using platform capability;
/// a guest dispatch failure never falls back to in-process.</summary>
internal sealed record ModulePlacementDecision(
    ModulePlacementDecisionKind Kind,
    string? Error = null,
    string? RefusalCode = null,
    ModulePlacementReason Reason = ModulePlacementReason.None,
    string? GrantId = null)
{
    internal static ModulePlacementDecision InProcess(
        ModulePlacementReason reason = ModulePlacementReason.None,
        string? grantId = null) =>
        new(ModulePlacementDecisionKind.InProcess, Reason: reason, GrantId: grantId);

    internal static ModulePlacementDecision Guest(
        ModulePlacementReason reason = ModulePlacementReason.None,
        string? grantId = null) =>
        new(ModulePlacementDecisionKind.Guest, Reason: reason, GrantId: grantId);

    internal static ModulePlacementDecision Refuse(
        string error,
        string? refusalCode = null,
        ModulePlacementReason reason = ModulePlacementReason.None) =>
        new(ModulePlacementDecisionKind.Refused, error, refusalCode, reason);

    internal bool IsGuest => Kind == ModulePlacementDecisionKind.Guest;

    internal bool IsRefused => Kind == ModulePlacementDecisionKind.Refused;

    internal bool IsGrantAuthorized =>
        Kind == ModulePlacementDecisionKind.InProcess
        && Reason == ModulePlacementReason.UnsandboxedGrant
        && !string.IsNullOrWhiteSpace(GrantId);
}

/// <summary>Host-owned placement rules that separate admission role from policy. Official add-ons
/// are governed by <c>policy</c>; protected release members are always in-process and
/// publisher/third-party registry roles are guest-only whenever they declare sandbox grants.</summary>
internal static class ModulePlacementRules
{
    internal static ModulePlacementDecision Decide(
        ModulePlacementPolicy policy,
        ModulePlacementRole role,
        bool hasGrants,
        string moduleId,
        bool hasValidUnsandboxedGrant = false,
        string? grantId = null,
        bool developmentAuthorityFree = false,
        bool guestAvailable = true) =>
        role switch
        {
            ModulePlacementRole.HostRelease =>
                ModulePlacementDecision.InProcess(ModulePlacementReason.HostRelease),
            ModulePlacementRole.Bundled =>
                ModulePlacementDecision.InProcess(ModulePlacementReason.Bundled),
            ModulePlacementRole.OfficialAddon => DecideOfficialAddon(
                policy, hasGrants, moduleId, hasValidUnsandboxedGrant, grantId, guestAvailable),
            ModulePlacementRole.ExternalGuest or ModulePlacementRole.PublisherRegistry =>
                DecidePublisher(
                    policy,
                    role,
                    hasGrants,
                    moduleId,
                    hasValidUnsandboxedGrant,
                    grantId,
                    developmentAuthorityFree,
                    guestAvailable),
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown module role."),
        };

    private static ModulePlacementDecision DecideOfficialAddon(
        ModulePlacementPolicy policy,
        bool hasGrants,
        string moduleId,
        bool hasValidUnsandboxedGrant,
        string? grantId,
        bool guestAvailable) =>
        policy switch
        {
            ModulePlacementPolicy.OfficialGuest when hasValidUnsandboxedGrant =>
                ModulePlacementDecision.InProcess(ModulePlacementReason.UnsandboxedGrant, grantId),
            ModulePlacementPolicy.OfficialGuest when hasGrants && guestAvailable =>
                ModulePlacementDecision.Guest(ModulePlacementReason.OfficialGuestWithGrants),
            ModulePlacementPolicy.OfficialGuest when hasGrants =>
                ModulePlacementDecision.InProcess(ModulePlacementReason.GuestUnavailableOfficial),
            ModulePlacementPolicy.OfficialGuest =>
                ModulePlacementDecision.InProcess(ModulePlacementReason.OfficialGuestWithoutGrants),
            ModulePlacementPolicy.OfficialInProcess =>
                ModulePlacementDecision.InProcess(ModulePlacementReason.OfficialInProcess),
            ModulePlacementPolicy.ForceGuest when hasGrants && guestAvailable =>
                ModulePlacementDecision.Guest(ModulePlacementReason.ForceGuestGrants),
            ModulePlacementPolicy.ForceGuest when hasGrants =>
                ModulePlacementDecision.Refuse(
                    $"Module '{moduleId}' is an official add-on placed under host placement policy "
                    + $"'{ModulePlacementPolicyText.ForceGuest}', but the guest runtime is "
                    + "unavailable on this platform and force-guest forbids in-process "
                    + "execution; refusing admission.",
                    ModulePlacementRefusalCodes.GuestUnavailable,
                    ModulePlacementReason.GuestUnavailable),
            ModulePlacementPolicy.ForceGuest => ModulePlacementDecision.Refuse(
                $"Module '{moduleId}' is an official add-on placed under host placement policy "
                + $"'{ModulePlacementPolicyText.ForceGuest}', which requires a signed "
                + $"{ModuleSandboxGrantsFile.FileName} declaration and forbids in-process "
                + "fallback; refusing admission.",
                ModulePlacementRefusalCodes.ForceGuestNoGrants,
                ModulePlacementReason.ForceGuestNoGrants),
            _ => throw new ArgumentOutOfRangeException(
                nameof(policy), policy, "Unknown module placement policy."),
        };

    private static ModulePlacementDecision DecidePublisher(
        ModulePlacementPolicy policy,
        ModulePlacementRole role,
        bool hasGrants,
        string moduleId,
        bool hasValidUnsandboxedGrant,
        string? grantId,
        bool developmentAuthorityFree,
        bool guestAvailable) =>
        policy switch
        {
            // Under force-guest every grant is ignored and the module must either run guest
            // with a signed sandbox declaration or be refused. No in-process path exists.
            ModulePlacementPolicy.ForceGuest when hasGrants && guestAvailable =>
                ModulePlacementDecision.Guest(ModulePlacementReason.ForceGuestGrants),
            ModulePlacementPolicy.ForceGuest when hasGrants =>
                ModulePlacementDecision.Refuse(
                    $"Module '{moduleId}' is placed under host placement policy "
                    + $"'{ModulePlacementPolicyText.ForceGuest}', but the guest runtime is "
                    + "unavailable on this platform and force-guest forbids in-process "
                    + "execution; refusing admission.",
                    ModulePlacementRefusalCodes.GuestUnavailable,
                    ModulePlacementReason.GuestUnavailable),
            ModulePlacementPolicy.ForceGuest => ModulePlacementDecision.Refuse(
                $"Module '{moduleId}' is placed under host placement policy "
                + $"'{ModulePlacementPolicyText.ForceGuest}', which requires a signed "
                + $"{ModuleSandboxGrantsFile.FileName} declaration and ignores unsandboxed "
                + "grants; refusing in-process fallback.",
                ModulePlacementRefusalCodes.ForceGuestNoGrants,
                ModulePlacementReason.ForceGuestNoGrants),
            ModulePlacementPolicy.OfficialGuest or ModulePlacementPolicy.OfficialInProcess
                when hasValidUnsandboxedGrant =>
                ModulePlacementDecision.InProcess(ModulePlacementReason.UnsandboxedGrant, grantId),
            ModulePlacementPolicy.OfficialGuest or ModulePlacementPolicy.OfficialInProcess
                when hasGrants && guestAvailable =>
                ModulePlacementDecision.Guest(ModulePlacementReason.PublisherGuestOnly),
            ModulePlacementPolicy.OfficialGuest or ModulePlacementPolicy.OfficialInProcess
                when hasGrants =>
                ModulePlacementDecision.Refuse(
                    $"Module '{moduleId}' is a third-party registry package that requires guest "
                    + "placement, but the guest runtime is unavailable on this platform; apply a "
                    + "per-module unsandboxed grant for this exact module identity to run it "
                    + "in-process, or refuse admission.",
                    ModulePlacementRefusalCodes.GuestUnavailable,
                    ModulePlacementReason.GuestUnavailable),
            ModulePlacementPolicy.OfficialGuest or ModulePlacementPolicy.OfficialInProcess
                when developmentAuthorityFree =>
                ModulePlacementDecision.InProcess(ModulePlacementReason.PublisherDevelopmentAdmission),
            ModulePlacementPolicy.OfficialGuest or ModulePlacementPolicy.OfficialInProcess =>
                ModulePlacementDecision.Refuse(
                    $"Module '{moduleId}' is a third-party registry package without a valid "
                    + "unsandboxed grant or signed "
                    + $"{ModuleSandboxGrantsFile.FileName} declaration; refusing instead of "
                    + "running in-process.",
                    ModulePlacementRefusalCodes.PublisherGrantsRequired,
                    ModulePlacementReason.PublisherGuestOnly),
            _ => throw new ArgumentOutOfRangeException(
                nameof(policy), policy, "Unknown module placement policy."),
        };
}

/// <summary>Host-owned seam that lets the module loader place an admitted registry module in a
/// confined worker without loading its assembly into the launcher process. The loader still
/// verifies the package, snapshot and ABI first; the returned shim then goes through the normal
/// registration, group, game, plugin and dynamic-source validation.</summary>
internal interface IModuleGuestHost
{
    /// <summary>Decides whether this admitted module must execute in the guest runtime or may run
    /// in-process. The loader resolves <paramref name="role"/> from verified admission authority
    /// before this call; <paramref name="snapshotDirectory"/> lets the host inspect the verified
    /// package declaration and enforce host policy without a module or guest override.</summary>
    ModulePlacementDecision DecidePlacement(
        ModuleManifest manifest,
        ModulePlacementRole role,
        string snapshotDirectory);

    /// <summary>Decides placement with the loader's explicit development-admission flag. Host
    /// implementations that do not evaluate grants fall back to the three-argument decision.</summary>
    ModulePlacementDecision DecidePlacement(
        ModuleManifest manifest,
        ModulePlacementRole role,
        string snapshotDirectory,
        bool developmentAuthorityFree) =>
        DecidePlacement(manifest, role, snapshotDirectory);

    /// <summary>Decides placement with the verified snapshot trust evidence so signer and
    /// verification binding are enforced for a matching grant. Defaults to the flag overload so
    /// simple test hosts keep working.</summary>
    ModulePlacementDecision DecidePlacement(
        ModuleManifest manifest,
        ModulePlacementRole role,
        string snapshotDirectory,
        ModuleTrustCheck trust,
        bool developmentAuthorityFree) =>
        DecidePlacement(manifest, role, snapshotDirectory, developmentAuthorityFree);

    /// <summary>Returns true only when host-trusted package components may be loaded in-process
    /// for this admitted package. Official trusted roles are accepted unless strict guest policy
    /// forbids in-process execution; publisher packages require a valid per-module unsandboxed
    /// grant. A false result never loads the component assembly.</summary>
    bool AllowsHostComponents(
        ModuleManifest manifest,
        ModulePlacementRole role,
        string snapshotDirectory,
        bool placementGrantAuthorized,
        bool developmentAuthorityFree) =>
        role is ModulePlacementRole.HostRelease
            or ModulePlacementRole.Bundled
            or ModulePlacementRole.OfficialAddon
        || placementGrantAuthorized;

    /// <summary>Returns true only when the host's placement policy allows the grant exception and
    /// an active grant matches the pre-snapshot package identity for a non-reserved candidate
    /// directory. Final placement re-matches the full admitted identity including trust evidence.</summary>
    bool AllowsGrantCandidate(ModuleManifest manifest, string directory) => false;

    /// <summary>Runs guest registration for one verified snapshot and returns the host-side shim
    /// module that registers the validated proxies and dynamic command sources.</summary>
    ILauncherModule CreateGuestModule(
        ModuleManifest manifest,
        string snapshotDirectory,
        string snapshotAssemblyPath,
        ModuleTrustCheck trust,
        string generationId);
}

/// <summary>Marker for a host-owned dynamic command source backed by a sandboxed guest module.
/// The host issues its command root without requiring it to name a help group: guest command ids
/// keep their plugin namespace prefix while their routes are validated by the CLI surface.</summary>
internal interface IGuestDynamicCommandSource : Re.Contracts.Commands.IDynamicCommandSource
{
    string ModuleId { get; }

    /// <summary>The module help-group root the loader checks against the manifest and owns for
    /// this generation. The public <see cref="Re.Contracts.Commands.IDynamicCommandSource.CommandRoot"/>
    /// remains the command-id namespace prefix the CLI surface validates declarations against.</summary>
    string ModuleCommandRoot { get; }
}

/// <summary>Resolves the ownership root the loader uses for a dynamic command source.</summary>
internal static class ModuleDynamicSourceRoots
{
    internal static string Of(Re.Contracts.Commands.IDynamicCommandSource source) =>
        source is IGuestDynamicCommandSource guest ? guest.ModuleCommandRoot : source.CommandRoot;
}
