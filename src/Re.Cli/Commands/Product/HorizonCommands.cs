using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Horizon use cases exposed to the separate <c>rl horizon</c> surface.</summary>
public interface IHorizonOperations : IProductOperations;

/// <summary>A read-only listing of Horizon instances for Tab completion. The surface layer reads
/// the launcher; the completer stays a thin filter.</summary>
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

/// <summary>Shows the launcher, account and selected-instance status a Horizon player starts from.</summary>
[Command("re.product/horizon.status", Summary = "Show Horizon launcher status",
    Examples = new[] { "rl horizon status" })]
public sealed class HorizonStatusCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonStatusInput>(service, "horizon.status");

/// <summary>Input for Horizon status.</summary>
public sealed record HorizonStatusInput();

/// <summary>Lists the instances Horizon itself manages.</summary>
[Command("re.product/horizon.instances", Summary = "List Horizon instances",
    Examples = new[] { "rl horizon instances" })]
public sealed class HorizonInstancesCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonInstancesInput>(service, "horizon.instances");

/// <summary>Input for the Horizon instance listing.</summary>
public sealed record HorizonInstancesInput();

/// <summary>Shows one Horizon instance.</summary>
[Command("re.product/horizon.show", Summary = "Show a Horizon instance",
    Examples = new[] { "rl horizon show MyInstance" })]
public sealed class HorizonShowCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonShowInput>(service, "horizon.show");

/// <summary>Input for showing one Horizon instance.</summary>
public sealed record HorizonShowInput(
    [property: Argument("instance", help: "The Horizon instance id or name (Tab-completes)."),
        Completer(typeof(HorizonInstanceCompleter))]
    string Instance);

/// <summary>Describes or starts the installed Horizon game binary directly.</summary>
[Command("re.product/horizon.play", Summary = "Play a Horizon instance",
    Description =
        "Describe the installed game process by default; pass --allow-launch to start "
        + "horizon-client directly. Authentication comes from the selected Microsoft account in "
        + "rl, or from Horizon's session helper; Horizon's launcher does not start the game.",
    Examples = new[] { "rl horizon play", "rl horizon play MyInstance --allow-launch" })]
public sealed class HorizonPlayCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonPlayInput>(service, "horizon.play");

/// <summary>Input for Horizon Play.</summary>
public sealed record HorizonPlayInput(
    [property: Argument("instance", required: false, help:
        "The Horizon instance id or name; defaults to the selected Horizon instance."),
        Completer(typeof(HorizonInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--allow-launch", help:
        "Actually start the installed Horizon game; without it the command describes the process "
        + "it would start.")]
    bool AllowLaunch = false);

/// <summary>Lists installed Horizon builds, or every published build with <c>--available</c>.</summary>
[Command("re.product/horizon.versions", Summary = "List Horizon versions",
    Examples = new[] { "rl horizon versions", "rl horizon versions --available" })]
public sealed class HorizonVersionsCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonVersionsInput>(service, "horizon.versions");

/// <summary>Input for Horizon version listing.</summary>
public sealed record HorizonVersionsInput(
    [property: Flag("--available", help:
        "Ask the launcher for every published build, not only the installed ones. This reaches "
        + "Horizon's release source.")]
    bool Available = false);

/// <summary>Lists the Microsoft accounts Horizon has signed in, without reading tokens.</summary>
[Command("re.product/horizon.accounts", Summary = "List Horizon accounts",
    Examples = new[] { "rl horizon accounts" })]
public sealed class HorizonAccountsCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonAccountsInput>(service, "horizon.accounts");

/// <summary>Input for Horizon account listing.</summary>
public sealed record HorizonAccountsInput();

/// <summary>Lists the content Horizon's browser installed in one instance.</summary>
[Command("re.product/horizon.mods", Summary = "List Horizon instance mods",
    Examples = new[] { "rl horizon mods", "rl horizon mods MyInstance" })]
public sealed class HorizonModsCommand(IHorizonOperations service)
    : ProductCommand<IHorizonOperations, HorizonModsInput>(service, "horizon.mods");

/// <summary>Input for the Horizon mod listing.</summary>
public sealed record HorizonModsInput(
    [property: Argument("instance", required: false, help:
        "The Horizon instance id or name; defaults to the launcher's selected instance."),
        Completer(typeof(HorizonInstanceCompleter))]
    string? Instance = null);

/// <summary>Adds the separate Horizon product commands to a plugin.</summary>
public static class HorizonCommandRegistration
{
    /// <summary>Registers every read-only command and the consented Play path.</summary>
    public static void AddHorizonCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<HorizonStatusCommand, HorizonStatusInput, ProductCommandResult>();
        builder.AddCommand<HorizonInstancesCommand, HorizonInstancesInput, ProductCommandResult>();
        builder.AddCommand<HorizonShowCommand, HorizonShowInput, ProductCommandResult>();
        builder.AddCommand<HorizonPlayCommand, HorizonPlayInput, ProductCommandResult>();
        builder.AddCommand<HorizonVersionsCommand, HorizonVersionsInput, ProductCommandResult>();
        builder.AddCommand<HorizonAccountsCommand, HorizonAccountsInput, ProductCommandResult>();
        builder.AddCommand<HorizonModsCommand, HorizonModsInput, ProductCommandResult>();
    }
}
