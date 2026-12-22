using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A small module whose external handoff command is registered only when the guest
/// runtime exposed the host-proxied <see cref="IExternalHandoff"/> service.</summary>
public sealed class HandoffFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-handoff";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("fixture-handoff", "Fixture handoff commands", 50),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Services.Find<IExternalHandoff>() is not { } handoff)
            return;
        builder.AddPlugin(
            new PluginId("fixture.handoff"),
            new HandoffFixturePlugin(handoff));
    }
}

public sealed record HandoffProbeInput(
    [property: Flag("--allow-process", Effect = ParamEffect.Process)] bool AllowProcess = false);

public sealed record HandoffProbePayload(bool Started, int? ProcessId, string? ErrorCode);

[Command("re.product/fixture-handoff.run", Summary = "Invoke the host external handoff proxy")]
internal sealed class HandoffProbeCommand(IExternalHandoff handoff) :
    ICommand<HandoffProbeInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        HandoffProbeInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        _ = input;
        var result = await handoff.HandoffAsync(
                new ExternalHandoffRequest(
                    "steam://run/4000",
                    Scheme: "steam",
                    Name: "steam"),
                ct)
            .ConfigureAwait(false);
        return new ProductCommandResult(
            result.Started,
            [new ResultField("Started", result.Started ? "yes" : "no")],
            new HandoffProbePayload(result.Started, result.ProcessId, result.ErrorCode));
    }
}

internal sealed class HandoffFixturePlugin(IExternalHandoff handoff) : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IExternalHandoff>(_ => handoff);
        builder.AddCommand<HandoffProbeCommand, HandoffProbeInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
