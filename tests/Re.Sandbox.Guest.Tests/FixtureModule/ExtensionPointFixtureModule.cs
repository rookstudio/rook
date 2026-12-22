using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module that declares a module-defined contract extension point, contributes a
/// guest provider with bounded JSON operations, contributes to a host-declared point, and runs a
/// command that consumes the contract lane from inside the worker.</summary>
public sealed class ExtensionPointFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-extension-points";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("fixture-extensions", "Fixture contract extension commands", 50),
    ];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var contracts = builder.Services.Require<IExtensionContractRuntime>();
        builder.AddPlugin(
            new PluginId("fixture.extensions"),
            new ExtensionPointFixturePlugin(contracts));
    }
}

internal sealed class ExtensionPointFixturePlugin(IExtensionContractRuntime contracts) : IPlugin
{
    internal const string Point = "fixture/extensions@1";
    internal const string HostPoint = "fixture/host-point@1";
    internal const string ContractId = "fixture/extension-contract@1";
    internal const string PlannerKey = "guest-planner";
    internal const string SecondaryKey = "guest-secondary";
    internal const string HostProviderKey = "guest-provider";

    public void Configure(IPluginBuilder builder)
    {
        builder.DefineExtensionPoint(
            new ExtensionPointContractDeclaration(
                new ExtensionPointContract(
                    new ExtensionPointId(Point),
                    ContractId,
                    Version: 1,
                    Digest: "sha256-fixture"),
                ["plan", "echo", "fail", "invalid", "oversize"]),
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.Priority,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable));

        var invocations = 0;
        ExtensionOperationHandler handler = (operation, request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var count = Interlocked.Increment(ref invocations);
            switch (operation)
            {
                case "fail":
                    return ValueTask.FromResult(ExtensionOperationReply.Failure(
                        "fixture.operation-failed",
                        "The fixture provider refused the operation."));
                case "invalid":
                    return ValueTask.FromResult(ExtensionOperationReply.Success(
                        Encoding.UTF8.GetBytes("{not-json")));
                case "oversize":
                    return ValueTask.FromResult(ExtensionOperationReply.Success(
                        JsonSerializer.SerializeToUtf8Bytes(new string('x', 60_000))));
                case "echo":
                    return ValueTask.FromResult(ExtensionOperationReply.Success(request.ToArray()));
                default:
                {
                    var value = 1;
                    try
                    {
                        using var document = JsonDocument.Parse(request);
                        if (document.RootElement.ValueKind == JsonValueKind.Object
                            && document.RootElement.TryGetProperty("value", out var valueElement)
                            && valueElement.TryGetInt32(out var parsed))
                        {
                            value = parsed;
                        }
                    }
                    catch (JsonException)
                    {
                    }
                    var response = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        operation,
                        value = value * 2,
                        invocation = count,
                    });
                    return ValueTask.FromResult(ExtensionOperationReply.Success(response));
                }
            }
        };

        builder.Contribute(
            new ExtensionPointId(Point),
            new ExtensionContractContribution(
                """{"name":"fixture.guest-planner","kind":"planner"}""",
                handler),
            new ContributionMeta(Priority: 10, Description: "Guest planner")
            {
                Id = PlannerKey,
            });
        builder.Contribute(
            new ExtensionPointId(Point),
            new ExtensionContractContribution(
                """{"name":"fixture.guest-secondary","kind":"secondary"}""",
                handler),
            new ContributionMeta(Priority: 0, Description: "Guest secondary")
            {
                Id = SecondaryKey,
            });
        builder.Contribute(
            new ExtensionPointId(HostPoint),
            new ExtensionContractContribution(
                """{"name":"fixture.guest-host-provider"}""",
                handler),
            new ContributionMeta(Priority: 0, Description: "Guest host point provider")
            {
                Id = HostProviderKey,
            });

        builder.Export<IExtensionContractRuntime>(_ => contracts);
        builder.AddCommand<ExtensionPointProbeCommand, ExtensionPointProbeInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

public sealed record ExtensionPointProbeInput(
    [property: Argument("point", help: "Contract point id")] string Point = "fixture/extensions@1",
    [property: Argument("contribution", help: "Contribution id", required: false)] string ContributionId = "",
    [property: Argument("operation", help: "Operation id")] string Operation = "plan",
    [property: Argument("value", help: "Input value")] int Value = 1,
    [property: Argument("path", help: "Optional path for path-scoped operations", required: false)] string? Path = null);

[Command("re.product/fixture-extensions.probe", Summary = "Invoke a contract extension point from the guest")]
internal sealed class ExtensionPointProbeCommand(IExtensionContractRuntime contracts) :
    ICommand<ExtensionPointProbeInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        ExtensionPointProbeInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        _ = context;
        try
        {
            var point = contracts.Resolve(new ExtensionPointId(input.Point));
            var contributionId = string.IsNullOrWhiteSpace(input.ContributionId)
                ? point.Contributions.FirstOrDefault()?.ContributionId
                : input.ContributionId;
            if (string.IsNullOrWhiteSpace(contributionId))
            {
                return new ProductCommandResult(
                    false,
                    [new ResultField("Point", input.Point)],
                    null)
                {
                    Error = new ProductError("extension.contribution-missing", "No honored contribution."),
                };
            }
            var payload = new Dictionary<string, object?> { ["value"] = input.Value };
            if (input.Path is not null)
                payload["path"] = input.Path;
            var request = JsonSerializer.SerializeToUtf8Bytes(payload);
            var reply = await contracts.InvokeAsync(
                    new ExtensionPointId(input.Point),
                    contributionId,
                    input.Operation,
                    request,
                    ct)
                .ConfigureAwait(false);
            if (!reply.Ok)
            {
                return new ProductCommandResult(
                    false,
                    [new ResultField("Point", input.Point)],
                    null)
                {
                    Error = new ProductError(
                        reply.ErrorCode ?? "extension.failed",
                        reply.ErrorMessage ?? "The extension operation failed."),
                };
            }
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Point", input.Point),
                    new ResultField("Contribution", contributionId),
                    new ResultField("Response", Encoding.UTF8.GetString(reply.Value.Span)),
                ]);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new ProductCommandResult(
                false,
                [new ResultField("Point", input.Point)],
                null)
            {
                Error = new ProductError("extension.failed", exception.Message),
            };
        }
    }
}

/// <summary>A module that declares a legacy CLR extension point inside a guest worker; the guest
/// runtime must refuse it with an explicit diagnostic because rich CLR objects cannot cross the
/// worker boundary.</summary>
public sealed class LegacyExtensionPointFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-legacy-extension";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPlugin(
            new PluginId("fixture.legacy"),
            new LegacyExtensionPointPlugin());
    }
}

public interface ILegacyFixtureExtension
{
}

internal sealed class LegacyExtensionPointPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder) =>
        builder.DefineExtensionPoint<ILegacyFixtureExtension>(
            new ExtensionPointId("fixture/legacy@1"),
            new ExtensionPointPolicy(Wire: WireMode.InProcessOnly));

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
