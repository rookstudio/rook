using System.Text.Json;
using FluentAssertions;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestBroadCapabilityTests
{
    private const string BroadGameId = "eco:broad";

    private static GuestBootstrapConfig Config(
        TempRoot temp,
        string entry = "Re.Sandbox.Guest.Fixture.BroadCapabilityFixtureModule",
        string moduleId = "fixture-broad") =>
        TestSupport.Config(temp, entry: entry, moduleId: moduleId);

    [Fact]
    public async Task Snapshot_ReportsEveryCapabilityAndBoundedMetadata()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        var snapshot = runtime.GetRegistrationSnapshot();
        var broad = snapshot.Games.Should().ContainSingle(game => game.Id == BroadGameId).Subject;
        broad.DisplayName.Should().Be("Broad Capability Game");
        broad.Capabilities.Should().Equal(GuestCapabilityNames.All);
        broad.Capabilities.Should().HaveCount(19);
        broad.RequiresCurrentVersion.Should().BeTrue();
        broad.ExternalStores.Should().Equal("steam", "hoyoplay");
        broad.ContentEdit.Should().Be(new ContentEditView(Enabled: true, Order: true, Sort: true));
        broad.ConflictKinds.Should().NotBeNull();
        broad.ConflictKinds!.Should().Equal(
            new ContentConflictAlias("missing-dependency", ContentSortConflictKinds.MissingMaster),
            new ContentConflictAlias("duplicate-package-id", ContentSortConflictKinds.Duplicate),
            new ContentConflictAlias("cycle", ContentSortConflictKinds.Cycle));

        var plain = snapshot.Games.Should().ContainSingle(game => game.Id == "eco:broad-plain").Subject;
        plain.Capabilities.Should().BeEmpty();
        plain.RequiresCurrentVersion.Should().BeFalse();
        plain.ExternalStores.Should().BeEmpty();
        plain.ContentEdit.Should().BeNull();
        plain.ConflictKinds.Should().BeNull();

        using var document = JsonDocument.Parse(runtime.GetRegistrationSnapshotJson());
        var broadJson = document.RootElement.GetProperty("games")
            .EnumerateArray()
            .Single(game => game.GetProperty("id").GetString() == BroadGameId);
        broadJson.GetProperty("capabilities")
            .EnumerateArray()
            .Select(item => item.GetString())
            .Should()
            .Equal(GuestCapabilityNames.All);
        broadJson.GetProperty("contentEdit").GetProperty("enabled").GetBoolean().Should().BeTrue();
        broadJson.GetProperty("contentEdit").GetProperty("order").GetBoolean().Should().BeTrue();
        broadJson.GetProperty("contentEdit").GetProperty("sort").GetBoolean().Should().BeTrue();
        var aliases = broadJson.GetProperty("conflictKinds").EnumerateArray().ToArray();
        aliases.Should().HaveCount(3);
        aliases[0].GetProperty("gameCode").GetString().Should().Be("missing-dependency");
        aliases[0].GetProperty("kind").GetString().Should().Be(ContentSortConflictKinds.MissingMaster);
        aliases[2].GetProperty("gameCode").GetString().Should().Be("cycle");
        aliases[2].GetProperty("kind").GetString().Should().Be(ContentSortConflictKinds.Cycle);

        var plainJson = document.RootElement.GetProperty("games")
            .EnumerateArray()
            .Single(game => game.GetProperty("id").GetString() == "eco:broad-plain");
        plainJson.GetProperty("capabilities").GetArrayLength().Should().Be(0);
        plainJson.GetProperty("contentEdit").ValueKind.Should().Be(JsonValueKind.Null);
        plainJson.GetProperty("conflictKinds").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Invocation_DispatchesRepresentativeMethodOfEveryExtendedCapability()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        var describe = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "backup", "describe", "[]"));
        describe.GetArrayLength().Should().Be(1);
        describe[0].GetProperty("id").GetString().Should().Be("set-1");
        describe[0].GetProperty("root").GetString().Should().Be("/data/broad");
        describe[0].GetProperty("items")[0].GetProperty("sourcePath").GetString()
            .Should().Be("/data/broad/file.dat");

        var restore = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "backup",
            "restore",
            """
            [{"gameId":"eco:broad","sets":[{"id":"set-1","root":"/data/broad","restoreHint":null,"items":[{"sourcePath":"/data/broad/file.dat","class":"Metadata","bundled":true,"reason":null,"remote":null}]}],"allowNetwork":true}]
            """));
        restore.GetProperty("restored").GetInt32().Should().Be(1);
        restore.GetProperty("fetched").GetInt32().Should().Be(1);
        restore.GetProperty("warnings")[0].GetString().Should().Be("restored-warning");

        var saves = TestSupport.SuccessValue(await InvokeAsync(runtime, "save", "list", "[]"));
        saves.GetArrayLength().Should().Be(1);
        saves[0].GetProperty("instanceId").GetString().Should().Be("default");
        saves[0].GetProperty("roots")[0].GetProperty("id").GetString().Should().Be("saves");

        var save = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "save", "get", "[\"default\"]"));
        save.GetProperty("instanceId").GetString().Should().Be("default");
        save.GetProperty("gameId").GetString().Should().Be(BroadGameId);

        var profiles = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "content", "listProfiles", "[]"));
        profiles.GetArrayLength().Should().Be(1);
        profiles[0].GetProperty("displayName").GetString().Should().Be("Broad Profile");
        profiles[0].GetProperty("entries")[0].GetProperty("id").GetString().Should().Be("mod-1");

        var search = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "content",
            "search",
            """[{"instanceId":"default","query":"sodium","kind":"mod","limit":5}]"""));
        search.GetArrayLength().Should().Be(1);
        search[0].GetProperty("id").GetString().Should().Be("mod:sodium");

        var resolved = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "content",
            "resolve",
            """
            [{"instanceId":"default","selections":[{"packageId":"mod:one"}],"policy":"latest-compatible"}]
            """));
        resolved.GetProperty("canApply").GetBoolean().Should().BeTrue();
        resolved.GetProperty("packages")[0].GetProperty("id").GetString().Should().Be("mod:resolved");
        resolved.GetProperty("warnings")[0].GetString().Should().Be("resolve-warning");

        var applied = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentApply",
            "apply",
            """
            [{"instanceId":"default","selections":[{"packageId":"mod:one"}],"allowDownload":true,"confirmed":true}]
            """));
        applied.GetProperty("applied").GetBoolean().Should().BeTrue();
        applied.GetProperty("packages")[0].GetProperty("id").GetString().Should().Be("mod:applied");
        applied.GetProperty("warnings")[0].GetString().Should().Be("apply-warning");

        var disabled = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentEdit",
            "setEnabled",
            """[{"instanceId":"default","entryIds":["a","b"],"enabled":false,"confirmed":true}]"""));
        disabled.GetProperty("displayName").GetString().Should().Be("disabled");
        disabled.GetProperty("entries")[0].GetProperty("id").GetString().Should().Be("a");
        disabled.GetProperty("entries")[0].GetProperty("enabled").GetBoolean().Should().BeFalse();

        var reordered = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentEdit",
            "reorder",
            """[{"instanceId":"default","entryIds":["z","a"],"confirmed":true}]"""));
        reordered.GetProperty("displayName").GetString().Should().Be("reordered");
        reordered.GetProperty("entries")[0].GetProperty("id").GetString().Should().Be("z");
        reordered.GetProperty("entries")[0].GetProperty("order").GetInt32().Should().Be(0);
        reordered.GetProperty("entries")[1].GetProperty("id").GetString().Should().Be("a");
        reordered.GetProperty("entries")[1].GetProperty("order").GetInt32().Should().Be(1);

        var sorted = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentEdit",
            "sort",
            """[{"instanceId":"default","confirmed":true,"force":true}]"""));
        sorted.GetProperty("displayName").GetString().Should().Be("sorted-force");
        sorted.GetProperty("entries")[0].GetProperty("id").GetString().Should().Be("sorted-entry");

        var updateCheck = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "contentUpdate", "check", "[\"default\"]"));
        updateCheck.GetProperty("instanceId").GetString().Should().Be("default");
        updateCheck.GetProperty("available").GetBoolean().Should().BeTrue();
        updateCheck.GetProperty("changes")[0].GetString().Should().Be("update-one");

        var updateApply = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentUpdate",
            "apply",
            """[{"gameId":"eco:broad","instanceId":"default","confirmed":true}]"""));
        updateApply.GetProperty("updated").GetBoolean().Should().BeTrue();
        updateApply.GetProperty("applied").GetInt32().Should().Be(1);
        updateApply.GetProperty("changes")[0].GetString().Should().Be("updated-one");

        var inspect = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "contentDeployment", "inspect", "[\"default\",true]"));
        inspect.GetProperty("instanceId").GetString().Should().Be("default");
        inspect.GetProperty("method").GetString().Should().Be("deep");
        inspect.GetProperty("warnings")[0].GetString().Should().Be("deep-warning");

        var plan = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "contentDeployment", "plan", "[\"default\",\"copy\"]"));
        plan.GetProperty("instanceId").GetString().Should().Be("default");
        plan.GetProperty("method").GetString().Should().Be("copy");
        plan.GetProperty("planHash").GetString().Should().Be("plan-hash-1");
        plan.GetProperty("canApply").GetBoolean().Should().BeTrue();

        var deploymentApply = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentDeployment",
            "apply",
            """[{"instanceId":"default","confirmed":true,"method":"copy","expectedPlanHash":"plan-hash-1"}]"""));
        deploymentApply.GetProperty("applied").GetBoolean().Should().BeTrue();
        deploymentApply.GetProperty("operationId").GetString().Should().Be("op-apply");
        deploymentApply.GetProperty("linked").GetInt32().Should().Be(1);

        var recovered = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "contentDeployment", "recover", "[\"default\"]"));
        recovered.GetProperty("instanceId").GetString().Should().Be("default");
        recovered.GetProperty("recovered").GetBoolean().Should().BeFalse();
        recovered.GetProperty("outcome").GetString().Should().Be(ContentDeploymentRecoveryOutcomes.None);

        var purged = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentDeployment",
            "purge",
            """[{"instanceId":"default","confirmed":true,"force":true}]"""));
        purged.GetProperty("applied").GetBoolean().Should().BeTrue();
        purged.GetProperty("operationId").GetString().Should().Be("op-purge");
        purged.GetProperty("backedUp").GetInt32().Should().Be(1);
        purged.GetProperty("removed").GetInt32().Should().Be(1);

        var ingested = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentDeploymentIngest",
            "ingest",
            """
            [{"instanceId":"default","confirmed":true,"targets":[{"target":{"rootId":"root","relativePath":"mods/a.pak"},"entryId":"e1"}]}]
            """));
        ingested.GetProperty("applied").GetBoolean().Should().BeTrue();
        ingested.GetProperty("operationId").GetString().Should().Be("op-ingest");
        ingested.GetProperty("adopted").GetInt32().Should().Be(1);

        var installPlan = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentInstaller",
            "plan",
            """
            ["default","/tmp/archive.zip",[{"archivePrefix":"","targetPrefix":"mods","rootId":"root"}],{"values":{"choice":"alpha"}}]
            """));
        installPlan.GetProperty("instanceId").GetString().Should().Be("default");
        installPlan.GetProperty("archivePath").GetString().Should().Be("/tmp/archive.zip");
        installPlan.GetProperty("planHash").GetString().Should().Be("install-plan-1");
        installPlan.GetProperty("warnings")
            .EnumerateArray()
            .Select(item => item.GetString())
            .Should()
            .Equal("mappings:1", "choice:alpha");
        installPlan.GetProperty("choices").GetProperty("choice").GetString().Should().Be("alpha");

        var installApply = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentInstaller",
            "apply",
            """
            [{"gameId":"eco:broad","instanceId":"default","archivePath":"/tmp/archive.zip","mappings":[],"choices":{},"confirmed":true,"expectedPlanHash":"install-plan-1"}]
            """));
        installApply.GetProperty("planHash").GetString().Should().Be("install-plan-1");
        installApply.GetProperty("installed").GetInt32().Should().Be(1);
        installApply.GetProperty("warnings")[0].GetString().Should().Be("install-warning");

        var generations = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "contentPack", "listGenerations", "[\"default\"]"));
        generations.GetArrayLength().Should().Be(1);
        generations[0].GetProperty("packId").GetString().Should().Be("pack-1");
        generations[0].GetProperty("active").GetBoolean().Should().BeTrue();

        var packCheck = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "contentPack", "check", "[\"default\",\"pack-1\"]"));
        packCheck.GetProperty("packId").GetString().Should().Be("pack-1");
        packCheck.GetProperty("available").GetBoolean().Should().BeTrue();
        packCheck.GetProperty("changes")[0].GetString().Should().Be("pack-one");

        var pinned = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentPack",
            "pin",
            """[{"gameId":"eco:broad","instanceId":"default","packId":"pack-1","pinned":true,"confirmed":true}]"""));
        pinned.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        pinned.GetProperty("summary").GetString().Should().Be("pinned");

        var packApplied = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentPack",
            "apply",
            """[{"gameId":"eco:broad","instanceId":"default","packId":"pack-1","confirmed":true,"generation":"gen-9"}]"""));
        packApplied.GetProperty("toVersion").GetString().Should().Be("gen-9");
        packApplied.GetProperty("summary").GetString().Should().Be("pack-applied");

        var rolledBack = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "contentPack",
            "rollback",
            """[{"gameId":"eco:broad","instanceId":"default","packId":"pack-1","confirmed":true,"generation":"gen-0"}]"""));
        rolledBack.GetProperty("toVersion").GetString().Should().Be("gen-0");
        rolledBack.GetProperty("summary").GetString().Should().Be("pack-rollback");

        var selected = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "targetSwitch", "select", "[\"profile-2\"]"));
        selected.GetProperty("id").GetString().Should().Be("profile-2");
        selected.GetProperty("name").GetString().Should().Be("Target profile-2");

        var created = TestSupport.SuccessValue(await InvokeAsync(
            runtime,
            "targetLifecycle",
            "create",
            """[{"name":"New Profile","kind":"Instance","options":{"mode":"fast"}}]"""));
        created.GetProperty("id").GetString().Should().Be("created");
        created.GetProperty("name").GetString().Should().Be("New Profile");
        created.GetProperty("detail").GetString().Should().Be("mode=fast");

        var versions = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "gameVersions", "list", "[\"default\"]"));
        versions.GetArrayLength().Should().Be(2);
        versions[0].GetProperty("version").GetString().Should().Be("1.0");
        versions[0].GetProperty("installed").GetBoolean().Should().BeTrue();
        versions[1].GetProperty("version").GetString().Should().Be("2.0");

        // Existing capability families continue to dispatch on the same game object.
        var update = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "update", "check", "[\"default\"]"));
        update.GetProperty("available").GetBoolean().Should().BeTrue();
        var stores = TestSupport.SuccessValue(await InvokeAsync(
            runtime, "externalStore", "stores", "[]"));
        stores.EnumerateArray().Select(item => item.GetString()).Should().Equal("steam", "hoyoplay");
    }

    [Fact]
    public async Task Invocation_PreservesNullAndVoidResults()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        var missing = await InvokeAsync(runtime, "save", "get", "[\"missing\"]");
        var missingReply = TestSupport.Reply(missing);
        missingReply.Ok.Should().BeTrue(missingReply.ErrorMessage);
        missingReply.Value.Should().BeNull();
        missing.Should().Contain("\"ok\":true");

        var deleted = await InvokeAsync(runtime, "targetLifecycle", "delete", "[\"old-target\"]");
        var deletedReply = TestSupport.Reply(deleted);
        deletedReply.Ok.Should().BeTrue(deletedReply.ErrorMessage);
        deletedReply.Value.Should().BeNull();
        deleted.Should().Contain("\"ok\":true");
    }

    [Fact]
    public async Task Invocation_MapsEveryNewTypedExceptionAndUnknownFailures()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        var content = await InvokeFailureAsync(
            runtime,
            "content",
            "resolve",
            """[{"instanceId":"content-fail","selections":[]}]""");
        content.ErrorCode.Should().Be(ContentErrorCodes.NoInstance);
        content.ErrorMessage.Should().Contain("content instance is missing");

        var contentApply = await InvokeFailureAsync(
            runtime,
            "contentApply",
            "apply",
            """[{"instanceId":"content-apply-fail","selections":[]}]""");
        contentApply.ErrorCode.Should().Be(ContentErrorCodes.ConsentRequired);
        contentApply.ErrorMessage.Should().Contain("content apply needs consent");

        var deployment = await InvokeFailureAsync(
            runtime,
            "contentDeployment",
            "inspect",
            "[\"deploy-fail\",true]");
        deployment.ErrorCode.Should().Be(ContentDeploymentErrorCodes.JournalInvalid);
        deployment.ErrorMessage.Should().Contain("deployment journal is invalid");

        var ingest = await InvokeFailureAsync(
            runtime,
            "contentDeploymentIngest",
            "ingest",
            """[{"instanceId":"ingest-fail"}]""");
        ingest.ErrorCode.Should().Be(ContentDeploymentErrorCodes.ConsentRequired);
        ingest.ErrorMessage.Should().Contain("deployment ingest needs consent");

        var installer = await InvokeFailureAsync(
            runtime,
            "contentInstaller",
            "plan",
            """["default","install-fail",[],{}]""");
        installer.ErrorCode.Should().Be(ContentInstallErrorCodes.SourceMissing);
        installer.ErrorMessage.Should().Contain("installer archive is missing");

        var contentUpdate = await InvokeFailureAsync(
            runtime,
            "contentUpdate",
            "check",
            "[\"content-update-fail\"]");
        contentUpdate.ErrorCode.Should().Be(ContentUpdateErrorCodes.CheckFailed);
        contentUpdate.ErrorMessage.Should().Contain("content update check failed");

        var pack = await InvokeFailureAsync(
            runtime,
            "contentPack",
            "check",
            "[\"default\",\"pack-fail\"]");
        pack.ErrorCode.Should().Be(ContentPackErrorCodes.NoPack);
        pack.ErrorMessage.Should().Contain("pack is missing");

        var save = await InvokeFailureAsync(
            runtime,
            "save",
            "get",
            "[\"save-fail\"]");
        save.ErrorCode.Should().Be(SaveErrorCodes.NoSaveSet);
        save.ErrorMessage.Should().Contain("save set is missing");

        var targetSwitch = await InvokeFailureAsync(
            runtime,
            "targetSwitch",
            "select",
            "[\"target-fail\"]");
        targetSwitch.ErrorCode.Should().Be(GameTargetErrorCodes.SelectFailed);
        targetSwitch.ErrorMessage.Should().Contain("target cannot switch");

        var targetDelete = await InvokeFailureAsync(
            runtime,
            "targetLifecycle",
            "delete",
            "[\"target-fail\"]");
        targetDelete.ErrorCode.Should().Be(GameTargetErrorCodes.DeleteFailed);
        targetDelete.ErrorMessage.Should().Contain("target cannot be deleted");

        var update = await InvokeFailureAsync(
            runtime,
            "update",
            "check",
            "[\"update-fail\"]");
        update.ErrorCode.Should().Be(GameUpdateErrorCodes.GameRunning);
        update.ErrorMessage.Should().Contain("game is running");

        var unknown = await InvokeFailureAsync(
            runtime,
            "gameVersions",
            "list",
            "[\"throw\"]");
        unknown.ErrorCode.Should().Be("game.capability-failed");
        unknown.ErrorMessage.Should().Contain("broad versions boom");

        var tooLarge = await InvokeFailureAsync(
            runtime,
            "contentPack",
            "listGenerations",
            "[\"large\"]");
        tooLarge.ErrorCode.Should().Be("result.too-large");
    }

    [Fact]
    public async Task Invocation_RejectsUnknownCapabilitiesMissingCapabilitiesAndMalformedRequests()
    {
        using var temp = new TempRoot();
        await using var runtime = await GuestModuleRuntime.StartAsync(
            Config(temp).ToJson(),
            new FakeHostTransport());

        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "bogus", "check", "[]"),
            "game.capability-unknown");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:broad-plain","capability":"contentEdit","method":"setEnabled","arguments":[{}]}"""),
            "game.capability-missing");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:broad-plain","capability":"contentConflict","method":"aliases","arguments":[]}"""),
            "game.capability-missing");
        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "contentEdit", "bogus", "[]"),
            "game.capability-method");
        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "contentConflict", "aliases", "[]"),
            "game.capability-method");
        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "contentDeployment", "inspect", "[\"default\"]"),
            "game.argument-invalid");
        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "contentDeployment", "inspect", "[\"default\",\"yes\"]"),
            "game.argument-invalid");
        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "targetSwitch", "select", "[5]"),
            "game.argument-invalid");
        TestSupport.ShouldFail(
            await InvokeAsync(
                runtime,
                "contentInstaller",
                "plan",
                """["default","/tmp/a.zip",{"not":"an-array"},{}]"""),
            "game.argument-invalid");
        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "contentDeployment", "inspect", "[\"default\",true,\"extra\"]"),
            "game.argument-invalid");
        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "save", "get", "[null]"),
            "game.argument-invalid");

        var manyArguments = "[" + string.Join(",", Enumerable.Repeat("null", 17)) + "]";
        TestSupport.ShouldFail(
            await InvokeAsync(runtime, "backup", "describe", manyArguments),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:broad","capability":"backup","method":"describe","arguments":[],"extra":true}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:broad","gameId":"eco:broad","capability":"backup","method":"describe","arguments":[]}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync(
                """{"gameId":"eco:broad","capability":"backup","method":"describe","arguments":[{"nested":null,"nested":null}]}"""),
            "request.invalid");
        TestSupport.ShouldFail(
            await runtime.InvokeGameCapabilityJsonAsync("not-json"),
            "request.invalid");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await FluentActions.Awaiting(() => InvokeAsync(
                runtime,
                "backup",
                "describe",
                "[]",
                cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Registration_FailsClosedForInvalidMetadata()
    {
        using var oversizedTemp = new TempRoot();
        var oversized = await FluentActions.Awaiting(() => GuestModuleRuntime.StartAsync(
                Config(
                    oversizedTemp,
                    entry: "Re.Sandbox.Guest.Fixture.InvalidMetadataFixtureModule",
                    moduleId: "fixture-invalid-meta").ToJson(),
                new FakeHostTransport()))
            .Should().ThrowAsync<GuestModuleLoadException>();
        oversized.Which.Message.Should().Contain("more than 64 aliases");

        using var nullEditsTemp = new TempRoot();
        var nullEdits = await FluentActions.Awaiting(() => GuestModuleRuntime.StartAsync(
                Config(
                    nullEditsTemp,
                    entry: "Re.Sandbox.Guest.Fixture.NullEditsFixtureModule",
                    moduleId: "fixture-null-edits").ToJson(),
                new FakeHostTransport()))
            .Should().ThrowAsync<GuestModuleLoadException>();
        nullEdits.Which.Message.Should().Contain("null content edit metadata");

        using var brokenTemp = new TempRoot();
        var broken = await FluentActions.Awaiting(() => GuestModuleRuntime.StartAsync(
                Config(
                    brokenTemp,
                    entry: "Re.Sandbox.Guest.Fixture.BrokenMetadataFixtureModule",
                    moduleId: "fixture-broken-meta").ToJson(),
                new FakeHostTransport()))
            .Should().ThrowAsync<GuestModuleLoadException>();
        broken.Which.Message.Should().Contain("conflict kind metadata is invalid");
        broken.Which.Message.Should().Contain("broad conflict map unavailable");
    }

    private static Task<string> InvokeAsync(
        GuestModuleRuntime runtime,
        string capability,
        string method,
        string argumentsJson,
        CancellationToken ct = default) =>
        runtime.InvokeGameCapabilityJsonAsync(
            $$"""{"gameId":"{{BroadGameId}}","capability":"{{capability}}","method":"{{method}}","arguments":{{argumentsJson}}}""",
            ct);

    private static async Task<GuestHostCallReply> InvokeFailureAsync(
        GuestModuleRuntime runtime,
        string capability,
        string method,
        string argumentsJson)
    {
        var reply = TestSupport.Reply(await InvokeAsync(runtime, capability, method, argumentsJson));
        reply.Ok.Should().BeFalse();
        return reply;
    }
}
