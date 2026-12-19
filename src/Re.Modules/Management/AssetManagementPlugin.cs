using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Modules.Assets;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

/// <summary>Installs and selects data-only theme/locale/diagnostics packages. The archive is
/// validated as JSON-only data; no assembly is loaded and no module generation is touched.</summary>
public sealed class AssetManagementPlugin(ModuleDeployment deployment) : IPlugin
{
    /// <summary>The plugin identity this surface registers under.</summary>
    public static readonly PluginId Id = new("re.modules.assets");

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        PayloadMetadata.Register(ModulesJsonContext.Default);
        var installer = new AssetPackageInstaller(deployment.AssetRoot);
        builder.Export<AssetPackageInstaller>(_ => installer);
        builder.AddCommand<AssetListCommand, AssetListInput, ProductCommandResult>();
        builder.AddCommand<AssetInstallCommand, AssetInstallInput, ProductCommandResult>();
        builder.AddCommand<AssetRemoveCommand, AssetRemoveInput, ProductCommandResult>();
        builder.AddCommand<AssetApplyCommand, AssetApplyInput, ProductCommandResult>();
        builder.AddCommand<AssetCurrentCommand, AssetCurrentInput, ProductCommandResult>();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Typed view of one installed data-only asset package.</summary>
internal sealed record AssetPackageView(
    string Id,
    string Version,
    string Kind,
    string DisplayName,
    string Root,
    string Entry,
    string PayloadJson);

/// <summary>Typed machine payload of <c>asset list</c>.</summary>
internal sealed record AssetListView(
    IReadOnlyList<AssetPackageView> Assets,
    AssetPackageView? Current);

/// <summary>Typed machine payload of <c>asset remove</c>.</summary>
internal sealed record AssetRemoveView(string Id, bool Removed);

/// <summary>Typed machine payload of <c>asset current</c>.</summary>
internal sealed record AssetCurrentView(AssetPackageView? Current);

/// <summary>Projects an installed package into the shared machine payload shape.</summary>
internal static class AssetPayloadView
{
    internal static AssetPackageView Of(AssetPackageInfo package) =>
        new(
            package.Id,
            package.Version,
            package.Kind,
            package.DisplayName,
            package.Root,
            package.Entry,
            package.PayloadJson);
}

/// <summary>Lists installed data-only packages and the selected one.</summary>
[Payload(typeof(AssetListView))]
[Command("re.modules/asset.list", Summary = "List installed theme, locale and diagnostics packages",
    Description =
        "Lists data-only packages under the product asset directory. Each package is a JSON theme, "
        + "locale or diagnostics rule pack with no assembly; the list is read from the strict "
        + "assets.json manifest.")]
internal sealed class AssetListCommand(AssetPackageInstaller installer)
    : ICommand<AssetListInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        AssetListInput input, IExecutionContext context, CancellationToken ct)
    {
        var assets = installer.List();
        var current = installer.Current();
        var view = assets.Count == 0
            ? PresentationView.Detail("Themes and locales", [
                PresentedField.Of("", "No themes or locales installed."),
                PresentedField.Of("Next", "rl asset install --help"),
            ])
            : ProductPresentation.Table($"Themes and locales ({assets.Count})",
                ["Name", "ID", "Kind", "Version", "Selection"], assets.Select(package => new PresentedValue[]
                {
                    new(package.DisplayName), new(package.Id, Emphasis.Accent), new(package.Kind),
                    new(package.Version), new(current?.Id == package.Id ? "active" : null, Emphasis.Positive),
                }));
        return Task.FromResult<ProductCommandResult>(new RichProductResult(
            true,
            [new ResultField("Assets", assets.Count == 0 ? "none" : assets.Count.ToString())],
            view,
            new AssetListView(
                assets.Select(AssetPayloadView.Of).ToArray(),
                current is null ? null : AssetPayloadView.Of(current))));
    }
}

/// <summary>Installs one data-only archive after its pinned SHA-256 matches.</summary>
[Payload(typeof(AssetPackageView))]
[Command("re.modules/asset.install", Summary = "Install a theme, locale or diagnostics package",
    Description =
        "Verifies the archive's SHA-256, extracts it under the product asset directory, and admits "
        + "only a strict assets.json manifest plus a theme, locale or diagnostics rule-pack JSON "
        + "entry. Diagnostics packs may contain only assets.json and one bounded rule-pack entry; "
        + "rule packs are strict data, never regex, scripts, paths or commands. Archives containing "
        + "DLL, executable, script or WebAssembly files are refused. No code is loaded.",
    Examples = new[]
    {
        "rl asset install ./night-theme.zip --sha256 <64-hex>",
        "rl asset install ./de-DE.zip --sha256 <64-hex> --replace",
    })]
