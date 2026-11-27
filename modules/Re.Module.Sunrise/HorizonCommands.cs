using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Horizon use cases exposed to the separate <c>rl sunrise</c> surface.</summary>
public interface IHorizonOperations : IProductOperations;

/// <summary>A read-only listing of Horizon instances for Tab completion. The surface layer reads
/// the local instance state; the completer stays a thin filter.</summary>
public interface IHorizonInstanceListing
{
    /// <summary>Every Horizon instance as an id and a human description.</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Completes a Horizon instance id or name without touching the Minecraft instance store.</summary>
public sealed class HorizonInstanceCompleter(IHorizonInstanceListing listing) : ICompletionSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request,
        CancellationToken ct)
    {
        var all = await listing.ListAsync(ct).ConfigureAwait(false);
        return
        [
            .. all.Where(candidate => candidate.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
    }
}

/// <summary>Shows the local installation, account and selected-instance status.</summary>
[Command("re.product/sunrise.status", Summary = "Show Sunrise installation status",
    Examples = new[] { "rl sunrise status" })]
public sealed class HorizonStatusCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonStatusInput>(service, "horizon.status");

/// <summary>Input for Horizon status.</summary>
public sealed record HorizonStatusInput();

/// <summary>Lists the instances this launcher manages.</summary>
[Command("re.product/sunrise.instances", Summary = "List Sunrise instances",
    Examples = new[] { "rl sunrise instances" })]
public sealed class HorizonInstancesCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonInstancesInput>(service, "horizon.instances");

/// <summary>Input for the Horizon instance listing.</summary>
public sealed record HorizonInstancesInput();

/// <summary>Shows one Horizon instance.</summary>
[Command("re.product/sunrise.show", Summary = "Show a Sunrise instance",
    Examples = new[] { "rl sunrise show MyInstance" })]
public sealed class HorizonShowCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonShowInput>(service, "horizon.show");

/// <summary>Input for showing one Horizon instance.</summary>
public sealed record HorizonShowInput(
    [property: Argument("instance", help: "The Horizon instance id or name (Tab-completes)."),
        Completer(typeof(HorizonInstanceCompleter))]
    string Instance);

/// <summary>Describes or starts the installed Horizon game binary directly.</summary>
[Command("re.product/sunrise.play", Summary = "Play a Sunrise instance",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Describe the installed game process by default; pass --allow-launch to start "
        + "sunrise-client directly. A selected online account with a Mojang session supplies the "
        + "session; --offline uses an offline profile without any account.",
    Examples = new[]
    {
        "rl sunrise play",
        "rl sunrise play MyInstance --allow-launch",
        "rl sunrise play --offline --username Steve --allow-launch",
    })]
public sealed class HorizonPlayCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonPlayInput>(service, "horizon.play");

/// <summary>Input for Horizon Play.</summary>
public sealed record HorizonPlayInput(
    [property: Argument("instance", required: false, help:
        "The Sunrise instance id or name; defaults to the selected Sunrise instance."),
        Completer(typeof(HorizonInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--allow-launch", help:
        "Actually start the installed Sunrise game; without it the command describes the process "
        + "it would start.", Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Flag("--offline", help:
        "Start without a Microsoft session, using an offline profile.")]
    bool Offline = false,
    [property: Option("--username", help:
        "The offline player name; defaults to the selected offline account or Player.")]
    string? Username = null);

/// <summary>Downloads and installs a Horizon build directly from its published archive.</summary>
[Command("re.product/sunrise.install", Summary = "Install a Sunrise build",
    Execution = CommandExecution.LongRunning,
    Description =
        "Download the newest published Sunrise game build (or --build TAG), verify its SHA-256 "
        + "and install it without any separate launcher.",
    Examples = new[]
    {
        "rl sunrise install",
        "rl sunrise install --build dev-2026-11-24-f8aa80e",
    })]
public sealed class HorizonInstallCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonInstallInput>(service, "horizon.install");

/// <summary>Input for installing a Horizon build.</summary>
public sealed record HorizonInstallInput(
    [property: Option("--build", help:
        "The release tag to install; absent installs the newest published build.")]
    string? Version = null);

/// <summary>Prepares an installed build from Mojang's public files.</summary>
[Command("re.product/sunrise.prepare", Summary = "Prepare Sunrise resources",
    Execution = CommandExecution.LongRunning,
    Description =
        "Download Minecraft 26.3 metadata, jars, libraries and assets from Mojang, then run the "
        + "archive's sunrise-prepare tool. No separate launcher and no owner account are needed.",
    Examples = new[] { "rl sunrise prepare", "rl sunrise prepare --java-home /path/to/jdk-25" })]
public sealed class HorizonPrepareCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonPrepareInput>(service, "horizon.prepare");

/// <summary>Input for preparing a Horizon build.</summary>
public sealed record HorizonPrepareInput(
    [property: Option("--build", help:
        "The installed build to prepare; absent uses the selected one.")]
    string? Version = null,
    [property: Option("--java-home", help:
        "A Java 25+ home for the exporter; absent finds one or downloads a JDK.")]
    string? JavaHome = null);

/// <summary>Installs a build and prepares its resources in one step.</summary>
[Command("re.product/sunrise.setup", Summary = "Install and prepare Sunrise",
    Execution = CommandExecution.LongRunning,
    Description =
        "Download and verify the newest published Sunrise build (or --build TAG), then prepare "
        + "its resources from Mojang's public files. This is the shortest first-run path.",
    Examples = new[]
    {
        "rl sunrise setup",
        "rl sunrise setup --java-home /path/to/jdk-25",
    })]
public sealed class HorizonSetupCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonSetupInput>(service, "horizon.setup");

/// <summary>Input for the one-step install-and-prepare flow.</summary>
public sealed record HorizonSetupInput(
    [property: Option("--build", help:
        "The release tag to install; absent installs the newest published build.")]
    string? Version = null,
    [property: Option("--java-home", help:
        "A Java 25+ home for the exporter; absent finds one or downloads a JDK.")]
    string? JavaHome = null);

/// <summary>Creates a named Horizon game folder and selects it.</summary>
[Command("re.product/sunrise.create", Summary = "Create a Sunrise instance",
    Examples = new[] { "rl sunrise create Survival" })]
public sealed class HorizonCreateCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonCreateInput>(service, "horizon.create");

/// <summary>Input for creating a Horizon instance.</summary>
public sealed record HorizonCreateInput(
    [property: Argument("name", help: "The new instance's display name.")]
    string Name);

/// <summary>Copies a port/pack game folder into a launcher-owned Sunrise instance.</summary>
[Command("re.product/sunrise.import", Summary = "Import a ported/pack Sunrise folder",
    Execution = CommandExecution.LongRunning,
    Description =
        "Copy a port or pack game folder into the launcher's own instance root. The source launcher "
        + "data is never linked or modified; a conflict leaves no instance record.",
    Examples = new[] { "rl sunrise import Packed --from /path/to/game --kind pack" })]
public sealed class HorizonImportCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonImportInput>(service, "horizon.import");

/// <summary>Input for importing a port/pack folder.</summary>
public sealed record HorizonImportInput(
    [property: Argument("name")] string Name,
    [property: Option("--from", help: "Source game folder.", Effect = ParamEffect.Write, Control = ParamControl.Directory)]
    string From,
    [property: Option("--kind", help: "port or pack; defaults to pack.")]
    string? Kind = null);

/// <summary>Shows the installed Sunrise server entrypoint without starting it.</summary>
[Command("re.product/sunrise.server.command", Summary = "Show the Sunrise server command",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl sunrise server command" })]
public sealed class HorizonServerCommandCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonServerCommandInput>(
        service, "horizon.server.command");

/// <summary>Input for the Sunrise server preview.</summary>
public sealed record HorizonServerCommandInput();

/// <summary>Selects the instance Play uses by default.</summary>
[Command("re.product/sunrise.select", Summary = "Select a Sunrise instance",
    Examples = new[] { "rl sunrise select Survival" })]
public sealed class HorizonSelectCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonSelectInput>(service, "horizon.select");

/// <summary>Input for selecting a Horizon instance.</summary>
public sealed record HorizonSelectInput(
    [property: Argument("instance", help: "The instance id or name (Tab-completes)."),
        Completer(typeof(HorizonInstanceCompleter))]
    string Instance);

/// <summary>Removes an instance record; its game folder stays.</summary>
[Command("re.product/sunrise.remove", Summary = "Remove a Sunrise instance",
    Examples = new[] { "rl sunrise remove Survival" })]
public sealed class HorizonRemoveCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonRemoveInput>(service, "horizon.remove");

/// <summary>Input for removing a Horizon instance.</summary>
public sealed record HorizonRemoveInput(
    [property: Argument("instance", help: "The instance id or name (Tab-completes)."),
        Completer(typeof(HorizonInstanceCompleter))]
    string Instance);

/// <summary>Lists installed Horizon builds, or every published build with <c>--available</c>.</summary>
[Command("re.product/sunrise.versions", Summary = "List Sunrise versions",
    Examples = new[] { "rl sunrise versions", "rl sunrise versions --available" })]
public sealed class HorizonVersionsCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonVersionsInput>(service, "horizon.versions");

/// <summary>Input for Horizon version listing.</summary>
public sealed record HorizonVersionsInput(
    [property: Flag("--available", help:
        "Also list every published build from Horizon's release source.")]
    bool Available = false);

/// <summary>Lists the selected online account and whether a Mojang session is available.</summary>
[Command("re.product/sunrise.accounts", Summary = "Show the Sunrise Play session",
    Examples = new[] { "rl sunrise accounts" })]
public sealed class HorizonAccountsCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonAccountsInput>(service, "horizon.accounts");

/// <summary>Input for Horizon account listing.</summary>
public sealed record HorizonAccountsInput();

/// <summary>Lists local pack archives installed in one instance.</summary>
[Command("re.product/sunrise.packs", Summary = "List Sunrise pack archives",
    Examples = new[] { "rl sunrise packs", "rl sunrise packs MyInstance" })]
public sealed class HorizonPacksCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonPacksInput>(service, "horizon.packs");

/// <summary>Input for the local pack listing.</summary>
public sealed record HorizonPacksInput(
    [property: Argument("instance", required: false, help:
        "The Sunrise instance id or name; defaults to the selected instance."),
        Completer(typeof(HorizonInstanceCompleter))]
    string? Instance = null);

/// <summary>A pack archive found in a local instance.</summary>
public sealed record HorizonPackView(string Name, string Path, long Bytes);

/// <summary>Lists local content installed in one instance.</summary>
[Command("re.product/sunrise.mods", Summary = "List Sunrise instance mods",
    Examples = new[] { "rl sunrise mods", "rl sunrise mods MyInstance" })]
public sealed class HorizonModsCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonModsInput>(service, "horizon.mods");

/// <summary>Input for the Horizon mod listing.</summary>
public sealed record HorizonModsInput(
    [property: Argument("instance", required: false, help:
        "The Horizon instance id or name; defaults to the selected instance."),
        Completer(typeof(HorizonInstanceCompleter))]
    string? Instance = null);

/// <summary>Adds the separate Horizon product commands to a plugin.</summary>
public static class HorizonCommandRegistration
{
    /// <summary>Registers the local installation, instance and consented Play paths.</summary>
    public static void AddHorizonCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<HorizonStatusCommand, HorizonStatusInput, ProductCommandResult>();
        builder.AddCommand<HorizonInstancesCommand, HorizonInstancesInput, ProductCommandResult>();
        builder.AddCommand<HorizonShowCommand, HorizonShowInput, ProductCommandResult>();
        builder.AddCommand<HorizonPlayCommand, HorizonPlayInput, ProductCommandResult>();
        builder.AddCommand<HorizonInstallCommand, HorizonInstallInput, ProductCommandResult>();
        builder.AddCommand<HorizonPrepareCommand, HorizonPrepareInput, ProductCommandResult>();
        builder.AddCommand<HorizonSetupCommand, HorizonSetupInput, ProductCommandResult>();
        builder.AddCommand<HorizonCreateCommand, HorizonCreateInput, ProductCommandResult>();
        builder.AddCommand<HorizonImportCommand, HorizonImportInput, ProductCommandResult>();
        builder.AddCommand<HorizonServerCommandCommand, HorizonServerCommandInput, ProductCommandResult>();
        builder.AddCommand<HorizonSelectCommand, HorizonSelectInput, ProductCommandResult>();
        builder.AddCommand<HorizonRemoveCommand, HorizonRemoveInput, ProductCommandResult>();
        builder.AddCommand<HorizonVersionsCommand, HorizonVersionsInput, ProductCommandResult>();
        builder.AddCommand<HorizonAccountsCommand, HorizonAccountsInput, ProductCommandResult>();
        builder.AddCommand<HorizonModsCommand, HorizonModsInput, ProductCommandResult>();
        builder.AddCommand<HorizonPacksCommand, HorizonPacksInput, ProductCommandResult>();
    }
}
