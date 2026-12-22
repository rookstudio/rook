using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A fixture module whose selected-file command is registered only when the guest
/// runtime exposed the host-proxied <see cref="ISelectedFileAccess"/> service.</summary>
public sealed class SelectedFileFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-selected-file";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("selected-file", "Fixture selected-file commands", 50),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Services.Find<ISelectedFileAccess>() is not { } access)
            return;
        builder.AddPlugin(
            new PluginId("fixture.selected-file"),
            new SelectedFileFixturePlugin(access));
    }
}

internal sealed class SelectedFileFixturePlugin(ISelectedFileAccess access) : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<ISelectedFileAccess>(_ => access);
        builder.AddCommand<SelectedFileProbeCommand, SelectedFileProbeInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

public sealed record SelectedFileProbeInput(
    [property: Option("--source", Control = ParamControl.File)] string? Source = null,
    [property: Option("--destination-root", Control = ParamControl.Directory)]
    string? DestinationRoot = null,
    [property: Option("--destination", Control = ParamControl.File, Effect = ParamEffect.Write)]
    string? Destination = null,
    [property: Flag("--replace", Effect = ParamEffect.Write)] bool Replace = false);

public sealed record SelectedFileProbePayload(
    string Kind,
    string Path,
    long Bytes,
    string? Sha256);

[Command("re.product/selected-file.probe", Summary = "Probe the host selected-file proxy")]
internal sealed class SelectedFileProbeCommand(ISelectedFileAccess access) :
    ICommand<SelectedFileProbeInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        SelectedFileProbeInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        _ = context;
        if (!string.IsNullOrEmpty(input.Destination))
        {
            var exported = await access.ExportOutputAsync(
                    new SelectedFileExportRequest(
                        input.Source ?? string.Empty,
                        input.Destination,
                        input.Replace),
                    ct)
                .ConfigureAwait(false);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Kind", "export"),
                    new ResultField("Path", exported.Path),
                    new ResultField("Bytes", exported.Bytes.ToString(
                        System.Globalization.CultureInfo.InvariantCulture)),
                ],
                new SelectedFileProbePayload("export", exported.Path, exported.Bytes, null));
        }

        var staged = await access.StageInputAsync(
                new SelectedFileStageRequest(
                    input.Source ?? string.Empty,
                    input.DestinationRoot ?? string.Empty),
                ct)
            .ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Kind", "stage"),
                new ResultField("Path", staged.Path),
                new ResultField("Bytes", staged.Bytes.ToString(
                    System.Globalization.CultureInfo.InvariantCulture)),
            ],
            new SelectedFileProbePayload("stage", staged.Path, staged.Bytes, staged.Sha256));
    }
}
