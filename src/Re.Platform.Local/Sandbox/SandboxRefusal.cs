namespace Re.Platform.Local.Sandbox;

/// <summary>The precise typed reason a sandbox profile, probe or launch plan was refused.
/// The stable wire-facing code is produced by <see cref="SandboxRefusals.CodeFor"/>.</summary>
internal enum SandboxRefusalReason
{
    // Host control availability.
    NotLinux,
    UnsupportedArchitecture,
    KernelUnsupported,
    LandlockUnavailable,
    LandlockAbiUnsupported,
    SeccompUnavailable,
    UserNamespacesUnavailable,
    AppArmorUserNamespacesRestricted,
    CgroupV2Unavailable,
    CgroupDelegationUnavailable,
    CgroupControllersMissing,

    // Profile and launch-plan validation.
    ProfileUnsupported,
    ProfileLimitsInvalid,
    ExecutableInvalid,
    ReadOnlyRootInvalid,
    WritableRootInvalid,
    PrivateRuntimeInvalid,
    EnvironmentNotMinimal,
    EnvironmentUnsafe,
    DiagnosticsNotDisabled,
    EnvironmentRuntimeMismatch,

    // Sandbox grant declarations.
    GrantInvalid,
    GrantDenied,
    GrantUnsupported,

    // Executor, helper location and helper lifecycle.
    HelperMissing,
    HelperInvalid,
    PlanUnavailable,
    PlanInvalid,
    ControlApplyFailed,
    NamespaceUnavailable,
    MountSetupFailed,
    WxViolation,
    WxUnverified,
    HelperProtocolInvalid,
    ProcessTeardownFailed,
}

/// <summary>One typed refusal. Detail is a bounded, non-secret explanation; Code is stable.</summary>
internal sealed record SandboxRefusal(SandboxRefusalReason Reason, string? Detail = null)
{
    internal string Code => SandboxRefusals.CodeFor(Reason);
}

internal static class SandboxRefusals
{
    internal const string Unavailable = "sandbox.unavailable";
    internal const string ProfileInvalid = "sandbox.profile.invalid";
    internal const string PlanExecutable = "sandbox.plan.executable";
    internal const string PlanRoot = "sandbox.plan.root";
    internal const string PlanRuntime = "sandbox.plan.runtime";
    internal const string PlanEnvironment = "sandbox.plan.environment";
    internal const string PlanInvalid = "sandbox.plan.invalid";
    internal const string GrantInvalid = "sandbox.grant.invalid";
    internal const string GrantDenied = "sandbox.grant.denied";
    internal const string GrantUnsupported = "sandbox.grant.unsupported";

    internal static string CodeFor(SandboxRefusalReason reason) => reason switch
    {
        SandboxRefusalReason.NotLinux or
        SandboxRefusalReason.UnsupportedArchitecture or
        SandboxRefusalReason.KernelUnsupported or
        SandboxRefusalReason.LandlockUnavailable or
        SandboxRefusalReason.LandlockAbiUnsupported or
        SandboxRefusalReason.SeccompUnavailable or
        SandboxRefusalReason.UserNamespacesUnavailable or
        SandboxRefusalReason.AppArmorUserNamespacesRestricted or
        SandboxRefusalReason.CgroupV2Unavailable or
        SandboxRefusalReason.CgroupDelegationUnavailable or
        SandboxRefusalReason.CgroupControllersMissing => Unavailable,

        SandboxRefusalReason.ProfileUnsupported or
        SandboxRefusalReason.ProfileLimitsInvalid => ProfileInvalid,

        SandboxRefusalReason.ExecutableInvalid => PlanExecutable,
        SandboxRefusalReason.ReadOnlyRootInvalid or
        SandboxRefusalReason.WritableRootInvalid => PlanRoot,
        SandboxRefusalReason.PrivateRuntimeInvalid => PlanRuntime,
        SandboxRefusalReason.EnvironmentNotMinimal or
        SandboxRefusalReason.EnvironmentUnsafe or
        SandboxRefusalReason.DiagnosticsNotDisabled or
        SandboxRefusalReason.EnvironmentRuntimeMismatch => PlanEnvironment,

        SandboxRefusalReason.GrantInvalid => GrantInvalid,
        SandboxRefusalReason.GrantDenied => GrantDenied,
        SandboxRefusalReason.GrantUnsupported => GrantUnsupported,

        SandboxRefusalReason.HelperMissing or
        SandboxRefusalReason.HelperInvalid or
        SandboxRefusalReason.PlanUnavailable or
        SandboxRefusalReason.ControlApplyFailed or
        SandboxRefusalReason.NamespaceUnavailable or
        SandboxRefusalReason.MountSetupFailed or
        SandboxRefusalReason.WxViolation or
        SandboxRefusalReason.WxUnverified or
        SandboxRefusalReason.HelperProtocolInvalid or
        SandboxRefusalReason.ProcessTeardownFailed => Unavailable,

        SandboxRefusalReason.PlanInvalid => PlanInvalid,

        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "unknown refusal reason"),
    };
}
