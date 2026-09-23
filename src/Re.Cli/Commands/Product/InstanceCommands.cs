using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Creates a named Minecraft instance.</summary>
[Command("re.product/instance.create", Summary = "Create a named Minecraft instance")]
public sealed class InstanceCreateCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceCreateInput>(service, "instance.create");

/// <summary>Input for creating an instance.</summary>
public sealed record InstanceCreateInput(
    [property: Argument("name")] string Name,
    [property: Option("--game-version", required: true)] string Version,
    [property: Option("--loader")] string? Loader = null,
    [property: Option("--loader-version")] string? LoaderVersion = null,
    [property: Option("--account"), Completer(typeof(AccountCompleter))] string? Account = null);

/// <summary>Lists named instances.</summary>
[Command("re.product/instance.list", Summary = "List Minecraft instances")]
public sealed class InstanceListCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceListInput>(service, "instance.list");

/// <summary>Input for instance listing.</summary>
public sealed record InstanceListInput();

/// <summary>Shows a named instance.</summary>
[Command("re.product/instance.show", Summary = "Show a Minecraft instance")]
public sealed class InstanceShowCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceShowInput>(service, "instance.show");

/// <summary>Input for showing an instance.</summary>
public sealed record InstanceShowInput([property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance);

/// <summary>Selects the instance used by default.</summary>
[Command("re.product/instance.use", Summary = "Select the default Minecraft instance")]
public sealed class InstanceUseCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceUseInput>(service, "instance.use");

/// <summary>Input for selecting an instance.</summary>
public sealed record InstanceUseInput([property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance);

/// <summary>Renames a named instance.</summary>
[Command("re.product/instance.rename", Summary = "Rename a Minecraft instance")]
public sealed class InstanceRenameCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceRenameInput>(service, "instance.rename");

/// <summary>Input for renaming an instance.</summary>
public sealed record InstanceRenameInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance,
    [property: Argument("name")] string Name);

/// <summary>Deletes a named instance.</summary>
[Command("re.product/instance.delete", Summary = "Delete a Minecraft instance")]
public sealed class InstanceDeleteCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceDeleteInput>(service, "instance.delete");

/// <summary>Input for deleting an instance.</summary>
public sealed record InstanceDeleteInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance,
    [property: Flag("--yes")] bool Confirmed);

/// <summary>Builds an instance operation plan without applying effects.</summary>
[Command("re.product/instance.plan", Summary = "Show the changes needed by an instance")]
public sealed class InstancePlanCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstancePlanInput>(service, "instance.plan");

/// <summary>Input for planning an instance.</summary>
public sealed record InstancePlanInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance);

/// <summary>Installs or updates an instance from its desired state.</summary>
[Command("re.product/instance.install", Summary = "Install a Minecraft instance")]
public sealed class InstanceInstallCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceInstallInput>(service, "instance.install");

/// <summary>Input for installing an instance.</summary>
public sealed record InstanceInstallInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance,
    [property: Option("--allow-sources")] string? AllowSources = null);

/// <summary>Launches a named instance through the application launch pipeline.</summary>
[Command("re.product/instance.launch", Summary = "Launch a Minecraft instance")]
public sealed class InstanceLaunchCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceLaunchInput>(service, "instance.launch");

/// <summary>Input for launching an instance.</summary>
public sealed record InstanceLaunchInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance,
    [property: Option("--account"), Completer(typeof(AccountCompleter))] string? Account = null,
    [property: Flag("--allow-launch")] bool AllowLaunch = false);

/// <summary>Repairs managed state without overwriting user-owned data.</summary>
[Command("re.product/instance.repair", Summary = "Repair a Minecraft instance")]
public sealed class InstanceRepairCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceRepairInput>(service, "instance.repair");

/// <summary>Input for repairing an instance.</summary>
public sealed record InstanceRepairInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance,
    [property: Option("--allow-sources")] string? AllowSources = null);

/// <summary>Configures an instance's launch settings — memory, window size, fullscreen and the
/// server to auto-join — without touching its game version, loader or account.</summary>
[Command("re.product/instance.configure", Summary = "Configure instance launch settings")]
public sealed class InstanceConfigureCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, InstanceConfigureInput>(service, "instance.configure");

/// <summary>Input for configuring launch settings. Every value is optional and leaves the current
/// setting untouched when omitted, so a change to one knob does not reset the others. Memory is in
/// MiB and the window in pixels; <c>--fullscreen</c> and <c>--windowed</c> set the mode explicitly,
/// and an empty <c>--server</c> clears the auto-join address. <c>--jvm-args</c> is a whitespace-
/// separated list of whole JVM argument tokens and <c>--env</c> a comma-separated list of
/// <c>NAME=VALUE</c> pairs; each replaces the whole set, and an empty string clears it. Because the
/// CLI has no repeatable option, values passed through <c>--env</c> cannot themselves contain a
/// comma. <c>--pre-launch</c> and <c>--post-exit</c> set shell commands run around the game as
/// declared, journalled kernel steps; an empty string clears the hook.</summary>
public sealed record InstanceConfigureInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string Instance,
    [property: Option("--min-memory")] int? MinMemoryMiB = null,
    [property: Option("--max-memory")] int? MaxMemoryMiB = null,
    [property: Option("--width")] int? Width = null,
    [property: Option("--height")] int? Height = null,
    [property: Option("--server")] string? Server = null,
    [property: Option("--port")] int? Port = null,
    [property: Flag("--fullscreen")] bool Fullscreen = false,
    [property: Flag("--windowed")] bool Windowed = false,
    [property: Option("--jvm-args")] string? JvmArgs = null,
    [property: Option("--env")] string? Env = null,
    [property: Option("--pre-launch")] string? PreLaunch = null,
    [property: Option("--post-exit")] string? PostExit = null);

/// <summary>Adds all instance commands to a plugin.</summary>
public static class InstanceCommandRegistration
{
    /// <summary>Registers instance commands.</summary>
    public static void AddInstanceCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<InstanceCreateCommand, InstanceCreateInput, ProductCommandResult>();
        builder.AddCommand<InstanceListCommand, InstanceListInput, ProductCommandResult>();
        builder.AddCommand<InstanceShowCommand, InstanceShowInput, ProductCommandResult>();
        builder.AddCommand<InstanceUseCommand, InstanceUseInput, ProductCommandResult>();
        builder.AddCommand<InstanceRenameCommand, InstanceRenameInput, ProductCommandResult>();
        builder.AddCommand<InstanceDeleteCommand, InstanceDeleteInput, ProductCommandResult>();
        builder.AddCommand<InstancePlanCommand, InstancePlanInput, ProductCommandResult>();
        builder.AddCommand<InstanceInstallCommand, InstanceInstallInput, ProductCommandResult>();
        builder.AddCommand<InstanceLaunchCommand, InstanceLaunchInput, ProductCommandResult>();
        builder.AddCommand<InstanceRepairCommand, InstanceRepairInput, ProductCommandResult>();
        builder.AddCommand<InstanceConfigureCommand, InstanceConfigureInput, ProductCommandResult>();
    }
}
