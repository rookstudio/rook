using System.Collections.Immutable;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

public sealed class GuestGameCapabilityShapeTests
{
    private static readonly ModuleManifest Manifest = new()
    {
        Id = "capability-shape-module",
        Assembly = "Shape.dll",
        Entry = "Shape.Entry",
        Version = "1.0.0",
        SchemaVersion = ModuleManifest.CurrentSchemaVersion,
    };

    private static readonly (string Token, Func<IGameStatus, bool> Has)[] CapabilityProbes =
    [
        (GuestCapabilityNames.Update, game => game is IGameUpdate),
        (GuestCapabilityNames.Verify, game => game is IGameVerify),
        (GuestCapabilityNames.Diagnostics, game => game is IDiagnostics),
        (GuestCapabilityNames.Capture, game => game is ICaptureSource),
        (GuestCapabilityNames.ExternalStore, game => game is IExternalStoreGame),
        (GuestCapabilityNames.Backup, game => game is IBackupGame),
        (GuestCapabilityNames.Save, game => game is ISaveGame),
        (GuestCapabilityNames.Content, game => game is IContentGame),
        (GuestCapabilityNames.ContentApply, game => game is IContentApply),
        (GuestCapabilityNames.ContentEdit, game => game is IContentEdit),
        (GuestCapabilityNames.ContentConflict, game => game is IContentConflictKindSource),
        (GuestCapabilityNames.ContentUpdate, game => game is IContentUpdate),
        (GuestCapabilityNames.ContentDeployment, game => game is IContentDeployment),
        (GuestCapabilityNames.ContentDeploymentIngest, game => game is IContentDeploymentIngest),
        (GuestCapabilityNames.ContentInstaller, game => game is IContentInstaller),
        (GuestCapabilityNames.ContentPack, game => game is IContentPackLifecycle),
        (GuestCapabilityNames.TargetSwitch, game => game is IGameTargetSwitch),
        (GuestCapabilityNames.TargetLifecycle, game => game is IGameTargetLifecycle),
        (GuestCapabilityNames.GameVersions, game => game is IGameVersions),
    ];

    private static readonly string[] BackupVerifyDiagnosticsShape =
    [
        GuestCapabilityNames.Verify,
        GuestCapabilityNames.Diagnostics,
        GuestCapabilityNames.Backup,
    ];

    private static readonly string[] ContentEditableShape =
    [
        GuestCapabilityNames.Diagnostics,
        GuestCapabilityNames.Capture,
        GuestCapabilityNames.ExternalStore,
        GuestCapabilityNames.Backup,
        GuestCapabilityNames.Save,
        GuestCapabilityNames.Content,
        GuestCapabilityNames.ContentApply,
        GuestCapabilityNames.ContentEdit,
        GuestCapabilityNames.ContentConflict,
        GuestCapabilityNames.ContentUpdate,
    ];

    private static readonly string[] TargetEditableShape =
    [
        GuestCapabilityNames.Diagnostics,
        GuestCapabilityNames.Capture,
        GuestCapabilityNames.Backup,
        GuestCapabilityNames.Save,
        GuestCapabilityNames.Content,
        GuestCapabilityNames.ContentEdit,
        GuestCapabilityNames.ContentConflict,
        GuestCapabilityNames.TargetSwitch,
        GuestCapabilityNames.TargetLifecycle,
    ];

    private static readonly string[] FullContentShape =
    [
        GuestCapabilityNames.Diagnostics,
        GuestCapabilityNames.Capture,
        GuestCapabilityNames.Backup,
        GuestCapabilityNames.Save,
        GuestCapabilityNames.Content,
        GuestCapabilityNames.ContentApply,
        GuestCapabilityNames.ContentEdit,
        GuestCapabilityNames.ContentConflict,
        GuestCapabilityNames.ContentUpdate,
        GuestCapabilityNames.ContentDeployment,
        GuestCapabilityNames.ContentDeploymentIngest,
        GuestCapabilityNames.ContentInstaller,
        GuestCapabilityNames.ContentPack,
        GuestCapabilityNames.TargetSwitch,
        GuestCapabilityNames.TargetLifecycle,
        GuestCapabilityNames.GameVersions,
    ];

    private static readonly string[] DeploymentShape =
    [
        GuestCapabilityNames.ExternalStore,
        GuestCapabilityNames.Backup,
        GuestCapabilityNames.Content,
        GuestCapabilityNames.ContentApply,
        GuestCapabilityNames.ContentConflict,
        GuestCapabilityNames.ContentUpdate,
        GuestCapabilityNames.ContentDeployment,
        GuestCapabilityNames.ContentDeploymentIngest,
        GuestCapabilityNames.TargetSwitch,
        GuestCapabilityNames.TargetLifecycle,
    ];

    private static readonly string[] DrgShape =
    [
        GuestCapabilityNames.ExternalStore,
        GuestCapabilityNames.Backup,
        GuestCapabilityNames.Content,
        GuestCapabilityNames.ContentApply,
        GuestCapabilityNames.ContentEdit,
        GuestCapabilityNames.ContentConflict,
        GuestCapabilityNames.ContentUpdate,
        GuestCapabilityNames.ContentDeployment,
        GuestCapabilityNames.ContentDeploymentIngest,
        GuestCapabilityNames.TargetSwitch,
        GuestCapabilityNames.TargetLifecycle,
    ];

    private static readonly string[] DeployableTargetShape =
    [
        GuestCapabilityNames.Diagnostics,
        GuestCapabilityNames.Capture,
        GuestCapabilityNames.ExternalStore,
        GuestCapabilityNames.Backup,
        GuestCapabilityNames.Save,
        GuestCapabilityNames.Content,
        GuestCapabilityNames.ContentApply,
        GuestCapabilityNames.ContentEdit,
        GuestCapabilityNames.ContentConflict,
        GuestCapabilityNames.ContentUpdate,
        GuestCapabilityNames.TargetSwitch,
        GuestCapabilityNames.TargetLifecycle,
    ];

