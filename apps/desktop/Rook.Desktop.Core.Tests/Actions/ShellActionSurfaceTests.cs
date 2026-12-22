using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Actions;

public sealed class ShellActionSurfaceTests
{
    [Fact]
    public async Task Shell_exposes_effectful_action_surfaces_and_read_only_module_seam()
    {
        var api = new ScriptedApplicationApi();
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.SnapshotAt([], stamp));
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(api, new FakeDaemonControl()),
            board,
            new NavigationCoordinator(),
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.GameActions.Should().NotBeNull();
        shell.ContentActions.Should().NotBeNull();
        shell.ModuleActions.Should().NotBeNull();
        shell.AccountActions.Should().NotBeNull();
        shell.SettingsActions.Should().NotBeNull();
        shell.Doctor.Should().NotBeNull();
        shell.Modules.CanMutate.Should().BeFalse();
        shell.Modules.CanManageUnsandboxed.Should().BeTrue();
        var refusal = shell.Modules.MutationUnavailable;
        refusal.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        refusal.Details!["operation"].Should().Be(DesktopActionSeams.ModuleMutationOperation);
        refusal.Details["missingApi"].Should().Be(DesktopActionSeams.MissingModuleMutationApi);
        refusal.Details["missingApi"].Should().Contain("unsandboxed");

        using var action = shell.GameActions.CreateTargetCreate("eco:test", "Created");
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.NeedsConsent.Should().BeTrue();
        action.State.NeedsConsent.Should().BeTrue();

        shell.Dispose();
        await FluentActions.Awaiting(() => shell.Doctor.RefreshAsync())
            .Should().ThrowAsync<ObjectDisposedException>();
    }
}
