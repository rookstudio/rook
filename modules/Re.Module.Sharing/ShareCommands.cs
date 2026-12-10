using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Sharing;

/// <summary>The shared-profile use cases exposed to the `rl share` surface.</summary>
public interface IShareOperations : IProductOperations;

/// <summary>Lists every owned and followed shared profile.</summary>
[Command("re.product/share.list", Summary = "List shared game profiles",
    PayloadType = "LauncherShareProfileList",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl share list", "rl --json share list" })]
public sealed class ShareListCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareListInput>(service, "share.list");

/// <summary>Input for the profile list.</summary>
public sealed record ShareListInput();

/// <summary>Lists local instances and profiles the installed games can export.</summary>
[Command("re.product/share.targets", Summary = "List local targets a shared profile can capture",
    PayloadType = "LauncherShareTargetList",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl share targets" })]
public sealed class ShareTargetsCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareTargetsInput>(service, "share.targets");

/// <summary>Input for the target list.</summary>
public sealed record ShareTargetsInput();

/// <summary>Shows one shared profile's revision, local target and feed state.</summary>
[Command("re.product/share.show", Summary = "Show one shared profile",
    PayloadType = "LauncherShareProfileView",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl share show Coop" })]
public sealed class ShareShowCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareShowInput>(service, "share.show");

/// <summary>Input for the profile detail read.</summary>
public sealed record ShareShowInput(
    [property: Argument("profile", help: "Profile name or id.")] string Profile);

/// <summary>Captures a local game target into a shared profile.</summary>
[Command("re.product/share.create", Summary = "Create a shared game profile from a local target",
    PayloadType = "LauncherShareProfileView",
    Description =
        "Reads one local instance, mod profile or load order and records a portable profile. "
        + "Nothing is uploaded; the code is produced by 'rl share code' or written by "
        + "'rl share publish'. User-owned configs are included only with --include-user-files.",
    Examples = new[]
    {
        "rl share create MyInstance --game eco:example --name Coop",
        "rl share targets",
        "rl share create default --game eco:example --name Vikings --include-user-files",
    })]
public sealed class ShareCreateCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareCreateInput>(service, "share.create");

/// <summary>Input for capture.</summary>
public sealed record ShareCreateInput(
    [property: Argument("target", help:
        "Local instance id, profile name or load-order name; see 'rl share targets'.")]
    string Target,
    [property: Option("--game", help:
        "Game module id, e.g. eco:example. Omit when the target id is unique across games.")]
    string? Game = null,
    [property: Option("--name", help: "Profile name shown to other players.")]
    string? Name = null,
    [property: Option("--description", help: "A short description for the profile.")]
    string? Description = null,
    [property: Option("--author", help: "The name to show as the profile's author.")]
    string? Author = null,
    [property: Flag("--include-user-files", help:
        "Include user-owned configs or other small files the adapter can share. Off by default.")]
    bool IncludeUserFiles = false);

/// <summary>Prints or writes the one-line code for an owned profile.</summary>
[Command("re.product/share.code", Summary = "Print a shared profile's transfer code",
    PayloadType = "LauncherShareCodeView",
    Execution = CommandExecution.ReadOnly,
    Description =
        "The code is self-contained and immutable. Send it through any chat or write it to a "
        + ".rlshare file with --out. A file or URL also works as a feed for '--follow'. When "
        + "stdout is redirected and --out is omitted, stdout carries only the bare code and the "
        + "metadata goes to stderr; '--out -' does the same on a terminal.",
    Examples = new[]
    {
        "rl share code Coop",
        "rl share code Coop --out Coop.rlshare",
        "rl share code Coop --out - > Coop.rlshare",
    })]
public sealed class ShareCodeCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareCodeInput>(service, "share.code");

/// <summary>Input for code output.</summary>
public sealed record ShareCodeInput(
    [property: Argument("profile", help: "Profile name or id.")] string Profile,
    [property: Option("--out", help:
        "Write the code to this file instead of only printing it. '-' writes the bare code to "
        + "stdout.",
        Control = ParamControl.File)]
    string? Out = null);

/// <summary>Previews a code, file, folder or URL without writing anything.</summary>
[Command("re.product/share.preview", Summary = "Preview importing a shared profile",
    PayloadType = "LauncherSharePreviewView",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Decodes and verifies the profile, inspects what its game adapter would do, and lists "
        + "every outside source, per-file row and byte count. It writes nothing and downloads "
        + "nothing. --only/--skip bind the selection into the plan id that 'rl share import "
        + "--expect-plan' can require.",
    Examples = new[]
    {
        "rl share preview RLSHARE1:...",
        "rl share preview Coop.rlshare",
        "rl share preview https://example.invalid/coop.rlshare",
    })]
public sealed class SharePreviewCommand(IShareOperations service)
    : ProductCommand<IShareOperations, SharePreviewInput>(service, "share.preview");

/// <summary>Input for preview.</summary>
public sealed record SharePreviewInput(
    [property: Argument("code", help: "A share code, a .rlshare file, a folder or an http(s) URL.")]
    string Code,
    [property: Flag("--replace", help:
        "Preview with the replacement consent an import would use; it participates in the plan id.")]
    bool Replace = false,
    [property: Option("--only", help:
        "Comma-separated content entry ids to include. The selection participates in the plan id.")]
    string? Only = null,
    [property: Option("--skip", help:
        "Comma-separated content entry ids to leave out. Cannot be combined with --only.")]
    string? Skip = null);

/// <summary>Imports a shared profile and materializes its exact build.</summary>
[Command("re.product/share.import", Summary = "Import a shared game profile",
    PayloadType = "LauncherShareImportView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Materializes the profile through the game module's own installer. Requires --yes for "
        + "local writes and the exact source prefixes the profile declares. With --follow from a "
        + "file, folder or URL, later revisions can be applied by 'rl share sync'. Pass the plan id "
        + "from 'rl share preview' with --expect-plan to refuse a source that changed in between.",
    Examples = new[]
    {
        "rl share import RLSHARE1:... --yes --allow-sources all",
        "rl share import Coop.rlshare --yes --allow-sources all --follow",
        "rl share import https://example.invalid/coop.rlshare --yes --allow-sources all --follow --auto-apply",
    })]
public sealed class ShareImportCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareImportInput>(service, "share.import");

/// <summary>Input for import.</summary>
public sealed record ShareImportInput(
    [property: Argument("code", help: "A share code, a .rlshare file, a folder or an http(s) URL.")]
    string Code,
    [property: Option("--name", help: "Local display name; defaults to the profile's own name.")]
    string? Name = null,
    [property: Flag("--follow", help:
        "Track the file, folder or URL for newer revisions. Refused for a one-shot code.")]
    bool Follow = false,
    [property: Flag("--auto-apply", help:
        "With --follow, let the background timer apply newer revisions without asking. Off by "
        + "default; local edits still stop an automatic apply.")]
    bool AutoApply = false,
    [property: Option("--allow-sources", help:
        "Comma-separated source prefixes exactly as 'rl share preview' printed them, or 'all'. "
        + "Downloads are refused without it; a prefix added by a later revision needs a new grant.",
        Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Option("--expect-plan", help:
        "Refuse unless the import plan still matches this id from 'rl share preview'.")]
    string? ExpectPlan = null,
    [property: Option("--expect-revision", help:
        "Refuse unless the decoded document still has this revision id.")]
    string? ExpectRevision = null,
    [property: Flag("--yes", help: "Confirm creating and writing the local game target.",
        Effect = ParamEffect.Write)]
    bool Yes = false,
    [property: Flag("--force", help:
        "Apply despite local edits or an older revision for this run only; later syncs do not "
        + "inherit it.", Effect = ParamEffect.Write)]
    bool Force = false,
    [property: Flag("--allow-user-data", help:
        "Allow the profile to place files under user-owned data paths.",
        Effect = ParamEffect.Write)]
    bool AllowUserData = false,
    [property: Flag("--replace", help: "Allow replacing files that already exist.",
        Effect = ParamEffect.Write)]
    bool Replace = false,
    [property: Option("--only", help:
        "Comma-separated content entry ids to include from the manifest. Use 'rl share preview' "
        + "to list them.")]
    string? Only = null,
    [property: Option("--skip", help:
        "Comma-separated content entry ids to leave out of the manifest. Cannot be combined "
        + "with --only.")]
    string? Skip = null);

/// <summary>Checks or applies the newest revision of one followed profile.</summary>
[Command("re.product/share.update", Summary = "Check or apply a followed profile's next revision",
    PayloadType = "LauncherShareCheckView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Without --check this reads the feed and applies a newer revision using the consent "
        + "recorded at follow time. Local edits stop an automatic apply unless --force is passed "
        + "for this run.",
    Examples = new[]
    {
        "rl share update Coop --check",
        "rl share update Coop",
    })]
public sealed class ShareUpdateCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareUpdateInput>(service, "share.update");

/// <summary>Input for one-profile update.</summary>
public sealed record ShareUpdateInput(
    [property: Argument("profile", help: "Profile name or id.")] string Profile,
    [property: Flag("--check", help:
        "Only read the feed and report the relative state; exit 0 when the check completed, "
        + "1 only when the feed could not be read.")]
    bool Check = false,
    [property: Flag("--force", help:
        "Apply despite local edits or a feed rollback for this run only.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Checks and applies every tracked profile in one run.</summary>
[Command("re.product/share.sync", Summary = "Keep every tracked shared profile current",
    PayloadType = "LauncherShareSyncView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Reads each tracked feed, applies newer revisions under the consent recorded at follow "
        + "time, and reports per-profile outcomes. This is the explicit manual run, so it applies "
        + "every tracked profile; the background timer applies only profiles with auto-apply on. "
        + "A failed profile keeps its previous generation. The desktop shell runs "
        + "'share sync --check' when its page opens.",
    Examples = new[]
    {
        "rl share sync",
        "rl share sync --check",
        "rl share sync Coop --force",
    })]
public sealed class ShareSyncCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareSyncInput>(service, "share.sync");

/// <summary>Input for a synchronisation run.</summary>
public sealed record ShareSyncInput(
    [property: Argument("profile", required: false, help:
        "Optional profile name or id; defaults to every tracked profile.")]
    string? Profile = null,
    [property: Flag("--check", help:
        "Only report what would change; write nothing. Exit 0 when every feed was read, "
        + "1 only when a feed could not be read.")]
    bool Check = false,
    [property: Flag("--force", help:
        "Apply despite local edits or a feed rollback for this run only.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Turns background auto-apply on or off for one followed profile.</summary>
[Command("re.product/share.policy", Summary = "Set a followed profile's auto-apply policy",
    PayloadType = "LauncherShareProfileView",
    Execution = CommandExecution.Standard,
    Description =
        "Following a feed checks it but never writes a newer revision unless auto-apply is on "
        + "for that profile. The timer always reports the newer revision either way; local edits "
        + "still stop an automatic apply.",
    Examples = new[]
    {
        "rl share policy Coop --auto-apply",
        "rl share policy Coop --no-auto-apply",
    })]
public sealed class SharePolicyCommand(IShareOperations service)
    : ProductCommand<IShareOperations, SharePolicyInput>(service, "share.policy");

/// <summary>Input for the auto-apply policy.</summary>
public sealed record SharePolicyInput(
    [property: Argument("profile", help: "Followed profile name or id.")] string Profile,
    [property: Flag("--auto-apply", help:
        "Allow the background timer to apply newer revisions without a person running an update.",
        Effect = ParamEffect.Write)]
    bool AutoApply = false,
    [property: Flag("--no-auto-apply", help:
        "Keep checking the feed but never apply automatically.", Effect = ParamEffect.Write)]
    bool NoAutoApply = false);

/// <summary>Restores a generation that was already applied on this machine.</summary>
[Command("re.product/share.rollback", Summary = "Restore an earlier applied shared-profile revision",
    PayloadType = "LauncherShareRollbackView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Restores a locally stored generation without reading the feed. The default is the "
        + "previous distinct generation; name one with --revision. Rollback turns auto-apply off "
        + "so the next background check does not immediately undo it.",
    Examples = new[]
    {
        "rl share rollback Coop --yes",
        "rl share rollback Coop --revision 3 --yes",
    })]
public sealed class ShareRollbackCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareRollbackInput>(service, "share.rollback");

/// <summary>Input for rollback.</summary>
public sealed record ShareRollbackInput(
    [property: Argument("profile", help: "Followed profile name or id.")] string Profile,
    [property: Option("--revision", help:
        "The stored revision to restore. Omit for the previous distinct generation.")]
    int? Revision = null,
    [property: Flag("--yes", help: "Confirm rewriting the local target.",
        Effect = ParamEffect.Write)]
    bool Yes = false,
    [property: Flag("--force", help:
        "Pass the adapter's one-shot force flag while restoring this generation.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Publishes an owned profile's newest code to a file or folder.</summary>
[Command("re.product/share.publish", Summary = "Publish a shared profile's code to a feed",
    PayloadType = "LauncherSharePublishView",
    Description =
        "Captures the current local target first when its fingerprint changed, then writes the "
        + "code atomically into a folder (as <name>.rlshare) or to one file. A cloud-synced "
        + "folder or a static web root is then the transport; the launcher needs no server of its "
        + "own.",
    Examples = new[]
    {
        "rl share publish Coop --to ~/Sync/rl-profiles",
        "rl share publish Coop --to ~/public_html/coop.rlshare",
    })]
public sealed class SharePublishCommand(IShareOperations service)
    : ProductCommand<IShareOperations, SharePublishInput>(service, "share.publish");

/// <summary>Input for publication.</summary>
public sealed record SharePublishInput(
    [property: Argument("profile", help: "Owned profile name or id.")] string Profile,
    [property: Option("--to", required: true, help: "A destination file or folder.")] string To);

/// <summary>Re-captures an owned profile's local target and increments its revision.</summary>
[Command("re.product/share.refresh", Summary = "Refresh an owned profile from its local target",
    PayloadType = "LauncherShareProfileView",
    Description =
        "Reads the local instance/profile again, increments the revision and stores the new "
        + "generation. Publish it afterwards so followers see it.",
    Examples = new[]
    {
        "rl share refresh Coop",
        "rl share publish Coop --to ~/Sync/rl-profiles",
    })]
public sealed class ShareRefreshCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareRefreshInput>(service, "share.refresh");

/// <summary>Input for refresh.</summary>
public sealed record ShareRefreshInput(
    [property: Argument("profile", help: "Owned profile name or id.")] string Profile);

/// <summary>Deletes a durable sharing record, never the local game target.</summary>
[Command("re.product/share.remove", Summary = "Remove a shared profile record",
    Description =
        "Forgets the profile on this machine. The imported instance or game profile is left "
        + "untouched; use the game's own delete command to remove it.",
    Examples = new[] { "rl share remove Coop --yes" })]
public sealed class ShareRemoveCommand(IShareOperations service)
    : ProductCommand<IShareOperations, ShareRemoveInput>(service, "share.remove");

/// <summary>Input for removal.</summary>
public sealed record ShareRemoveInput(
    [property: Argument("profile", help: "Profile name or id.")] string Profile,
    [property: Flag("--yes", help: "Confirm forgetting the sharing record.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Registers every share command on a plugin.</summary>
public static class ShareCommandRegistration
{
    /// <summary>Adds the complete <c>rl share</c> surface.</summary>
    public static void AddShareCommands(this IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddCommand<ShareListCommand, ShareListInput, ProductCommandResult>();
        builder.AddCommand<ShareTargetsCommand, ShareTargetsInput, ProductCommandResult>();
        builder.AddCommand<ShareShowCommand, ShareShowInput, ProductCommandResult>();
        builder.AddCommand<ShareCreateCommand, ShareCreateInput, ProductCommandResult>();
        builder.AddCommand<ShareCodeCommand, ShareCodeInput, ProductCommandResult>();
        builder.AddCommand<SharePreviewCommand, SharePreviewInput, ProductCommandResult>();
        builder.AddCommand<ShareImportCommand, ShareImportInput, ProductCommandResult>();
        builder.AddCommand<ShareUpdateCommand, ShareUpdateInput, ProductCommandResult>();
        builder.AddCommand<ShareSyncCommand, ShareSyncInput, ProductCommandResult>();
        builder.AddCommand<SharePolicyCommand, SharePolicyInput, ProductCommandResult>();
        builder.AddCommand<ShareRollbackCommand, ShareRollbackInput, ProductCommandResult>();
        builder.AddCommand<SharePublishCommand, SharePublishInput, ProductCommandResult>();
        builder.AddCommand<ShareRefreshCommand, ShareRefreshInput, ProductCommandResult>();
        builder.AddCommand<ShareRemoveCommand, ShareRemoveInput, ProductCommandResult>();
    }
}