    private static readonly string[] FullUpdateShape =
    [
        GuestCapabilityNames.Update,
        GuestCapabilityNames.Verify,
        GuestCapabilityNames.Diagnostics,
        GuestCapabilityNames.Capture,
        GuestCapabilityNames.ExternalStore,
        GuestCapabilityNames.Backup,
        GuestCapabilityNames.Save,
        GuestCapabilityNames.Content,
        GuestCapabilityNames.ContentApply,
        GuestCapabilityNames.ContentEdit,
        GuestCapabilityNames.ContentConflict,
        GuestCapabilityNames.ContentUpdate,
        GuestCapabilityNames.ContentDeployment,
        GuestCapabilityNames.ContentDeploymentIngest,
        GuestCapabilityNames.TargetSwitch,
        GuestCapabilityNames.TargetLifecycle,
        GuestCapabilityNames.GameVersions,
    ];

    private static readonly string[] EditVerifyShape =
    [
        GuestCapabilityNames.Verify,
        GuestCapabilityNames.Diagnostics,
        GuestCapabilityNames.Capture,
        GuestCapabilityNames.Backup,
        GuestCapabilityNames.Content,
        GuestCapabilityNames.ContentApply,
        GuestCapabilityNames.ContentEdit,
        GuestCapabilityNames.ContentConflict,
        GuestCapabilityNames.ContentUpdate,
    ];

    [Fact]
    public async Task ProductionShapes_ExposeExactlyTheirDeclaredInterfacesAndMetadata()
    {
        var shapes = new (string Name, string[] Capabilities, Type ProxyType)[]
        {
            ("status-only", [], typeof(GuestGameStatusProxy)),
            ("external-store", [GuestCapabilityNames.ExternalStore], typeof(GuestGameStatusProxyE)),
            ("backup-verify-diagnostics", BackupVerifyDiagnosticsShape, typeof(GuestGameStatusProxyVDB)),
            ("content-editable", ContentEditableShape, typeof(GuestGameStatusProxyDCEBSGAIKW)),
            ("target-editable", TargetEditableShape, typeof(GuestGameStatusProxyDCBSGIKXY)),
            ("full-content", FullContentShape, typeof(GuestGameStatusProxyDCBSGAIKWPQNLXYZ)),
            ("full-update", FullUpdateShape, typeof(GuestGameStatusProxyUVDCEBSGAIKWPQXYZ)),
            ("deployment", DeploymentShape, typeof(GuestGameStatusProxyEBGAKWPQXY)),
            ("drg-deployment", DrgShape, typeof(GuestGameStatusProxyEBGAIKWPQXY)),
            ("edit-verify", EditVerifyShape, typeof(GuestGameStatusProxyVDCBGAIKW)),
            ("deployable-target", DeployableTargetShape, typeof(GuestGameStatusProxyDCEBSGAIKWXY)),
            (
                "legacy-hoyo",
                [
                    GuestCapabilityNames.Update,
                    GuestCapabilityNames.Verify,
                    GuestCapabilityNames.Diagnostics,
                    GuestCapabilityNames.Capture,
                    GuestCapabilityNames.ExternalStore,
                ],
                typeof(GuestGameStatusProxyUVDCE)),
            ("all", GuestCapabilityNames.All.ToArray(), typeof(GuestGameStatusProxyAll)),
        };

        foreach (var shape in shapes)
        {
            var summary = Summary("eco:" + shape.Name, shape.Capabilities);
            var snapshot = new GameStatus(summary.Id, summary.DisplayName, true, "Ready", []);
            var dispatcher = new ScriptedGuestDispatcher(request =>
            {
                request.GetProperty("gameId").GetString().Should().Be(summary.Id);
                return Success(snapshot);
            }, "status");
            var session = CreateSession(dispatcher);
            var game = GuestGameStatusProxyFactory.Create(session, summary);
            game.Should().BeOfType(shape.ProxyType);
            game.Id.Should().Be(summary.Id);
            game.DisplayName.Should().Be(summary.DisplayName);
            game.Should().BeAssignableTo<IGameStatus>();
            foreach (var probe in CapabilityProbes)
            {
                var expected = shape.Capabilities.Contains(probe.Token, StringComparer.Ordinal);
                probe.Has(game).Should().Be(
                    expected,
                    $"{shape.Name} must {(expected ? "expose" : "hide")} {probe.Token}");
            }

            AssertMetadata(game, shape.Capabilities);
            dispatcher.DispatchCount.Should().Be(0, "metadata reads must not inspect the game");
            var status = await game.InspectAsync();
            status.Should().BeEquivalentTo(snapshot);
            (await game.InspectAsync()).Should().BeSameAs(status);
            dispatcher.DispatchCount.Should().Be(1, "an omitted registration status is fetched once");

            var provided = GuestGameStatusProxyFactory.Create(session, summary, 0, snapshot);
            (await provided.InspectAsync()).Should().BeSameAs(snapshot);
            dispatcher.DispatchCount.Should().Be(1, "provider snapshots need no additional dispatch");
        }
    }

