using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Lists supported Minecraft and loader versions.</summary>
[Command("re.product/version.list", Summary = "List Minecraft and loader versions")]
public sealed class VersionListCommand(IVersionOperations service)
    : ProductCommand<IVersionOperations, VersionListInput>(service, "version.list");

/// <summary>Input for version listing.</summary>
public sealed record VersionListInput(
    [property: Option("--loader")] string? Loader = null,
    [property: Flag("--unsupported")] bool IncludeUnsupported = false);

/// <summary>Shows one Minecraft or loader version.</summary>
[Command("re.product/version.show", Summary = "Show a Minecraft or loader version")]
public sealed class VersionShowCommand(IVersionOperations service)
    : ProductCommand<IVersionOperations, VersionShowInput>(service, "version.show");

/// <summary>Input for showing a version.</summary>
public sealed record VersionShowInput(
    [property: Argument("version-id")] string Version,
    [property: Option("--loader")] string? Loader = null);

/// <summary>Refreshes the governed version catalog.</summary>
[Command("re.product/version.refresh", Summary = "Refresh the version catalog")]
public sealed class VersionRefreshCommand(IVersionOperations service)
    : ProductCommand<IVersionOperations, VersionRefreshInput>(service, "version.refresh");

/// <summary>Input for catalog refresh.</summary>
public sealed record VersionRefreshInput(
    [property: Option("--allow-sources")] string? AllowSources = null);

/// <summary>Adds version catalog commands to a plugin.</summary>
public static class VersionCommandRegistration
{
    /// <summary>Registers the read-only commands backed by currently available operations.</summary>
    public static void AddAvailableVersionCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<VersionListCommand, VersionListInput, ProductCommandResult>();
        builder.AddCommand<VersionShowCommand, VersionShowInput, ProductCommandResult>();
    }

    /// <summary>Registers the complete version contract, including governed refresh.</summary>
    public static void AddVersionCommands(this IPluginBuilder builder)
    {
        builder.AddAvailableVersionCommands();
        builder.AddCommand<VersionRefreshCommand, VersionRefreshInput, ProductCommandResult>();
    }
}
