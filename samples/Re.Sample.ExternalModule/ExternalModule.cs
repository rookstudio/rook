using Re.Abi;
using Re.Application;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Sample.ExternalModule;

/// <summary>An external module compiled against exactly one reference: `Re.Module.Sdk`. It proves
/// the facade is sufficient for the supported module shape without naming the host or CLI
/// assemblies.</summary>
public sealed class ExternalModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "external-sample";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("external", "An SDK-only game module", 400),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        builder.AddPlugin(new PluginId("re.sample.external"), new ExternalPlugin());
        builder.AddDaemonHandler(
            "external.sample",
            (_, _) => Task.FromResult(SubmitResolution.Accept(new SubmitSpec(
                "external:sample",
                "External sample operation",
                (_, _) => Task.FromResult(new OperationTerminal(OperationStatus.Succeeded))))));
    }
}

/// <summary>Test-only module shape whose plugin id collides with the daemon's host platform plugin,
/// so generation preparation exercises the plugin rejection health path.</summary>
public sealed class ConflictingPluginModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "external-conflict";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("conflict", "Conflict fixture", 401),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder) =>
        builder.AddPlugin(new PluginId("re.platform.playstats"), new ConflictingPlugin());
}

internal sealed class ConflictingPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class ExternalPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        builder.DefineExtensionPoint(ExternalContract.Declaration, ExternalContract.Policy);
        builder.Contribute(
            ExternalContract.Id,
            new ExtensionContractContribution(
                ExternalContract.Descriptor,
                ExternalContract.HandleAsync),
            new ContributionMeta(0, "External sample contract provider") { Id = "example-provider" });
        builder.AddCommand<HelloCommand, HelloInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The sample's product service; the host supplies it in a real composition.</summary>
public interface IExternalOperations : IProductOperations;

/// <summary>A declared command with no game-specific RPC.</summary>
[Command("re.product/external.hello", Summary = "Say hello from an external module",
    Examples = new[] { "rl external hello world" })]
public sealed class HelloCommand(IExternalOperations service)
    : ProductCommand<IExternalOperations, HelloInput>(service, "external.hello");

/// <summary>Input for the sample command.</summary>
public sealed record HelloInput(
    [property: Argument("name", help: "Name to greet.")] string Name);
