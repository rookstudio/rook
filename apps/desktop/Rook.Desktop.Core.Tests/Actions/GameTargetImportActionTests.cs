using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Actions;

public sealed class GameTargetImportActionTests
{
    private static string AbsoluteArchive(string name) =>
        Path.GetFullPath(Path.Combine(Path.GetTempPath(), "rook-core-import", name));

    private static OperationHandle<GameTarget> IdleHandle() =>
        ActionTestSupport.Handle<GameTarget>(
            "op-import",
            (_, ct) => ActionTestSupport.IdleEvents(ct));

    [Fact]
    public async Task Import_action_captures_the_exact_archive_path_and_requires_only_write_without_downloads()
    {
        var api = new ScriptedApplicationApi();
        ActionTestSupport.ConfigureIdleOperation(api);
        GameTargetCreateCommand? captured = null;
        api.CreateTarget = (command, _, _) =>
        {
            captured = command;
            return Task.FromResult(IdleHandle());
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new GameActionsViewModel(api, new PlanConsentCoordinator(), board);
        var archive = AbsoluteArchive("My pack.ZIP");

        using var action = actions.CreateTargetCreate(
            "eco:test",
            "Imported",
            GameTargetKind.Instance,
            importPath: archive);
        action.RequiredGrants.Should().Equal(EffectKind.Write);
        action.HostEnforcesConsent.Should().BeTrue();
        (await action.ApproveAsync(PlanApproval.Confirm(action.RequiredGrants))).Should().NotBeNull();

        captured.Should().NotBeNull();
        captured!.GameId.Should().Be("eco:test");
        captured.Name.Should().Be("Imported");
        captured.Kind.Should().Be(GameTargetKind.Instance);
        captured.ImportPath.Should().Be(archive);
        captured.Options.Should().BeNull();
        captured.Consent!.PlanId.Should().BeNull();
        captured.Consent.PlanHash.Should().BeNull();
        captured.Consent.Granted.Should().Equal(EffectKind.Write);
    }

    [Fact]
    public async Task Import_action_adds_the_network_grant_only_when_downloads_are_requested()
    {
        var api = new ScriptedApplicationApi();
        ActionTestSupport.ConfigureIdleOperation(api);
        GameTargetCreateCommand? captured = null;
        api.CreateTarget = (command, _, _) =>
        {
            captured = command;
            return Task.FromResult(IdleHandle());
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new GameActionsViewModel(api, new PlanConsentCoordinator(), board);
        var archive = AbsoluteArchive("online.mrpack");

        using var action = actions.CreateTargetCreate(
            "eco:test",
            "Online",
            GameTargetKind.Instance,
            importPath: archive,
            allowDownload: true);
        action.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        var approval = await action.ApproveAsync(
            PlanApproval.Confirm(action.RequiredGrants));
        approval.Should().NotBeNull();

        captured.Should().NotBeNull();
        captured!.ImportPath.Should().Be(archive);
        captured.Options.Should().BeNull();
        captured.Consent!.Granted.Should().BeEquivalentTo(
            [EffectKind.Write, EffectKind.Network]);
    }

    [Fact]
    public async Task Import_action_refuses_relative_or_empty_paths_custom_options_and_orphan_download_consent()
    {
        var api = new ScriptedApplicationApi();
        ActionTestSupport.ConfigureIdleOperation(api);
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var actions = new GameActionsViewModel(api, new PlanConsentCoordinator(), board);
        var archive = AbsoluteArchive("pack.zip");

        var relative = () => actions.CreateTargetCreate(
            "eco:test", "Pack", importPath: "pack.zip");
        relative.Should().Throw<ArgumentException>();

        var empty = () => actions.CreateTargetCreate(
            "eco:test", "Pack", importPath: "   ");
        empty.Should().Throw<ArgumentException>();

        var withOptions = () => actions.CreateTargetCreate(
            "eco:test",
            "Pack",
            options: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["version"] = "1.20.1",
            },
            importPath: archive);
        withOptions.Should().Throw<ArgumentException>();

        var orphanDownload = () => actions.CreateTargetCreate(
            "eco:test", "Pack", allowDownload: true);
        orphanDownload.Should().Throw<ArgumentException>();
    }
}
