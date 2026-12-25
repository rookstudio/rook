using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest;

/// <summary>Stable capability tokens a guest plugin can export across the worker boundary.</summary>
public static class GuestPluginExportNames
{
    /// <summary><see cref="IStorageBoundaryProvider"/>.</summary>
    public const string StorageBoundary = "storageBoundary";

    /// <summary><see cref="IReconcilable"/>. Plans are data, never guest executors.</summary>
    public const string Reconcilable = "reconcilable";

    /// <summary><see cref="ILaunchable"/>.</summary>
    public const string Launchable = "launchable";

    /// <summary><see cref="ISnapshotable"/>.</summary>
    public const string Snapshotable = "snapshotable";

    /// <summary><see cref="IPresentable"/>.</summary>
    public const string Presentable = "presentable";

    /// <summary>Every supported plugin export token in stable order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        StorageBoundary,
        Reconcilable,
        Launchable,
        Snapshotable,
        Presentable,
    ];

    /// <summary>True when <paramref name="export"/> is one of the supported export tokens.</summary>
    public static bool IsKnown(string? export) => export is
        StorageBoundary or Reconcilable or Launchable or Snapshotable or Presentable;
}

/// <summary>One subject-kind declaration contributed by a guest plugin.</summary>
public sealed record GuestSubjectKindContribution(
    string Kind,
    IReadOnlyList<string> Aspects,
    string DisplayName);

/// <summary>One external source declaration contributed by a guest plugin.</summary>
public sealed record GuestSourceContribution(
    string Kind,
    string Prefix,
    string Purpose);

/// <summary>Strict request for one guest launch extension invocation.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestLaunchExtensionInvocation(
    int Index,
    string Method,
    LaunchExtensionContext Context,
    LaunchDescription Description);

/// <summary>Strict request for one guest plugin export invocation.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestPluginExportInvocation(
    string PluginId,
    string Capability,
    string Method,
    EntityRef Subject,
    LaunchRequest? Request = null,
    LaunchDescription? Approved = null,
    string? StarterToken = null);

internal sealed record GuestReconciliationPlan(IReadOnlyList<PlannedStep> Steps)
{
    internal const int MaxBytes = 16 * 1024 * 1024;
    internal const int MaxSteps = 32768;
}

/// <summary>Strict wire shape for a <see cref="SnapshotPlan"/> so computed promise properties never
/// cross the worker boundary as writable input.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestSnapshotPlanDto(
    IReadOnlyList<string> Targets,
    Custody Custody,
    Verification Verification,
    IReadOnlyList<GuestSnapshotExclusionDto> Excluded)
{
    internal static GuestSnapshotPlanDto From(SnapshotPlan plan) =>
        new(
            [.. plan.Targets],
            plan.Promises.Custody,
            plan.Promises.Verification,
            [.. plan.Excluded.Select(entry => new GuestSnapshotExclusionDto(entry.Target, entry.Reason))]);

    internal SnapshotPlan ToPlan() =>
        new(
            [.. Targets],
            new Promises(Custody, Verification),
            [.. Excluded.Select(entry => (entry.Target, entry.Reason))]);
}

/// <summary>One excluded snapshot target in the strict wire shape.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record GuestSnapshotExclusionDto(string Target, string Reason);

/// <summary>Shared bounds and structural validation for guest plugin contributions, exports and
/// the strict payloads carried by their worker invocations.</summary>
internal static class GuestPluginExportValidation
{
    internal const int MaxKindsPerPlugin = 32;
    internal const int MaxSourcesPerPlugin = 32;
    internal const int MaxAspectsPerKind = 16;
    internal const int MaxKindLength = 256;
    internal const int MaxAspectLength = 128;
    internal const int MaxSourcePrefixLength = 4096;
    internal const int MaxPurposeLength = 512;
    internal const int MaxStorageRoots = 64;
    internal const int MaxSealedSubtrees = 64;
    internal const int MaxStorageKindLength = 64;
    internal const int MaxStorageTargetLength = 4096;
    internal const int MaxReasonLength = 256;
    internal const int MaxPathLength = 4096;
    internal const int MaxArguments = 256;
    internal const int MaxAreas = 64;
    internal const int MaxSecrets = 64;
    internal const int MaxEnvironment = 128;
    internal const int MaxHooks = 32;
    internal const int MaxPlaceholderLength = 256;
    internal const int MaxEnvironmentValueLength = 8192;
    internal const int MaxSnapshotTargets = 256;
    internal const int MaxSnapshotExcluded = 256;
    internal const int MaxSettingFields = 256;
    internal const int MaxSettingNameLength = 128;
    internal const int MaxSettingTypeLength = 64;
    internal const int MaxSettingLabelLength = 512;
    internal const int MaxSettingDefaultLength = 4096;
    internal const int MaxSettingChoices = 128;
    internal const int MaxSettingChoiceLength = 256;
    internal const int MaxLaunchDescriptionBytes = 48 * 1024;
    internal const int MaxProcessSpecBytes = 48 * 1024;
    internal const int MaxProcessSessionArguments = 128;
    internal const int MaxProcessSessionEnvironment = 32;
    internal const int MaxProcessSessionCensor = 32;