internal sealed class AssetInstallCommand(AssetPackageInstaller installer)
    : ICommand<AssetInstallInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        AssetInstallInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var package = await installer.InstallAsync(
                input.Archive, input.Sha256, input.Replace, ct);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Installed", $"{package.Id} {package.Version}"),
                    new ResultField("Kind", package.Kind),
                    new ResultField("Path", package.Root),
                ],
                AssetPayloadView.Of(package));
        }
        catch (AssetPackageException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ProductCommandResult.Failure($"Asset package install failed: {exception.Message}");
        }
    }
}

/// <summary>Removes every installed version of one data-only package.</summary>
[Payload(typeof(AssetRemoveView))]
[Command("re.modules/asset.remove", Summary = "Remove a theme, locale or diagnostics package",
    Description = "Deletes every installed version and receipt of one data-only package id.")]
internal sealed class AssetRemoveCommand(AssetPackageInstaller installer)
    : ICommand<AssetRemoveInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        AssetRemoveInput input, IExecutionContext context, CancellationToken ct)
    {
        var removed = installer.Remove(input.Id);
        return Task.FromResult(removed
            ? new ProductCommandResult(
                true,
                [new ResultField("Removed", input.Id)],
                new AssetRemoveView(input.Id, true))
            : ProductCommandResult.Refusal(
                AssetPackageErrorCodes.NotFound, $"No installed asset package has id '{input.Id}'."));
    }
}

/// <summary>Selects an installed package for the desktop to apply on its next load.</summary>
[Payload(typeof(AssetPackageView))]
[Command("re.modules/asset.apply", Summary = "Apply a theme or locale package",
    Description =
        "Writes the product's current-package pointer for a theme or locale. The desktop reads "
        + "this pointer through 'rl asset current' and applies colors or strings without loading "
        + "code. Diagnostics rule packs are always active and are refused here.")]
internal sealed class AssetApplyCommand(AssetPackageInstaller installer)
    : ICommand<AssetApplyInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        AssetApplyInput input, IExecutionContext context, CancellationToken ct)
    {
        try
        {
            var package = installer.Apply(input.Id);
            return Task.FromResult(new ProductCommandResult(
                true,
                [
                    new ResultField("Applied", $"{package.Id} {package.Version}"),
                    new ResultField("Kind", package.Kind),
                ],
                AssetPayloadView.Of(package)));
        }
        catch (AssetPackageException exception)
        {
            return Task.FromResult(ProductCommandResult.Refusal(exception.Code, exception.Message));
        }
    }
}

/// <summary>Returns the currently selected package, or null.</summary>
[Payload(typeof(AssetCurrentView))]
[Command("re.modules/asset.current", Summary = "Read the applied theme or locale package",
    Description = "Returns the theme or locale selected by 'rl asset apply', or null when none is selected. Diagnostics rule packs never use this pointer.")]
internal sealed class AssetCurrentCommand(AssetPackageInstaller installer)
    : ICommand<AssetCurrentInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        AssetCurrentInput input, IExecutionContext context, CancellationToken ct)
    {
        var package = installer.Current();
        return Task.FromResult(package is null
            ? new ProductCommandResult(
                true,
                [new ResultField("Current", "none")],
                new AssetCurrentView(null))
            : new ProductCommandResult(
                true,
                [
                    new ResultField("Current", $"{package.Id} {package.Version}"),
                    new ResultField("Kind", package.Kind),
                ],
                new AssetCurrentView(AssetPayloadView.Of(package))));
    }
}

/// <summary>No filters: the asset directory is the whole catalog.</summary>
internal sealed record AssetListInput;

/// <summary>One archive and its pinned digest.</summary>
internal sealed record AssetInstallInput(
    [property: Argument("archive", help: "Theme, locale or diagnostics package archive.", Control = ParamControl.File)]
    string Archive,
    [property: Option("--sha256", help: "Required lowercase 64-hex SHA-256 of the archive.")]
    string Sha256,
    [property: Flag("--replace", help: "Replace an installed package with the same id/version.",
        Effect = ParamEffect.Write)]
    bool Replace = false);

/// <summary>One package id to delete.</summary>
internal sealed record AssetRemoveInput(
    [property: Argument("id", help: "Installed asset package id.")] string Id);

/// <summary>One package id to select.</summary>
internal sealed record AssetApplyInput(
    [property: Argument("id", help: "Installed asset package id.")] string Id);

/// <summary>No filters: the pointer has one value.</summary>
internal sealed record AssetCurrentInput;