    [Fact]
    public void SummaryValidation_EnforcesExtendedCapabilityAndMetadataBounds()
    {
        Action validAll = () => GuestModuleSession.ValidateSummary(
            Summary("eco:all", GuestCapabilityNames.All.ToArray()));
        validAll.Should().NotThrow();

        AssertInvalid(
            Summary("eco:too-many", [.. GuestCapabilityNames.All, GuestCapabilityNames.Update]),
            "more than 19 capabilities");
        AssertInvalid(Summary("eco:unknown", ["bogus"]), "invalid capability");
        AssertInvalid(
            Summary("eco:duplicate", GuestCapabilityNames.Update, GuestCapabilityNames.Update),
            "more than once");
        AssertInvalid(
            Summary("eco:missing-edit", GuestCapabilityNames.ContentEdit) with { ContentEdit = null },
            "inconsistent content edit metadata");
        AssertInvalid(
            Summary("eco:orphan-edit", []) with { ContentEdit = new ContentEditView(true, true, true) },
            "inconsistent content edit metadata");
        AssertInvalid(
            Summary("eco:missing-conflict", GuestCapabilityNames.ContentConflict) with
            {
                ConflictKinds = null,
            },
            "no conflict-kind metadata");
        AssertInvalid(
            Summary("eco:orphan-conflict", []) with
            {
                ConflictKinds = [new ContentConflictAlias("cycle", ContentSortConflictKinds.Cycle)],
            },
            "without the capability");
        AssertInvalid(
            Summary("eco:bad-kind", GuestCapabilityNames.ContentConflict) with
            {
                ConflictKinds = [new ContentConflictAlias("cycle", "not-a-kind")],
            },
            "invalid conflict kind");
        AssertInvalid(
            Summary("eco:duplicate-code", GuestCapabilityNames.ContentConflict) with
            {
                ConflictKinds =
                [
                    new ContentConflictAlias("cycle", ContentSortConflictKinds.Cycle),
                    new ContentConflictAlias("cycle", ContentSortConflictKinds.Missing),
                ],
            },
            "invalid conflict-kind game code");
        AssertInvalid(
            Summary("eco:many-aliases", GuestCapabilityNames.ContentConflict) with
            {
                ConflictKinds = [.. Enumerable.Range(0, 65)
                    .Select(index => new ContentConflictAlias(
                        $"code-{index}",
                        ContentSortConflictKinds.Other))],
            },
            "more than 64 conflict-kind aliases");
        AssertInvalid(
            new GuestGameSummary("eco:null-capabilities", "Null Capabilities Game")
            {
                Capabilities = null!,
            },
            "no capabilities collection");
        AssertInvalid(
            Summary("eco:null-stores", []) with { ExternalStores = null! },
            "no external stores collection");

        static void AssertInvalid(GuestGameSummary summary, string messagePart)
        {
            var failure = FluentActions.Invoking(() => GuestModuleSession.ValidateSummary(summary))
                .Should().Throw<GuestModuleFailure>().Which;
            failure.Code.Should().Be("guest.invalid-result");
            failure.Message.Should().Contain(messagePart);
        }
    }

    [Fact]
    public void UnknownCapabilityCombination_FailsClosedAtProxyCreation()
    {
        var dispatcher = new ScriptedGuestDispatcher(_ =>
            throw new InvalidOperationException("Unknown combinations must not dispatch."));
        var session = CreateSession(dispatcher);

        var unknown = FluentActions.Invoking(() => GuestGameStatusProxyFactory.Create(
                session,
                Summary(
                    "eco:unknown-combination",
                    GuestCapabilityNames.Backup,
                    GuestCapabilityNames.Save)))
            .Should().Throw<GuestModuleFailure>().Which;
        unknown.Code.Should().Be("guest.capability-combination");
        unknown.Message.Should().Contain("eco:unknown-combination");
        unknown.Message.Should().Contain("backup");
        unknown.Message.Should().Contain("save");

        var installerOnly = FluentActions.Invoking(() => GuestGameStatusProxyFactory.Create(
                session,
                Summary("eco:installer-only", GuestCapabilityNames.ContentInstaller)))
            .Should().Throw<GuestModuleFailure>().Which;
        installerOnly.Code.Should().Be("guest.capability-combination");
        installerOnly.Message.Should().Contain("contentInstaller");

        dispatcher.DispatchCount.Should().Be(0);
    }

