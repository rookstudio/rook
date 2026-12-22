using Re.Accounts;
using Re.Application.Launching;
using Re.Module.Sdk;

namespace Re.LauncherHost;

/// <summary>Resolves the host account directory, session broker and launch workflow on demand so
/// the account module can publish its services during generation loading. In-process official
/// modules and the guest host-call bridge then share the same helper.</summary>
internal sealed class HostAccountLaunchWorkflow(ModuleServices services) : IAccountLaunchWorkflow
{
    private readonly ModuleServices _services =
        services ?? throw new ArgumentNullException(nameof(services));

    public Task<AccountLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        AccountLaunchMaterialRequest materials,
        CancellationToken ct = default) =>
        new AccountLaunchWorkflow(
                _services.Require<IAccountDirectory>(),
                _services.Require<IAccountSessionBroker>(),
                _services.Require<ILaunchWorkflow>())
            .LaunchAsync(input, materials, ct);
}