    internal static string? ValidatePluginSnapshot(GuestPluginSnapshot plugin)
    {
        if (plugin.SubjectKinds is null)
            return "plugin subject-kind contributions are missing";
        if (plugin.Sources is null)
            return "plugin source contributions are missing";
        if (plugin.Exports is null)
            return "plugin export tokens are missing";
        if (plugin.SubjectKinds.Count > MaxKindsPerPlugin)
            return $"plugin declares more than {MaxKindsPerPlugin} subject-kind contributions";
        if (plugin.Sources.Count > MaxSourcesPerPlugin)
            return $"plugin declares more than {MaxSourcesPerPlugin} source contributions";
        if (plugin.Exports.Count > GuestPluginExportNames.All.Count)
            return "plugin declares too many export tokens";

        foreach (var contribution in plugin.SubjectKinds)
        {
            if (ValidateSubjectKind(contribution) is { } error)
                return error;
        }
        foreach (var contribution in plugin.Sources)
        {
            if (ValidateSource(contribution) is { } error)
                return error;
        }

        var seenExports = new HashSet<string>(StringComparer.Ordinal);
        foreach (var export in plugin.Exports)
        {
            if (!GuestPluginExportNames.IsKnown(export))
                return "plugin declares an unknown export token";
            if (!seenExports.Add(export))
                return $"plugin declares export token '{export}' more than once";
        }

        return GuestExtensionPointValidation.ValidatePlugin(plugin);
    }