    [Fact]
    public async Task ExtendedCapabilities_ForwardArgumentsResultsAndProviderIndex()
    {
        var dispatcher = new ScriptedGuestDispatcher(request =>
        {
            var capability = request.GetProperty("capability").GetString();
            var method = request.GetProperty("method").GetString();
            var arguments = request.GetProperty("arguments");
            return (capability, method) switch
            {
                (GuestCapabilityNames.Update, "check") => Success(new GameUpdateCheck(
                    "eco:shape", "default", "1.0", "2.0", true, true, "Update available")),
                (GuestCapabilityNames.Update, "apply") => Success(new GameUpdateResult(
                    "eco:shape", "default", true, "1.0", "2.0", "Updated")
                {
                    Steps = ["write"],
                }),
                (GuestCapabilityNames.Verify, "verify") => Success(new GameVerifyResult(
                    "eco:shape", "default", true, 2, 0, 0, "Verified")),
                (GuestCapabilityNames.Verify, "repair") => Success(new GameVerifyResult(
                    "eco:shape", "default", true, 2, 0, 1, "Repaired")),
                (GuestCapabilityNames.Diagnostics, "listSources") => Success(
                    new DiagnosticSource[]
                    {
                        new("log", DiagnosticSourceKinds.GameLog, "/tmp/log")
                        {
                            Root = "/tmp",
                        },
                    }),
                (GuestCapabilityNames.Diagnostics, "diagnose") => Success(new DiagnosticReport(
                    "eco:shape",
                    "default",
                    "2026-01-01T00:00:00Z",
                    [],
                    ["diagnostic-warning"])),
                (GuestCapabilityNames.Capture, "listRoots") => Success(
                    new CaptureRoot[]
                    {
                        new("screenshots", "default", "/tmp/captures", [".png"], "Captures"),
                    }),
                (GuestCapabilityNames.Backup, "describe") => Success(
                    new BackupSet[]
                    {
                        new(
                            "set-1",
                            "Set",
                            "/root",
                            [new BackupItem("/root/a", BackupContentClass.Metadata)]),
                    }),
                (GuestCapabilityNames.Backup, "restore") => Success(
                    new BackupRestoreResult(1, 2, ["backup-warning"], [])),
                (GuestCapabilityNames.Save, "list") => Success(
                    new SaveSet[]
                    {
                        new("eco:shape", "default", "Saves", "1.0", [new SaveRoot("saves", "/saves")]),
                    }),
                (GuestCapabilityNames.Save, "get") => arguments[0].GetString() == "missing"
                    ? SuccessNull()
                    : Success(new SaveSet(
                        "eco:shape",
                        "default",
                        "Saves",
                        "1.0",
                        [new SaveRoot("saves", "/saves")])),
                (GuestCapabilityNames.Content, "listProfiles") => Success(
                    new ContentProfile[]
                    {
                        new("eco:shape", "default", "Profile", "1.0", [], new ContentPolicy()),
                    }),
                (GuestCapabilityNames.Content, "search") => Success(
                    new ContentPackage[]
                    {
                        new("mod:found", "Found", ContentKinds.Mod),
                    }),
                (GuestCapabilityNames.Content, "resolve") => Success(new ContentResolution(
                    true,
                    [new ContentPackage("mod:resolved", "Resolved", ContentKinds.Mod)])),
                (GuestCapabilityNames.ContentApply, "apply") => Success(new ContentApplyResult(
                    true,
                    [new ContentPackage("mod:applied", "Applied", ContentKinds.Mod)],
                    ["apply-warning"])),
                (GuestCapabilityNames.ContentEdit, "setEnabled")
                    or (GuestCapabilityNames.ContentEdit, "reorder")
                    or (GuestCapabilityNames.ContentEdit, "sort") => Success(new ContentProfile(
                        "eco:shape",
                        "default",
                        "Profile",
                        "1.0",
                        [],
                        new ContentPolicy())),
                (GuestCapabilityNames.ContentUpdate, "check") => Success(new ContentUpdateCheck(
                    "eco:shape",
                    "default",
                    "1.0",
                    "2.0",
                    true,
                    "Update available",
                    [])),
                (GuestCapabilityNames.ContentUpdate, "apply") => Success(new ContentUpdateResult(
                    "eco:shape",
                    "default",
                    true,
                    "1.0",
                    "2.0",
                    1,
                    "Updated",
                    [])),
                (GuestCapabilityNames.ContentDeployment, "inspect") => Success(
                    new ContentDeploymentState("default", "rev-1", "shallow", [], [], [])),
                (GuestCapabilityNames.ContentDeployment, "plan") => Success(
                    new ContentDeploymentPlan("default", "op-1", "plan-1", "auto", true, [], [], [])),
                (GuestCapabilityNames.ContentDeployment, "apply")
                    or (GuestCapabilityNames.ContentDeployment, "purge") => Success(
                        new ContentDeploymentResult(true, "op-1", "rev-1", 1, 0, 0, [])),
                (GuestCapabilityNames.ContentDeployment, "recover") => Success(
                    new ContentDeploymentRecovery(
                        "default",
                        false,
                        null,
                        ContentDeploymentRecoveryOutcomes.None,
                        [])),
                (GuestCapabilityNames.ContentDeploymentIngest, "ingest") => Success(
                    new ContentDeploymentIngestResult(true, "op-ingest", "rev-1", 1, 0, [])),
                (GuestCapabilityNames.ContentInstaller, "plan") => Success(
                    new ContentArchiveInstallPlan(
                        "eco:shape",
                        "default",
                        "/tmp/a.zip",
                        "sha",
                        "plan-1",
                        true,
                        [],
                        [],
                        [],
                        new Dictionary<string, string>(StringComparer.Ordinal))),
                (GuestCapabilityNames.ContentInstaller, "apply") => Success(
                    new ContentArchiveInstallResult("eco:shape", "default", "plan-1", 1, null, [])),
                (GuestCapabilityNames.ContentPack, "listGenerations") => Success(
                    new ContentPackGeneration[]
                    {
                        new("pack-1", "gen-1", "1.0"),
                    }),
                (GuestCapabilityNames.ContentPack, "check") => Success(new ContentPackCheck(
                    "eco:shape",
                    "default",
                    "pack-1",
                    "1.0",
                    "2.0",
                    true,
                    false,
                    "Check",
                    [])),
                (GuestCapabilityNames.ContentPack, "pin")
                    or (GuestCapabilityNames.ContentPack, "apply")
                    or (GuestCapabilityNames.ContentPack, "rollback") => Success(
                        new ContentPackResult(
                            true,
                            "eco:shape",
                            "default",
                            "pack-1",
                            "1.0",
                            "2.0",
                            "Result",
                            [])),
                (GuestCapabilityNames.TargetSwitch, "select")
                    or (GuestCapabilityNames.TargetLifecycle, "create") => Success(
                        new GameTarget(
                            "eco:shape",
                            "Shape Game",
                            "target-1",
                            "Target 1",
                            GameTargetKind.Profile,
                            GameTargetIsolation.Switched,
                            "1.0",
                            0,
                            true)),
                (GuestCapabilityNames.TargetLifecycle, "delete") => SuccessNull(),
                (GuestCapabilityNames.GameVersions, "list") => Success(
                    new GameVersionInfo[]
                    {
                        new("1.0"),
                    }),
                _ => Failure("game.capability-method", "unexpected capability method"),
            };
        });
        var session = CreateSession(dispatcher);

        var hytaleShape = GuestGameStatusProxyFactory.Create(
            session,
            Summary("eco:hytale-shape", FullUpdateShape),
            providerIndex: 2);
        hytaleShape.Should().BeOfType<GuestGameStatusProxyUVDCEBSGAIKWPQXYZ>();
        var hytaleStart = dispatcher.Invocations.Count;
        void AssertHytaleCall(string capability, string method)
        {
            var request = dispatcher.Invocations[^1];
            request.GetProperty("capability").GetString().Should().Be(capability);
            request.GetProperty("method").GetString().Should().Be(method);
            request.GetProperty("providerIndex").GetInt32().Should().Be(2);
        }

        var update = (IGameUpdate)hytaleShape;
        (await update.CheckAsync("default")).Available.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.Update, "check");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("default");

