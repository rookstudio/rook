using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;

namespace Re.Cli.App;

[Command("re.platform/content.status", Summary = "Show an instance's deployed file state",
    PayloadType = "ContentDeploymentState",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Reads the instance's ownership record and roots: deployed, modified, missing, untracked "
        + "and game-owned files, conflicts and the current revision. It never writes.",
    Examples = new[] { "rl content status --instance main --json" })]
internal sealed class ContentStatusCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentStatusInput>(service, "content.status");

internal sealed record ContentStatusInput(
    [property: Option("--game", help: "Game whose deployment to read; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose deployed files to read.")]
    string? Instance = null);

[Command("re.platform/content.diff", Summary = "Show the file operations a deploy would perform",
    PayloadType = "ContentDeploymentPlan",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Plans backups, links, writes, unlinks and conflicts without writing, and returns the "
        + "plan hash that `content deploy --plan-hash` binds. It never fetches.",
    Examples = new[] { "rl content diff --instance main --method copy" })]
internal sealed class ContentDiffCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentDiffInput>(service, "content.diff");

internal sealed record ContentDiffInput(
    [property: Option("--game", help: "Game whose planner to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose files to plan.")]
    string? Instance = null,
    [property: Option("--method", help: "auto, hardlink, symlink or copy.")]
    string Method = ContentDeploymentMethods.Auto);

[Command("re.platform/content.deploy", Summary = "Apply an instance's desired deployed files",
    PayloadType = "ContentDeploymentResult",
    Execution = CommandExecution.LongRunning,
    Preflight = "re.platform/content.diff",
    Description =
        "Links or copies the game's desired files, backs up anything it displaces and never "
        + "deletes a user edit without a backup. Refuses without --yes; --plan-hash pins the plan.",
    Examples = new[]
    {
        "rl content deploy --instance main --yes",
        "rl content deploy --instance main --plan-hash <hash> --yes",
    })]
internal sealed class ContentDeployCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentDeployInput>(service, "content.deploy");

internal sealed record ContentDeployInput(
    [property: Option("--game", help: "Game whose deployment to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that receives the desired files.")]
    string? Instance = null,
    [property: Option("--method", help: "auto, hardlink, symlink or copy.")]
    string Method = ContentDeploymentMethods.Auto,
    [property: Option("--plan-hash", help: "Apply only if the plan still has this hash.")]
    string? PlanHash = null,
    [property: Flag("--yes", help: "Confirm writing the instance's deployed files.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

[Command("re.platform/content.verify", Summary = "Verify an instance's deployed files",
    PayloadType = "LauncherContentDeploymentVerification",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Re-hashes every recorded target and reports missing, modified, conflict or unhashable "
        + "rows as findings. Untracked files are ignored; it never writes.",
    Examples = new[] { "rl content verify --instance main --json" })]
internal sealed class ContentVerifyCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentVerifyInput>(service, "content.verify");

internal sealed record ContentVerifyInput(
    [property: Option("--game", help: "Game whose deployment to verify; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance to verify.")]
    string? Instance = null);

[Command("re.platform/content.purge", Summary = "Remove an instance's deployed files",
    PayloadType = "ContentDeploymentResult",
    Execution = CommandExecution.LongRunning,
    Description =
        "Removes only files the ownership record names and restores displaced backups; a "
        + "modified target is backed up, never deleted in place. Refuses without --yes.",
    Examples = new[]
    {
        "rl content purge --instance main --yes",
        "rl content purge --instance main --force --yes",
    })]
internal sealed class ContentPurgeCommand(IContentOperations service)
    : ProductCommand<IContentOperations, ContentPurgeInput>(service, "content.purge");

internal sealed record ContentPurgeInput(
    [property: Option("--game", help: "Game whose deployment to purge; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose deployed files to remove.")]
    string? Instance = null,
    [property: Flag("--force", help: "Also back up targets the normal purge leaves alone.",
        Effect = ParamEffect.Write)]
    bool Force = false,
    [property: Flag("--yes", help: "Confirm removing deployed files and restoring backups.",
        Effect = ParamEffect.Write)]
    bool Yes = false);