    internal static string? ValidateSubjectKind(GuestSubjectKindContribution? contribution)
    {
        if (contribution is null)
            return "subject-kind contribution is missing";
        if (!IsBoundedText(contribution.Kind, MaxKindLength))
            return "subject-kind contribution has an invalid kind";
        if (contribution.Aspects is null)
            return $"subject kind '{contribution.Kind}' has no aspects collection";
        if (contribution.Aspects.Count > MaxAspectsPerKind)
            return $"subject kind '{contribution.Kind}' declares too many aspects";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var aspect in contribution.Aspects)
        {
            if (!IsBoundedText(aspect, MaxAspectLength))
                return $"subject kind '{contribution.Kind}' declares an invalid aspect";
            if (!seen.Add(aspect))
                return $"subject kind '{contribution.Kind}' declares aspect '{aspect}' more than once";
        }
        if (!IsBoundedText(contribution.DisplayName, GuestContributionLimits.MaxDisplayNameLength))
            return $"subject kind '{contribution.Kind}' has an invalid display name";
        return null;
    }

    internal static string? ValidateSource(GuestSourceContribution? contribution)
    {
        if (contribution is null)
            return "source contribution is missing";
        if (!IsBoundedText(contribution.Kind, MaxKindLength))
            return "source contribution has an invalid kind";
        if (!IsBoundedText(contribution.Prefix, MaxSourcePrefixLength))
            return $"source '{contribution.Kind}' has an invalid prefix";
        if (!IsBoundedText(contribution.Purpose, MaxPurposeLength))
            return $"source '{contribution.Kind}' has an invalid purpose";
        return null;
    }

    internal static SubjectKindDeclaration ToSubjectKind(GuestSubjectKindContribution contribution) =>
        new(
            contribution.Kind,
            [.. contribution.Aspects.Select(aspect => new AspectId(aspect))],
            contribution.DisplayName);

    internal static SourceDeclaration ToSource(GuestSourceContribution contribution) =>
        new(contribution.Kind, contribution.Prefix, contribution.Purpose);

    internal static string? ValidateEntityRef(EntityRef subject, string label)
    {
        if (!IsBoundedText(subject.Kind, MaxKindLength))
            return $"{label} kind is invalid";
        if (!IsBoundedText(subject.Id, 512))
            return $"{label} id is invalid";
        return null;
    }

    internal static string? ValidateLaunchExtensionSummary(GuestLaunchExtensionSummary? summary)
    {
        if (summary is null)
            return "launch extension descriptor is missing";
        if (summary.Index < 0 || summary.Index >= GuestContributionLimits.MaxLaunchExtensions)
            return "launch extension descriptor index is out of range";
        if (string.IsNullOrWhiteSpace(summary.Id)
            || !IsBoundedText(summary.Id, GuestContributionLimits.MaxIdentityLength))
        {
            return "launch extension descriptor id is invalid";
        }
        return null;
    }

    internal static string? ValidateLaunchExtensionInvocation(
        GuestLaunchExtensionInvocation? invocation)
    {
        if (invocation is null)
            return "launch extension invocation is missing";
        if (invocation.Index < 0)
            return "launch extension index is invalid";
        if (invocation.Method is not ("extend" or "prepare"))
            return "launch extension method is not supported";
        if (ValidateLaunchExtensionContext(invocation.Context) is { } contextError)
            return contextError;
        return ValidateLaunchDescription(invocation.Description);
    }

    internal static string? ValidateLaunchExtensionContext(LaunchExtensionContext? context)
    {
        if (context is null)
            return "launch extension context is missing";
        if (context.Target is null)
            return "launch extension target is missing";
        if (string.IsNullOrWhiteSpace(context.Target.Subject)
            || !IsBoundedText(context.Target.Subject, MaxPathLength))
        {
            return "launch extension target subject is invalid";
        }
        if (context.Target.Kind is not null
            && (string.IsNullOrWhiteSpace(context.Target.Kind)
                || !IsBoundedText(context.Target.Kind, MaxKindLength)))
        {
            return "launch extension target kind is invalid";
        }
        if (ValidateEntityRef(context.Subject, "launch extension subject") is { } subjectError)
            return subjectError;
        if (ValidateLaunchRequest(context.Request) is { } requestError)
            return "launch extension " + requestError;
        if (context.GameId is not null
            && (string.IsNullOrWhiteSpace(context.GameId)
                || !IsBoundedText(context.GameId, GuestContributionLimits.MaxIdentityLength)))
        {
            return "launch extension game id is invalid";
        }
        return null;
    }

    internal static string? ValidatePluginExportInvocation(GuestPluginExportInvocation? invocation)
    {
        if (invocation is null)
            return "plugin export invocation is missing";
        if (!IsBoundedText(invocation.PluginId, GuestContributionLimits.MaxIdentityLength))
            return "plugin id is invalid";
        if (!GuestPluginExportNames.IsKnown(invocation.Capability))
            return "plugin export capability is not supported";
        if (ValidateEntityRef(invocation.Subject, "subject") is { } subjectError)
            return subjectError;

        var expectedMethod = invocation.Capability switch
        {
            GuestPluginExportNames.StorageBoundary => "describe",
            GuestPluginExportNames.Reconcilable => "plan",
            GuestPluginExportNames.Launchable => invocation.Method is "describe" or "start"
                ? invocation.Method
                : null,
            GuestPluginExportNames.Snapshotable => "describe",
            GuestPluginExportNames.Presentable => "describe",
            _ => null,
        };
        if (expectedMethod is null
            || !string.Equals(invocation.Method, expectedMethod, StringComparison.Ordinal))
        {
            return "plugin export method is not supported";
        }

        var isLaunch = string.Equals(
            invocation.Capability,
            GuestPluginExportNames.Launchable,
            StringComparison.Ordinal);
        if (isLaunch)
        {
            if (ValidateLaunchRequest(invocation.Request) is { } requestError)
                return requestError;
            if (string.Equals(invocation.Method, "start", StringComparison.Ordinal))
            {
                if (ValidateLaunchDescription(invocation.Approved) is { } descriptionError)
                    return descriptionError;
                if (!IsValidToken(invocation.StarterToken, 128))
                    return "process starter token is invalid";
            }
            else if (invocation.Approved is not null || invocation.StarterToken is not null)
            {
                return "launchable describe carries unexpected start fields";
            }
        }
        else if (invocation.Request is not null
            || invocation.Approved is not null
            || invocation.StarterToken is not null)
        {
            return "plugin export invocation carries unexpected fields";
        }

        return null;
    }

    internal static string? ValidateLaunchRequest(LaunchRequest? request)
    {
        if (request is null)
            return "launch request is missing";
        if (request.Identity is { } identity)
        {
            if (!Enum.IsDefined(identity.Mode))
                return "launch identity mode is invalid";
            if (identity.Mode == LaunchIdentityMode.Named)
            {
                if (!IsBoundedText(identity.Id, 512))
                    return "named launch identity is invalid";
            }
            else if (identity.Id is not null)
            {
                return "launch identity carries an id without named mode";
            }
        }
        if (request.ExecutableTarget is not null
            && !IsBoundedText(request.ExecutableTarget, MaxPathLength))
        {
            return "launch executable target is invalid";
        }
        if (request.ServerAddress is not null
            && !IsBoundedText(request.ServerAddress, 512))
        {
            return "launch server address is invalid";
        }
        if (request.Arguments is { } arguments)
        {
            if (arguments.Count > MaxArguments)
                return "launch request arguments exceed the bound";
            foreach (var argument in arguments)
            {
                if (!IsBoundedText(argument, MaxPathLength, allowEmpty: true))
                    return "launch request arguments contain an invalid entry";
            }
        }
        return null;
    }

    internal static string? ValidateLaunchDescription(LaunchDescription? description)
    {
        if (description is null)
            return "launch description is missing";
        if (!IsBoundedText(description.Executable, MaxPathLength))
            return "launch description executable is invalid";
        if (!IsBoundedText(description.WorkingArea, MaxPathLength))
            return "launch description working area is invalid";
        if (!Enum.IsDefined(description.Ownership))
            return "launch description ownership is invalid";
        if (description.Caveat is not null
            && !IsBoundedText(description.Caveat, MaxPathLength))
        {
            return "launch description caveat is invalid";
        }
        if (ValidateArguments(description.Arguments, "launch description arguments") is { } argumentsError)
            return argumentsError;
        if (ValidateAreas(description.Areas, "launch description areas") is { } areasError)
            return areasError;
        if (ValidateSecrets(description.Secrets, "launch description secrets") is { } secretsError)
            return secretsError;
        if (ValidateEnvironment(description.Environment, "launch description environment") is { } envError)
            return envError;
        if (ValidateHooks(description.PreLaunch, "pre-launch") is { } preError)
            return preError;
        if (ValidateHooks(description.PostExit, "post-exit") is { } postError)
            return postError;
        if (description.Play is { } play)
        {
            if (!IsBoundedText(play.GameId, MaxKindLength))
                return "launch play descriptor game id is invalid";
            foreach (var text in new[]
                     {
                         play.GameName,
                         play.InstanceId,
                         play.InstanceName,
                         play.AccountId,
                         play.Version,
                         play.Loader,
                     })
            {
                if (text is not null && !IsBoundedText(text, 512))
                    return "launch play descriptor text is invalid";
            }
            if (!Enum.IsDefined(play.Tracking))
                return "launch play descriptor tracking is invalid";
        }

        return EnsureSerializedSize(
            description,
            MaxLaunchDescriptionBytes,
            "launch description");
    }

    internal static string? ValidateProcessSpec(ProcessSpec? spec)
    {
        if (spec is null)
            return "process spec is missing";
        if (!IsBoundedText(spec.Executable, MaxPathLength))
            return "process executable is invalid";
        if (!IsBoundedText(spec.WorkingArea, MaxPathLength))
            return "process working area is invalid";
        if (!Enum.IsDefined(spec.Ownership))
            return "process ownership is invalid";
        if (spec.Ownership == ProcessOwnership.Platform && !spec.WaitForExit)
            return "a platform-owned process must be supervised through exit";
        if (spec.Ownership != ProcessOwnership.Platform && spec.WaitForExit)
            return "a handed-off process cannot claim platform supervision";
        if (ValidateArguments(spec.Arguments, "process arguments") is { } argumentsError)
            return argumentsError;
        if (ValidateAreas(spec.Areas, "process areas") is { } areasError)
            return areasError;
        if (ValidateSecrets(spec.Secrets, "process secrets") is { } secretsError)
            return secretsError;
        if (ValidateEnvironment(spec.Environment, "process environment") is { } envError)
            return envError;
        if (spec.Censor is null)
            return "process censor map is missing";
        if (spec.Censor.Count > MaxProcessSessionCensor)
            return "process censor map exceeds the bound";
        foreach (var (key, value) in spec.Censor)
        {
            if (!IsBoundedText(key, MaxPathLength) || value is null
                || !IsBoundedText(value, MaxPathLength, allowEmpty: true))
            {
                return "process censor map contains an invalid entry";
            }
        }
        if (spec.Areas.Keys.Intersect(spec.Secrets.Keys, StringComparer.Ordinal).Any())
            return "process area and secret placeholders must be distinct";

        return EnsureSerializedSize(spec, MaxProcessSpecBytes, "process spec");
    }

    internal static string? ValidateProcessSessionSpec(ProcessSessionSpec? spec)
    {
        if (spec is null)
            return "process session spec is missing";
        if (spec.StandardInput is not null)
            return "guest process sessions may not supply standard input";
        if (!IsBoundedText(spec.Executable, MaxPathLength))
            return "process session executable is invalid";
        if (spec.WorkingDirectory is null
            || spec.WorkingDirectory.Length > MaxPathLength
            || GuestJson.HasControl(spec.WorkingDirectory))
        {
            return "process session working directory is invalid";
        }
        if (spec.Arguments is null || spec.Arguments.Count > MaxProcessSessionArguments)
            return "process session arguments are missing or exceed the bound";
        foreach (var argument in spec.Arguments)
        {
            if (!IsBoundedText(argument, MaxPathLength, allowEmpty: true))
                return "process session argument is invalid";
        }
        if (spec.Environment is null || spec.Environment.Count > MaxProcessSessionEnvironment)
            return "process session environment is missing or exceeds the bound";
        foreach (var (key, value) in spec.Environment)
        {
            if (!GuestEnvironmentRules.IsValidKey(key)
                || value is null
                || value.Length > MaxEnvironmentValueLength
                || GuestJson.HasControl(value))
            {
                return "process session environment contains an invalid entry";
            }
        }
        if (spec.Censor is null || spec.Censor.Count > MaxProcessSessionCensor)
            return "process session censor map is missing or exceeds the bound";
        foreach (var (key, value) in spec.Censor)
        {
            if (!IsBoundedText(key, MaxPathLength) || value is null
                || !IsBoundedText(value, MaxPathLength, allowEmpty: true))
            {
                return "process session censor map contains an invalid entry";
            }
        }
        return null;
    }

    internal static string? ValidateStorageBoundaryDeclaration(
        StorageBoundaryDeclaration? declaration, bool allowWorld = false)
    {
        if (declaration is null)
            return "storage boundary declaration is missing";
        if (declaration.WritableRoots is null || declaration.SealedSubtrees is null)
            return "storage boundary declaration has a null collection";
        if (declaration.WritableRoots.Count > MaxStorageRoots)
            return "storage boundary declares too many writable roots";
        if (declaration.SealedSubtrees.Count > MaxSealedSubtrees)
            return "storage boundary declares too many sealed subtrees";

        foreach (var root in declaration.WritableRoots)
        {
            if (root is null)
                return "storage boundary writable root is missing";
            if (!IsBoundedText(root.Kind, MaxStorageKindLength))
                return "storage boundary writable root kind is invalid";
            if (!IsBoundedText(root.Target, MaxStorageTargetLength))
                return "storage boundary writable root target is invalid";
            if (!Enum.IsDefined(root.Custody))
                return "storage boundary writable root custody is invalid";
            if (root.Custody == Custody.Foreign)
                return "a foreign storage root cannot be declared writable";
            if (string.Equals(root.Kind, "fs", StringComparison.Ordinal)
                && (!IsSafeTargetPrefix(root.Target)
                    || (!allowWorld && !Path.IsPathFullyQualified(root.Target))))
            {
                return "storage boundary writable root target is not a safe granted prefix";
            }
        }

        foreach (var seal in declaration.SealedSubtrees)
        {
            if (seal is null)
                return "storage boundary sealed subtree is missing";
            if (!IsBoundedText(seal.Kind, MaxStorageKindLength))
                return "storage boundary sealed subtree kind is invalid";
            if (!IsBoundedText(seal.Prefix, MaxStorageTargetLength))
                return "storage boundary sealed subtree prefix is invalid";
            if (!IsBoundedText(seal.Reason, MaxReasonLength))
                return "storage boundary sealed subtree reason is invalid";
            if (!Enum.IsDefined(seal.Custody))
                return "storage boundary sealed subtree custody is invalid";
            if (string.Equals(seal.Kind, "fs", StringComparison.Ordinal)
                && (!IsSafeTargetPrefix(seal.Prefix)
                    || (!allowWorld && !Path.IsPathFullyQualified(seal.Prefix))))
            {
                return "storage boundary sealed subtree prefix is not a safe granted prefix";
            }
        }

        return null;
    }

    internal static string? ValidateSnapshotPlan(SnapshotPlan? plan)
    {
        if (plan is null)
            return "snapshot plan is missing";
        if (plan.Targets is null || plan.Excluded is null)
            return "snapshot plan has a null collection";
        if (plan.Targets.Count > MaxSnapshotTargets)
            return "snapshot plan declares too many targets";
        foreach (var target in plan.Targets)
        {
            if (!IsBoundedText(target, MaxStorageTargetLength))
                return "snapshot plan target is invalid";
        }
        if (!Enum.IsDefined(plan.Promises.Custody))
            return "snapshot plan custody is invalid";
        if (!Enum.IsDefined(plan.Promises.Verification))
            return "snapshot plan verification is invalid";
        if (plan.Excluded.Count > MaxSnapshotExcluded)
            return "snapshot plan declares too many exclusions";
        foreach (var excluded in plan.Excluded)
        {
            if (!IsBoundedText(excluded.Target, MaxStorageTargetLength)
                || !IsBoundedText(excluded.Reason, MaxReasonLength))
            {
                return "snapshot plan exclusion is invalid";
            }
        }
        return null;
    }

    internal static string? ValidateSnapshotPlanDto(GuestSnapshotPlanDto? plan)
    {
        if (plan is null)
            return "snapshot plan is missing";
        if (plan.Targets is null || plan.Excluded is null)
            return "snapshot plan has a null collection";
        if (plan.Targets.Count > MaxSnapshotTargets)
            return "snapshot plan declares too many targets";
        foreach (var target in plan.Targets)
        {
            if (!IsBoundedText(target, MaxStorageTargetLength))
                return "snapshot plan target is invalid";
        }
        if (!Enum.IsDefined(plan.Custody))
            return "snapshot plan custody is invalid";
        if (!Enum.IsDefined(plan.Verification))
            return "snapshot plan verification is invalid";
        if (plan.Excluded.Count > MaxSnapshotExcluded)
            return "snapshot plan declares too many exclusions";
        foreach (var excluded in plan.Excluded)
        {
            if (excluded is null
                || !IsBoundedText(excluded.Target, MaxStorageTargetLength)
                || !IsBoundedText(excluded.Reason, MaxReasonLength))
            {
                return "snapshot plan exclusion is invalid";
            }
        }
        return null;
    }

    internal static string? ValidateSettingFields(IReadOnlyList<SettingField>? fields)
    {
        if (fields is null)
            return "presentable fields are missing";
        if (fields.Count > MaxSettingFields)
            return "presentable declares too many fields";
        foreach (var field in fields)
        {
            if (field is null)
                return "presentable field is missing";
            if (!IsBoundedText(field.Name, MaxSettingNameLength))
                return "presentable field name is invalid";
            if (!IsBoundedText(field.Type, MaxSettingTypeLength))
                return "presentable field type is invalid";
            if (field.Type is not ("string" or "int" or "bool" or "enum"))
                return "presentable field type is not supported";
            if (!IsBoundedText(field.Label, MaxSettingLabelLength))
                return "presentable field label is invalid";
            if (field.Default is not null
                && !IsBoundedText(field.Default, MaxSettingDefaultLength, allowEmpty: true))
            {
                return "presentable field default is invalid";
            }
            if (field.Choices is { } choices)
            {
                if (choices.Count > MaxSettingChoices)
                    return "presentable field declares too many choices";
                foreach (var choice in choices)
                {
                    if (!IsBoundedText(choice, MaxSettingChoiceLength, allowEmpty: true))
                        return "presentable field choice is invalid";
                }
            }
        }
        return null;
    }

    internal static string? ValidateProcessOutcome(ProcessOutcome? outcome)
    {
        if (outcome is null)
            return "process outcome is missing";
        if (!IsOptionalProcessText(outcome.StandardOutput, 64 * 1024))
            return "process outcome standard output is invalid";
        if (!IsOptionalProcessText(outcome.StandardError, 64 * 1024))
            return "process outcome standard error is invalid";
        if (!IsOptionalProcessText(outcome.Error, MaxPathLength))
            return "process outcome error is invalid";
        if (!IsOptionalBoundedText(outcome.SessionId, 256))
            return "process outcome session id is invalid";
        if (outcome.Duration < TimeSpan.Zero)
            return "process outcome duration is negative";
        return null;
    }

    private static bool IsOptionalProcessText(string? value, int maxLength) =>
        value is null
        || (value.Length <= maxLength && !value.Contains('\0', StringComparison.Ordinal));

    private static bool IsOptionalBoundedText(string? value, int maxLength) =>
        value is null || IsBoundedText(value, maxLength, allowEmpty: true);

    internal static bool IsBoundedText(
        string? value,
        int maxLength,
        bool allowEmpty = false)
    {
        if (value is null)
            return false;
        if (value.Length == 0)
            return allowEmpty;
        return value.Length <= maxLength && !GuestJson.HasControl(value);
    }

    internal static bool IsSafeTargetPrefix(string value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > MaxStorageTargetLength
            || GuestJson.HasControl(value))
        {
            return false;
        }
        var fullyQualified = Path.IsPathFullyQualified(value);
        if (Path.IsPathRooted(value) && !fullyQualified)
            return false;
        if (value[0] is '/' or '\\' && !fullyQualified)
            return false;
        return !HasDotSegments(value);
    }

    private static bool HasDotSegments(string value)
    {
        foreach (var segment in value.Split(['/', '\\'], StringSplitOptions.None))
        {
            if (segment is "." or "..")
                return true;
        }
        return false;
    }

    private static string? ValidateArguments(IReadOnlyList<string>? arguments, string label)
    {
        if (arguments is null)
            return $"{label} are missing";
        if (arguments.Count > MaxArguments)
            return $"{label} exceed the bound";
        foreach (var argument in arguments)
        {
            // A classpath is one argument containing many paths. The complete process
            // description remains subject to the 48 KiB wire bound.
            if (!IsBoundedText(argument, 32 * 1024, allowEmpty: true))
                return $"{label} contain an invalid entry";
        }
        return null;
    }

    private static string? ValidateAreas(
        IReadOnlyDictionary<string, string>? areas,
        string label)
    {
        if (areas is null)
            return $"{label} are missing";
        if (areas.Count > MaxAreas)
            return $"{label} exceed the bound";
        foreach (var (key, value) in areas)
        {
            if (!IsBoundedText(key, MaxPlaceholderLength)
                || !IsBoundedText(value, MaxPathLength))
            {
                return $"{label} contain an invalid entry";
            }
        }
        return null;
    }

    private static string? ValidateSecrets(
        IReadOnlyDictionary<string, SecretRef>? secrets,
        string label)
    {
        if (secrets is null)
            return $"{label} are missing";
        if (secrets.Count > MaxSecrets)
            return $"{label} exceed the bound";
        foreach (var (key, value) in secrets)
        {
            if (!IsBoundedText(key, MaxPlaceholderLength)
                || !IsBoundedText(value.Value, MaxPathLength))
            {
                return $"{label} contain an invalid entry";
            }
        }
        return null;
    }

    private static string? ValidateEnvironment(
        IReadOnlyDictionary<string, string>? environment,
        string label)
    {
        if (environment is null)
            return $"{label} is missing";
        if (environment.Count > MaxEnvironment)
            return $"{label} exceeds the bound";
        foreach (var (key, value) in environment)
        {
            if (!GuestEnvironmentRules.IsValidKey(key)
                || IsDangerousProcessEnvironment(key)
                || value is null
                || value.Length > MaxEnvironmentValueLength
                || GuestJson.HasControl(value))
            {
                return $"{label} contains an invalid entry";
            }
        }
        return null;
    }

    internal static bool IsDangerousProcessEnvironment(string key)
    {
        var upper = key.ToUpperInvariant();
        if (upper is "LD_PRELOAD" or "LD_LIBRARY_PATH" or "LD_AUDIT" or "LD_DEBUG"
            or "LD_PROFILE" or "GCONV_PATH" or "LOCPATH" or "HOSTALIASES"
            or "DYLD_INSERT_LIBRARIES" or "DYLD_LIBRARY_PATH" or "DYLD_FRAMEWORK_PATH"
            or "DYLD_FALLBACK_LIBRARY_PATH" or "DYLD_FALLBACK_FRAMEWORK_PATH"
            or "DOTNET_STARTUP_HOOKS" or "DOTNET_STARTUP_HOOK"
            or "DOTNET_PROFILER" or "DOTNET_PROFILER_PATH"
            or "DOTNET_ADDITIONAL_DEPS" or "DOTNET_SHARED_STORE"
            or "CORECLR_ENABLE_PROFILING" or "CORECLR_PROFILER" or "CORECLR_PROFILER_PATH"
            or "CORECLR_PROFILER_PATH_32" or "CORECLR_PROFILER_PATH_64"
            or "DOTNET_DIAGNOSTICPORTS" or "DOTNET_DBGENABLEMINIDUMP"
            or "DOTNET_DBGMINIDUMPNAME" or "COMPLUS_DBGENABLEMINIDUMP"
            or "COMPLUS_DBGMINIDUMPNAME" or "DOTNET_ROOT"
            or "JAVA_TOOL_OPTIONS" or "_JAVA_OPTIONS" or "JDK_JAVA_OPTIONS"
            or "CLASSPATH" or "PYTHONPATH" or "PYTHONSTARTUP" or "PYTHONHOME"
            or "PYTHONINSPECT" or "NODE_OPTIONS" or "NODE_PATH" or "RUBYOPT" or "RUBYLIB"
            or "PERL5OPT" or "PERL5LIB" or "BASH_ENV" or "ENV" or "ZDOTDIR"
            or "SHELLOPTS" or "BASHOPTS" or "PROMPT_COMMAND" or "PS4"
            or "TMPDIR" or "TEMP" or "TMP")
        {
            return true;
        }

        return upper.StartsWith("DOTNET_", StringComparison.Ordinal)
            || upper.StartsWith("COMPLUS_", StringComparison.Ordinal)
            || upper.StartsWith("CORECLR_", StringComparison.Ordinal)
            || upper.StartsWith("LD_", StringComparison.Ordinal)
            || upper.StartsWith("DYLD_", StringComparison.Ordinal);
    }

    private static string? ValidateHooks(IReadOnlyList<LaunchHook>? hooks, string label)
    {
        if (hooks is null)
            return null;
        if (hooks.Count > MaxHooks)
            return $"{label} hooks exceed the bound";
        foreach (var hook in hooks)
        {
            if (hook is null)
                return $"{label} hook is missing";
            if (!IsBoundedText(hook.Label, MaxKindLength))
                return $"{label} hook label is invalid";
            if (!IsBoundedText(hook.Executable, MaxPathLength))
                return $"{label} hook executable is invalid";
            if (!IsBoundedText(hook.WorkingArea, MaxPathLength))
                return $"{label} hook working area is invalid";
            if (ValidateArguments(hook.Arguments, $"{label} hook arguments") is { } argsError)
                return argsError;
            if (ValidateAreas(hook.Areas, $"{label} hook areas") is { } areasError)
                return areasError;
            if (ValidateEnvironment(hook.Environment, $"{label} hook environment") is { } envError)
                return envError;
        }
        return null;
    }

    private static bool IsValidToken(string? value, int maxBytes) =>
        GuestHostReplyCodec.IsValidToken(value, maxBytes);

    private static string? EnsureSerializedSize<T>(T value, int maxBytes, string label)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, GuestJson.Options);
            if (bytes.Length > maxBytes)
                return $"{label} exceeds the bounded size";
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return $"{label} could not be serialized";
        }
        return null;
    }
}