        (await update.ApplyAsync(new GameUpdateRequest("eco:hytale-shape", "default", Confirmed: true)))
            .Updated.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.Update, "apply");
        dispatcher.Invocations[^1].GetProperty("arguments")[0]
            .GetProperty("confirmed").GetBoolean().Should().BeTrue();

        var verify = (IGameVerify)hytaleShape;
        (await verify.VerifyAsync("default")).Complete.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.Verify, "verify");
        (await verify.RepairAsync(new GameRepairRequest("eco:hytale-shape", "default"))).Complete
            .Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.Verify, "repair");

        var diagnostics = (IDiagnostics)hytaleShape;
        (await diagnostics.ListSourcesAsync("default")).Should().ContainSingle();
        AssertHytaleCall(GuestCapabilityNames.Diagnostics, "listSources");
        (await diagnostics.DiagnoseAsync(new DiagnosticRequest("default", "log", 50))).Warnings
            .Should().Equal("diagnostic-warning");
        AssertHytaleCall(GuestCapabilityNames.Diagnostics, "diagnose");

        (await ((ICaptureSource)hytaleShape).ListRootsAsync(new CaptureSourceRequest("default")))
            .Should().ContainSingle();
        AssertHytaleCall(GuestCapabilityNames.Capture, "listRoots");
        ((IExternalStoreGame)hytaleShape).ExternalStores.Should().Equal("steam");

        var backup = (IBackupGame)hytaleShape;
        (await backup.DescribeBackupAsync()).Should().ContainSingle(set => set.Id == "set-1");
        AssertHytaleCall(GuestCapabilityNames.Backup, "describe");
        (await backup.RestoreAsync(new BackupRestoreContext("eco:hytale-shape", [], AllowNetwork: true)))
            .Restored.Should().Be(1);
        AssertHytaleCall(GuestCapabilityNames.Backup, "restore");
        dispatcher.Invocations[^1].GetProperty("arguments")[0]
            .GetProperty("allowNetwork").GetBoolean().Should().BeTrue();

        var save = (ISaveGame)hytaleShape;
        (await save.ListAsync()).Should().ContainSingle(set => set.InstanceId == "default");
        AssertHytaleCall(GuestCapabilityNames.Save, "list");
        (await save.GetAsync("default"))!.InstanceId.Should().Be("default");
        AssertHytaleCall(GuestCapabilityNames.Save, "get");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("default");
        (await save.GetAsync("missing")).Should().BeNull();
        AssertHytaleCall(GuestCapabilityNames.Save, "get");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("missing");

        var content = (IContentGame)hytaleShape;
        (await content.ListProfilesAsync()).Should().ContainSingle(profile => profile.InstanceId == "default");
        AssertHytaleCall(GuestCapabilityNames.Content, "listProfiles");
        (await content.SearchAsync(new ContentQuery("default", "sodium", Limit: 5)))
            .Should().ContainSingle(package => package.Id == "mod:found");
        AssertHytaleCall(GuestCapabilityNames.Content, "search");
        dispatcher.Invocations[^1].GetProperty("arguments")[0]
            .GetProperty("query").GetString().Should().Be("sodium");
        (await content.ResolveAsync(new ContentPlanRequest("default", [new ContentSelection("mod:one")])))
            .CanApply.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.Content, "resolve");

        (await ((IContentApply)hytaleShape).ApplyAsync(
                new ContentApplyRequest("default", [new ContentSelection("mod:one")], Confirmed: true),
                progress: null))
            .Applied.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.ContentApply, "apply");

        var edit = (IContentEdit)hytaleShape;
        edit.Edits.Should().Be(new ContentEditView(Enabled: true, Order: true, Sort: true));
        (await edit.SetEnabledAsync(new ContentToggleRequest("default", ["a"], Enabled: false)))
            .InstanceId.Should().Be("default");
        AssertHytaleCall(GuestCapabilityNames.ContentEdit, "setEnabled");
        dispatcher.Invocations[^1].GetProperty("arguments")[0]
            .GetProperty("enabled").GetBoolean().Should().BeFalse();
        (await edit.ReorderAsync(new ContentOrderRequest("default", ["a", "b"])))
            .InstanceId.Should().Be("default");
        AssertHytaleCall(GuestCapabilityNames.ContentEdit, "reorder");
        (await edit.SortAsync(new ContentSortRequest("default", Force: true)))
            .InstanceId.Should().Be("default");
        AssertHytaleCall(GuestCapabilityNames.ContentEdit, "sort");

        var conflictMap = ((IContentConflictKindSource)hytaleShape).ConflictKindMap;
        conflictMap.TryMap("cycle", out var mappedKind).Should().BeTrue();
        mappedKind.Should().Be(ContentSortConflictKinds.Cycle);

        var contentUpdate = (IContentUpdate)hytaleShape;
        (await contentUpdate.CheckAsync("default")).Available.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.ContentUpdate, "check");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("default");
        (await contentUpdate.ApplyAsync(
                new ContentUpdateApplyRequest("eco:hytale-shape", "default", Confirmed: true),
                progress: null))
            .Updated.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.ContentUpdate, "apply");

        var deployment = (IContentDeployment)hytaleShape;
        (await deployment.InspectAsync("default", deep: true)).Revision.Should().Be("rev-1");
        AssertHytaleCall(GuestCapabilityNames.ContentDeployment, "inspect");
        var inspectArguments = dispatcher.Invocations[^1].GetProperty("arguments");
        inspectArguments[0].GetString().Should().Be("default");
        inspectArguments[1].GetBoolean().Should().BeTrue();
        (await deployment.PlanAsync("default", "copy")).PlanHash.Should().Be("plan-1");
        AssertHytaleCall(GuestCapabilityNames.ContentDeployment, "plan");
        var planArguments = dispatcher.Invocations[^1].GetProperty("arguments");
        planArguments[0].GetString().Should().Be("default");
        planArguments[1].GetString().Should().Be("copy");
        (await deployment.ApplyAsync(
                new ContentDeploymentRequest("default", Confirmed: true, ExpectedPlanHash: "plan-1"),
                progress: null))
            .Applied.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.ContentDeployment, "apply");
        (await deployment.RecoverAsync("default")).InstanceId.Should().Be("default");
        AssertHytaleCall(GuestCapabilityNames.ContentDeployment, "recover");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("default");
        (await deployment.PurgeAsync(
                new ContentDeploymentPurgeRequest("default", Confirmed: true),
                progress: null))
            .Applied.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.ContentDeployment, "purge");

        (await ((IContentDeploymentIngest)hytaleShape).IngestAsync(
                new ContentDeploymentIngestRequest("default", Confirmed: true)))
            .Applied.Should().BeTrue();
        AssertHytaleCall(GuestCapabilityNames.ContentDeploymentIngest, "ingest");

        (await ((IGameTargetSwitch)hytaleShape).SelectTargetAsync("target-9")).Id
            .Should().Be("target-1");
        AssertHytaleCall(GuestCapabilityNames.TargetSwitch, "select");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("target-9");

        var targets = (IGameTargetLifecycle)hytaleShape;
        (await targets.CreateTargetAsync(new GameTargetCreateRequest("New Profile"))).Id
            .Should().Be("target-1");
        AssertHytaleCall(GuestCapabilityNames.TargetLifecycle, "create");
        await targets.DeleteTargetAsync("old-target");
        AssertHytaleCall(GuestCapabilityNames.TargetLifecycle, "delete");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("old-target");

        (await ((IGameVersions)hytaleShape).ListAsync("default")).Should().ContainSingle();
        AssertHytaleCall(GuestCapabilityNames.GameVersions, "list");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("default");

        dispatcher.Invocations.Skip(hytaleStart)
            .Should().OnlyContain(request => request.GetProperty("providerIndex").GetInt32() == 2);

        var fullContentShape = GuestGameStatusProxyFactory.Create(
            session,
            Summary("eco:minecraft-shape", FullContentShape),
            providerIndex: 5);
        fullContentShape.Should().BeOfType<GuestGameStatusProxyDCBSGAIKWPQNLXYZ>();
        var contentStart = dispatcher.Invocations.Count;
        void AssertContentCall(string capability, string method)
        {
            var request = dispatcher.Invocations[^1];
            request.GetProperty("capability").GetString().Should().Be(capability);
            request.GetProperty("method").GetString().Should().Be(method);
            request.GetProperty("providerIndex").GetInt32().Should().Be(5);
        }

        var installer = (IContentInstaller)fullContentShape;
        (await installer.PlanAsync(
                "default",
                "/tmp/a.zip",
                [new ContentArchiveMapping("", "mods", "root")],
                new ContentInstallChoices(new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["choice"] = "alpha",
                })))
            .PlanHash.Should().Be("plan-1");
        AssertContentCall(GuestCapabilityNames.ContentInstaller, "plan");
        var installerArguments = dispatcher.Invocations[^1].GetProperty("arguments");
        installerArguments.GetArrayLength().Should().Be(4);
        installerArguments[0].GetString().Should().Be("default");
        installerArguments[1].GetString().Should().Be("/tmp/a.zip");
        installerArguments[2][0].GetProperty("targetPrefix").GetString().Should().Be("mods");
        installerArguments[3].GetProperty("values").GetProperty("choice").GetString().Should().Be("alpha");
        (await installer.ApplyAsync(
                new ContentArchiveInstallRequest(
                    "eco:minecraft-shape",
                    "default",
                    "/tmp/a.zip",
                    [],
                    new ContentInstallChoices(),
                    Confirmed: true,
                    ExpectedPlanHash: "plan-1"),
                progress: null))
            .Installed.Should().Be(1);
        AssertContentCall(GuestCapabilityNames.ContentInstaller, "apply");

        var pack = (IContentPackLifecycle)fullContentShape;
        (await pack.ListGenerationsAsync("default")).Should().ContainSingle();
        AssertContentCall(GuestCapabilityNames.ContentPack, "listGenerations");
        dispatcher.Invocations[^1].GetProperty("arguments")[0].GetString().Should().Be("default");
        (await pack.CheckAsync(null, "pack-1")).PackId.Should().Be("pack-1");
        AssertContentCall(GuestCapabilityNames.ContentPack, "check");
        var packCheckArguments = dispatcher.Invocations[^1].GetProperty("arguments");
        packCheckArguments[0].ValueKind.Should().Be(JsonValueKind.Null);
        packCheckArguments[1].GetString().Should().Be("pack-1");
        (await pack.PinAsync(new ContentPackPinRequest("eco:minecraft-shape", "default", "pack-1", true)))
            .Succeeded.Should().BeTrue();
        AssertContentCall(GuestCapabilityNames.ContentPack, "pin");
        (await pack.ApplyAsync(
                new ContentPackApplyRequest("eco:minecraft-shape", "default", "pack-1", Confirmed: true),
                progress: null))
            .Succeeded.Should().BeTrue();
        AssertContentCall(GuestCapabilityNames.ContentPack, "apply");
        (await pack.RollbackAsync(
                new ContentPackRollbackRequest("eco:minecraft-shape", "default", "pack-1", Confirmed: true),
                progress: null))
            .Succeeded.Should().BeTrue();
        AssertContentCall(GuestCapabilityNames.ContentPack, "rollback");

        dispatcher.Invocations.Skip(contentStart)
            .Should().OnlyContain(request => request.GetProperty("providerIndex").GetInt32() == 5);
    }

    [Fact]
    public async Task TypedFailures_ReconstructExactExceptionTypesCodesMessagesAndCancellation()
    {
        string? failCode = null;
        string? failMessage = null;
        var dispatcher = new ScriptedGuestDispatcher(_ => failCode is not null
            ? Failure(failCode, failMessage ?? string.Empty)
            : Failure("test.no-failure", "No failure was scripted."));
        var session = CreateSession(dispatcher);
        var game = GuestGameStatusProxyFactory.Create(
            session,
            Summary("eco:failure-shape", GuestCapabilityNames.All.ToArray()),
            providerIndex: 4);
        game.Should().BeOfType<GuestGameStatusProxyAll>();

        async Task<TException> Expect<TException>(string code, string message, Func<Task> action)
            where TException : Exception
        {
            failCode = code;
            failMessage = message;
            var exception = await FluentActions.Awaiting(action)
                .Should().ThrowExactlyAsync<TException>();
            dispatcher.Invocations[^1].GetProperty("providerIndex").GetInt32().Should().Be(4);
            return exception.Which;
        }

        var content = await Expect<ContentCapabilityException>(
            ContentErrorCodes.NoInstance,
            "content instance missing",
            () => ((IContentGame)game).ResolveAsync(new ContentPlanRequest("missing", [])));
        content.Code.Should().Be(ContentErrorCodes.NoInstance);
        content.Message.Should().Be("content instance missing");

        var deployment = await Expect<ContentCapabilityException>(
            ContentDeploymentErrorCodes.JournalInvalid,
            "deployment journal invalid",
            () => ((IContentDeployment)game).InspectAsync("default", deep: true));
        deployment.Code.Should().Be(ContentDeploymentErrorCodes.JournalInvalid);
        deployment.Message.Should().Be("deployment journal invalid");

        var installer = await Expect<ContentCapabilityException>(
            ContentInstallErrorCodes.PathEscape,
            "installer path escape",
            () => ((IContentInstaller)game).PlanAsync(
                "default",
                "/tmp/a.zip",
                [],
                new ContentInstallChoices()));
        installer.Code.Should().Be(ContentInstallErrorCodes.PathEscape);
        installer.Message.Should().Be("installer path escape");

        var contentUpdate = await Expect<ContentUpdateException>(
            ContentUpdateErrorCodes.CheckFailed,
            "content update check failed",
            () => ((IContentUpdate)game).CheckAsync("default"));
        contentUpdate.Code.Should().Be(ContentUpdateErrorCodes.CheckFailed);
        contentUpdate.Message.Should().Be("content update check failed");

        var pack = await Expect<ContentPackException>(
            ContentPackErrorCodes.NoPack,
            "pack missing",
            () => ((IContentPackLifecycle)game).CheckAsync("default", "pack-1"));
        pack.Code.Should().Be(ContentPackErrorCodes.NoPack);
        pack.Message.Should().Be("pack missing");

        var save = await Expect<SaveException>(
            SaveErrorCodes.NoSaveSet,
            "save set missing",
            () => ((ISaveGame)game).GetAsync("default"));
        save.Code.Should().Be(SaveErrorCodes.NoSaveSet);
        save.Message.Should().Be("save set missing");

        var targetSwitch = await Expect<GameTargetException>(
            GameTargetErrorCodes.SelectFailed,
            "target switch failed",
            () => ((IGameTargetSwitch)game).SelectTargetAsync("target-1"));
        targetSwitch.Code.Should().Be(GameTargetErrorCodes.SelectFailed);
        targetSwitch.Message.Should().Be("target switch failed");

        var targetDelete = await Expect<GameTargetException>(
            GameTargetErrorCodes.DeleteFailed,
            "target delete failed",
            () => ((IGameTargetLifecycle)game).DeleteTargetAsync("target-1"));
        targetDelete.Code.Should().Be(GameTargetErrorCodes.DeleteFailed);
        targetDelete.Message.Should().Be("target delete failed");

        var unknown = await Expect<GuestModuleFailure>(
            "game.capability-failed",
            "worker crashed",
            () => ((IBackupGame)game).DescribeBackupAsync());
        unknown.Code.Should().Be("game.capability-failed");
        unknown.Message.Should().Be("worker crashed");

        var tooLarge = await Expect<GuestModuleFailure>(
            "result.too-large",
            "Result exceeds bounds.",
            () => ((IContentPackLifecycle)game).ListGenerationsAsync("default"));
        tooLarge.Code.Should().Be("result.too-large");
        tooLarge.Message.Should().Be("Result exceeds bounds.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => ((IBackupGame)game).DescribeBackupAsync(cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    private static GuestGameSummary Summary(string id, params string[] capabilities)
    {
        var set = capabilities.ToHashSet(StringComparer.Ordinal);
        return new GuestGameSummary(id, id + " Game")
        {
            Capabilities = capabilities,
            RequiresCurrentVersion = set.Contains(GuestCapabilityNames.Update),
            ExternalStores = set.Contains(GuestCapabilityNames.ExternalStore) ? ["steam"] : [],
            ContentEdit = set.Contains(GuestCapabilityNames.ContentEdit)
                ? new ContentEditView(Enabled: true, Order: true, Sort: true)
                : null,
            ConflictKinds = set.Contains(GuestCapabilityNames.ContentConflict)
                ? [new ContentConflictAlias("cycle", ContentSortConflictKinds.Cycle)]
                : null,
        };
    }

    private static void AssertMetadata(IGameStatus game, IReadOnlyList<string> capabilities)
    {
        var set = capabilities.ToHashSet(StringComparer.Ordinal);
        if (set.Contains(GuestCapabilityNames.ContentEdit))
        {
            ((IContentEdit)game).Edits.Should().Be(
                new ContentEditView(Enabled: true, Order: true, Sort: true));
        }

        if (set.Contains(GuestCapabilityNames.ContentConflict))
        {
            var map = ((IContentConflictKindSource)game).ConflictKindMap;
            map.TryMap("cycle", out var kind).Should().BeTrue();
            kind.Should().Be(ContentSortConflictKinds.Cycle);
            map.Aliases.Should().ContainKey("cycle");
        }

        if (set.Contains(GuestCapabilityNames.ExternalStore))
            ((IExternalStoreGame)game).ExternalStores.Should().Equal("steam");
        if (set.Contains(GuestCapabilityNames.Update))
            ((IGameUpdate)game).RequiresCurrentVersion.Should().BeTrue();
    }

    private static GuestModuleSession CreateSession(ISandboxModuleDispatcher dispatcher)
    {
        var bootstrap = new GuestBootstrapConfig
        {
            ModuleId = Manifest.Id,
            ModulePath = AppContext.BaseDirectory,
            Assembly = Manifest.Assembly,
            Entry = Manifest.Entry,
            StateRoot = Path.Combine(Path.GetTempPath(), "rook-shape-state"),
            CacheRoot = Path.Combine(Path.GetTempPath(), "rook-shape-cache"),
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = new Dictionary<string, string>(StringComparer.Ordinal),
                DeclaredSettings = [],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = false,
                IsLinux = true,
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal),
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
                UserName = "fixture",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = "/tmp",
                DataHome = "/tmp/data",
                ConfigHome = "/tmp/config",
                CacheHome = "/tmp/cache",
            },
            HostInfo = new GuestHostInfoSnapshot
            {
                Executable = "rl",
                BaseDirectory = AppContext.BaseDirectory,
                ProductData = "/tmp/data",
                ActiveRoot = null,
                DaemonSocket = "/tmp/rook.sock",
                IsDaemon = false,
            },
        };
        var grants = new ModuleSandboxGrants(
            [],
            [],
            [new SandboxRootGrant("tmp", "runtime", "read")],
            [],
            [],
            [],
            [],
            []);
        var resolvedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tmp"] = "/tmp",
        };
        var launch = new SandboxGuestModule(
            Manifest.Id,
            AppContext.BaseDirectory,
            Manifest.Assembly,
            Manifest.Entry,
            grants,
            resolvedRoots,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ImmutableArray<string>.Empty);
        var services = new ModuleServices();
        var bridge = new GuestHostServiceBridge(
            services,
            grants,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false);
        return new GuestModuleSession(Manifest, bootstrap, launch, dispatcher, "Signed", bridge);
    }

    private static string Success(object result) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonSerializer.SerializeToElement(
                result,
                result.GetType(),
                GuestModuleSession.JsonOptions)));

    private static string SuccessNull() =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, null));

    private static string Failure(string code, string message) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, code, message));

    private sealed class ScriptedGuestDispatcher(Func<JsonElement, string> responder, string expectedKind = "game-capability")
        : ISandboxModuleDispatcher
    {
        public List<JsonElement> Invocations { get; } = [];

        public int DispatchCount => Invocations.Count;

        public async Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(request);
            ct.ThrowIfCancellationRequested();
            if (request.HostCallHandler is null)
            {
                return SandboxModuleDispatchResult.Refused(
                    "fake.calls-missing",
                    "No host call handler was supplied.");
            }

            var outcome = await request.HostCallHandler(
                    new SandboxHostCallRequest("guest.invoke", null, "{}"),
                    ct)
                .ConfigureAwait(false);
            if (!outcome.Succeeded || outcome.Value is null)
            {
                return SandboxModuleDispatchResult.Refused(
                    outcome.Code ?? "fake.failed",
                    outcome.Message ?? "The scripted guest failed.");
            }

            GuestHostCallReply envelope;
            try
            {
                envelope = GuestHostReplyCodec.Parse(outcome.Value);
            }
            catch (GuestHostProtocolException exception)
            {
                return SandboxModuleDispatchResult.Refused("fake.invalid", exception.Message);
            }

            if (!envelope.Ok
                || envelope.Value is not { } spec
                || !spec.TryGetProperty("kind", out var kind)
                || kind.GetString() != expectedKind
                || !spec.TryGetProperty("request", out var invocation)
                || invocation.ValueKind != JsonValueKind.Object)
            {
                return SandboxModuleDispatchResult.Refused(
                    "fake.invalid",
                    $"Expected a {expectedKind} invocation.");
            }

            var requestElement = invocation.Clone();
            Invocations.Add(requestElement);
            return SandboxModuleDispatchResult.Completed(responder(requestElement));
        }
    }
}
