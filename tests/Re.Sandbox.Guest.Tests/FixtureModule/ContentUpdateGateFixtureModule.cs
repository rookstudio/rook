using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A fixture module that resolves the host-proxied <see cref="IContentUpdateGate"/> and
/// exposes a command that calls it.</summary>
public sealed class ContentUpdateGateFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "content-gate-fixture";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("content-gate", "Content update gate fixture commands", 50),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var gate = builder.Services.Require<IContentUpdateGate>();
        builder.AddPlugin(
            new PluginId("content-gate.plugin"),
            new ContentUpdateGatePlugin(gate));
    }
}

internal sealed class ContentUpdateGatePlugin(IContentUpdateGate gate) : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IContentUpdateGate>(_ => gate);
        builder.AddCommand<ContentUpdateGateProbeCommand, ContentUpdateGateProbeInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

public sealed record ContentUpdateGateProbeInput(
    [property: Argument("gameId", help: "Game id to check")] string GameId,
    [property: Option("--instance-id", help: "Optional instance id")] string? InstanceId = null);

[Command("re.product/content-gate.probe", Summary = "Probe the content update gate proxy")]
internal sealed class ContentUpdateGateProbeCommand(IContentUpdateGate gate) :
    ICommand<ContentUpdateGateProbeInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        ContentUpdateGateProbeInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        var result = await gate.PrepareLaunchAsync(input.GameId, input.InstanceId, ct)
            .ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Attempted", result.Attempted ? "yes" : "no"),
                new ResultField("Updated", result.Updated ? "yes" : "no"),
            ],
            result);
    }
}
