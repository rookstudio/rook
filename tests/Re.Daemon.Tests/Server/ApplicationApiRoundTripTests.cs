using System.Globalization;
using FluentAssertions;
using Re.Application;
using Re.Daemon;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.Daemon.Tests.Protocol;
using Re.LauncherHost;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class ApplicationApiRoundTripTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task Every_closed_call_discriminator_maps_to_a_typed_reply_or_domain_error()
    {
        var missing = Path.Combine(
            Path.GetTempPath(), "rook-trigger-absent-" + Guid.NewGuid().ToString("N"));
        using var triggerEnvironment = ApplicationInstallTriggerTestEnvironment.Acquire(
            missing, missing + "-discord", missing + "-epic");
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();

        var correlation = 100u;
        var checkedCalls = 0;
        foreach (var (call, type) in ProtocolTestData.Calls)
        {
            if (call is StatusCall or StopCall or DrainCall or CancelDrainCall or ReloadCall
                or WatchOperationCall or WatchStateCall)
            {
                continue;
            }
            var current = ++correlation;
            try
            {
                var reply = await raw.CallAsync(current, call).WaitAsync(Timeout);
                reply.Should().NotBeNull("{0} must produce a reply or a typed error", type);
            }
            catch (ApiException exception)
            {
                exception.Error.Code.Should().NotBeNullOrWhiteSpace("{0}", type);
                exception.Error.Code.Should().NotBe(DaemonErrorCodes.UnsupportedMethod);
                exception.Error.Code.Should().NotBe(DaemonErrorCodes.ProtocolMismatch);
                exception.Error.Code.Should().NotBe(DaemonErrorCodes.FrameMalformed);
                exception.Error.Code.Should().NotBe(DaemonErrorCodes.Overloaded);
                exception.Error.Code.Should().NotBe(DaemonErrorCodes.ShuttingDown);
            }
            checkedCalls++;
        }
        checkedCalls.Should().BeGreaterThanOrEqualTo(55);

        // The connection stayed open across every refusal; a normal typed call follows.
        var settings = await raw.CallAsync(++correlation, new GetSettingsCall()).WaitAsync(Timeout);
        settings.Should().BeOfType<SettingsReply>();
    }

    [Fact]
    public async Task Daemon_client_roundtrips_overview_game_targets_settings_and_start()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Running.Should().BeTrue();
        var generation = status.Snapshot!.CatalogGeneration;

        var overview = await client.GetOverviewAsync().WaitAsync(Timeout);
        overview.Games.Should().ContainSingle(
            card => card.GameId == ServerFixtureGame.GameIdValue);
        overview.CatalogGeneration.Should().Be(generation);

        var card = await client.GetGameAsync(ServerFixtureGame.GameIdValue).WaitAsync(Timeout);
        card.GameId.Should().Be(ServerFixtureGame.GameIdValue);
        card.DisplayName.Should().Be("Fixture Game");

        var doctor = await client.GetDoctorReportAsync().WaitAsync(Timeout);
        doctor.Should().NotBeNull();

        var targets = await client.QueryTargetsAsync(new TargetsQuery()).WaitAsync(Timeout);
        targets.Items.Should().ContainSingle(
            target => target.Id == ServerFixtureGame.TargetIdValue);
        targets.Generation.Should().Be(generation);

        var target = await client.GetTargetAsync(
            ServerFixtureGame.GameIdValue, ServerFixtureGame.TargetIdValue).WaitAsync(Timeout);
        target.Id.Should().Be(ServerFixtureGame.TargetIdValue);

        var plan = await client.PlanTargetSwitchAsync(
            ServerFixtureGame.GameIdValue, ServerFixtureGame.TargetIdValue).WaitAsync(Timeout);
        plan.CanApply.Should().BeTrue();
        plan.RequiredGrants.Should().Contain(EffectKind.Write);

        var checkpoints = await client.QueryCheckpointsAsync(new CheckpointQuery()).WaitAsync(Timeout);
        checkpoints.Items.Should().NotBeNull();

        var profiles = await client.QueryContentProfilesAsync(new ContentProfilesQuery())
            .WaitAsync(Timeout);
        profiles.Items.Should().ContainSingle(
            profile => profile.InstanceId == ServerFixtureGame.InstanceIdValue);

        var profile = await client.GetContentProfileAsync(
            ServerFixtureGame.GameIdValue, ServerFixtureGame.InstanceIdValue).WaitAsync(Timeout);
        profile.GameId.Should().Be(ServerFixtureGame.GameIdValue);

        var search = await client.SearchContentAsync(
            new ContentSearchQuery(
                "mod",
                GameId: ServerFixtureGame.GameIdValue,
                InstanceId: ServerFixtureGame.InstanceIdValue)).WaitAsync(Timeout);
        search.Items.Should().NotBeNull();

        var accountsError = await ClientTestData.CaptureApiExceptionAsync(
            () => client.QueryAccountsAsync().WaitAsync(Timeout));
        accountsError.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);

        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);
        settings.CatalogGeneration.Should().Be(generation);
        var setting = await client.GetSettingAsync(ProductSettingKeys.UpdateChannel)
            .WaitAsync(Timeout);
        setting.Key.Should().Be(ProductSettingKeys.UpdateChannel);
        var updated = await client.SetSettingAsync(
                ProductSettingKeys.UpdateChannel, "beta", WriteGrant)
            .WaitAsync(Timeout);
        updated.Value.Should().Be("beta");

        var operations = await client.QueryOperationsAsync(new OperationsQuery()).WaitAsync(Timeout);
        operations.Items.Should().BeEmpty();
        (await client.GetOperationAsync("op_missing").WaitAsync(Timeout)).Should().BeNull();
        (await client.GetOperationOutcomeAsync<GameTarget>("op_missing").WaitAsync(Timeout))
            .Should().BeNull();

        var cancelMissing = await ClientTestData.CaptureApiExceptionAsync(
            () => client.CancelOperationAsync("op_missing").WaitAsync(Timeout));
        cancelMissing.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
        var answerMissing = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AnswerPromptAsync("op_missing", new PromptAnswer("p1", Text: "x"))
                .WaitAsync(Timeout));
        answerMissing.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);

        // Real operation start: hold the game contribution inside the operation so a duplicate
        // start with the same idempotency key and fingerprint observes AlreadyRunning, while a
        // changed request under the same key is refused as operation.id-conflict.
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Game.SelectEntered = entered;
        fixture.Game.SelectRelease = release;
        var freshPlan = await client.PlanTargetSwitchAsync(
            ServerFixtureGame.GameIdValue, ServerFixtureGame.TargetIdValue).WaitAsync(Timeout);
        var consent = new ConsentGrant(freshPlan.PlanId, freshPlan.PlanHash, [EffectKind.Write]);
        var command = new TargetSelectCommand(
            ServerFixtureGame.GameIdValue, ServerFixtureGame.TargetIdValue, consent);
        var handle = await client.SelectTargetAsync(command, "idem-select-1").WaitAsync(Timeout);
        handle.OperationId.Should().StartWith("op_");
        handle.AlreadyRunning.Should().BeFalse();
        await entered.Task.WaitAsync(Timeout);

        var duplicate = await client.SelectTargetAsync(command, "idem-select-1").WaitAsync(Timeout);
        duplicate.OperationId.Should().Be(handle.OperationId);
        duplicate.AlreadyRunning.Should().BeTrue();

        release.TrySetResult();
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().NotBeNull();
        outcome.Value!.Active.Should().BeTrue();
        var duplicateOutcome = await duplicate.WaitAsync().WaitAsync(Timeout);
        duplicateOutcome.Status.Should().Be(OperationStatus.Succeeded);
        duplicateOutcome.OperationId.Should().Be(handle.OperationId);

        var summary = await client.GetOperationAsync(handle.OperationId).WaitAsync(Timeout);
        summary.Should().NotBeNull();
        summary!.Kind.Should().Be("target.select");
        summary.Status.Should().Be(OperationStatus.Succeeded);
        summary.ResultContract.Should().NotBeNull();
        summary.ResultContract!.Id.Should().Be("re.application.result.game-target");
        fixture.Game.SelectCalls.Should().Be(1);
        (await client.QueryOperationsAsync(new OperationsQuery()).WaitAsync(Timeout))
            .Items.Should().ContainSingle(item => item.OperationId == handle.OperationId);

        var writeConsent = new ConsentGrant(Granted: [EffectKind.Write]);
        _ = await client.CreateTargetAsync(
            new GameTargetCreateCommand(ServerFixtureGame.GameIdValue, "First name", Consent: writeConsent),
            "idem-conflict-1").WaitAsync(Timeout);
        var conflict = await ClientTestData.CaptureApiExceptionAsync(
            () => client.CreateTargetAsync(
                new GameTargetCreateCommand(
                    ServerFixtureGame.GameIdValue, "Second name", Consent: writeConsent),
                "idem-conflict-1").WaitAsync(Timeout));
        conflict.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);
    }

    [Fact]
    public async Task Daemon_dispatches_typed_module_install_plan_and_start_to_typed_refusal()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var request = new ModuleInstallRequest("external-sample", Version: "2.0.0");
        var planError = await ClientTestData.CaptureApiExceptionAsync(
            () => client.PlanModuleInstallAsync(request).WaitAsync(Timeout));
        planError.Error.Code.Should().Be(ModuleErrorCodes.RegistryUnsigned);

        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();
        var consent = new ConsentGrant(
            "module-plan", "module-hash", [EffectKind.Write, EffectKind.Network, EffectKind.Execute]);
        var installError = await ClientTestData.CaptureApiExceptionAsync(
            () => raw.CallAsync(
                901,
                new InstallModuleCall(request, consent, "module-install-key")));
        installError.Error.Code.Should().Be(ModuleErrorCodes.RegistryUnsigned);
        var operations = await client.QueryOperationsAsync(new OperationsQuery()).WaitAsync(Timeout);
        operations.Items.Should().BeEmpty(
            "a refused preflight must not start an operation");
    }

    [Fact]
    public async Task Daemon_client_roundtrips_read_only_module_inventory_detail_and_registry()
    {
        await using var fixture = await ServerFixture.CreateAsync(seedModule: true);
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var overview = await client.GetOverviewAsync().WaitAsync(Timeout);
        var generation = overview.CatalogGeneration;

        var modules = await client.QueryModulesAsync().WaitAsync(Timeout);
        modules.Generation.Should().Be(generation);
        modules.StateRevision.Should().Be(overview.StateRevision);
        modules.TrustMode.Should().Be("permissive");
        modules.HealthAvailable.Should().BeTrue();
        modules.Audit.Healthy.Should().BeTrue();
        modules.Warnings.Should().NotBeEmpty();
        var module = modules.Items.Should().ContainSingle(
            item => item.Id == "external-sample").Subject;
        module.Version.Should().Be("1.0.0");
        module.Kind.Should().Be("extension");
        module.Distribution.Should().Be("bundled");
        module.Execution.Should().Be("in-process");
        module.Origin.Should().Be("user");
        module.Verification.Should().Be("unsigned");
        module.Signed.Should().BeFalse();
        module.Root.Should().Be(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(fixture.Paths.UserModules)));
        module.Directory.Should().Be(
            Path.Combine(fixture.Paths.UserModules, "external-sample"));
        module.Health.Should().NotBeNull();
        module.Health!.State.Should().Be("loaded");
        module.Health.Plugins.Should().ContainKey("re.sample.external")
            .WhoseValue.Should().Be("active");

        var withoutHealth = await client.QueryModulesAsync(
            new ModulesQuery(IncludeHealth: false)).WaitAsync(Timeout);
        withoutHealth.HealthAvailable.Should().BeFalse();
        withoutHealth.Items.Should().OnlyContain(item => item.Health == null);

        var detail = await client.GetModuleAsync("external-sample").WaitAsync(Timeout);
        detail.Module.Id.Should().Be("external-sample");
        detail.Module.Health!.State.Should().Be("loaded");
        detail.TrustMode.Should().Be("permissive");
        detail.Audit.Healthy.Should().BeTrue();
        detail.HealthAvailable.Should().BeTrue();
        detail.CatalogGeneration.Should().Be(generation);
        detail.StateRevision.Should().Be(overview.StateRevision);

        var missing = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetModuleAsync("missing").WaitAsync(Timeout));
        missing.Error.Code.Should().Be(ModuleErrorCodes.NotFound);

        var registry = await client.QueryModuleRegistryAsync().WaitAsync(Timeout);
        registry.Generation.Should().Be(generation);
        registry.StateRevision.Should().Be(overview.StateRevision);
        registry.Name.Should().Be("Fixture Registry");
        var offer = registry.Items.Should().ContainSingle(
            item => item.Id == "external-sample").Subject;
        offer.Version.Should().Be("2.0.0");
        offer.Kind.Should().Be("extension");
        offer.Installed.Should().BeTrue();
        offer.InstalledVersion.Should().Be("1.0.0");
        offer.UpdateAvailable.Should().BeTrue();
        offer.Triggers.Should().Equal("app-installed:discord", "app-installed:steam");
        offer.Dependencies.Should().BeEmpty();
        registry.Sources.Should().ContainSingle(
            source => source.Name == "Fixture Registry");
    }

    [Fact]
    public async Task Daemon_client_roundtrips_application_install_triggers_and_refresh_flag()
    {
        var root = Directory.CreateTempSubdirectory("rook-daemon-triggers-").FullName;
        try
        {
            var steam = Directory.CreateDirectory(Path.Combine(root, "steam")).FullName;
            using var triggerEnvironment = ApplicationInstallTriggerTestEnvironment.Acquire(
                steam,
                Path.Combine(root, "missing-discord"),
                Path.Combine(root, "missing-epic"));
            await using var fixture = await ServerFixture.CreateAsync();
            await fixture.StartServerAsync();
            await using var client = fixture.CreateClient();

            var first = await client.QueryApplicationInstallTriggersAsync().WaitAsync(Timeout);
            first.Triggers.Should().Equal(ApplicationTriggerIds.AppInstalledSteam);
            first.FromCache.Should().BeFalse();

            var cached = await client.QueryApplicationInstallTriggersAsync().WaitAsync(Timeout);
            cached.Triggers.Should().Equal(ApplicationTriggerIds.AppInstalledSteam);
            cached.FromCache.Should().BeTrue();
            cached.ObservedAt.Should().Be(first.ObservedAt);

            Directory.Delete(steam);
            var refreshed = await client.QueryApplicationInstallTriggersAsync(refresh: true)
                .WaitAsync(Timeout);
            refreshed.Triggers.Should().BeEmpty();
            refreshed.FromCache.Should().BeFalse();

            await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
            raw.Hello.Should().NotBeNull();
            var rawReply = await raw.CallAsync(
                905, new QueryApplicationInstallTriggersCall(false)).WaitAsync(Timeout);
            rawReply.Should().BeOfType<ApplicationInstallTriggersReply>()
                .Which.Value.Triggers.Should().BeEmpty();
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task Daemon_maps_an_unloadable_registry_to_typed_registry_unavailable()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        foreach (var path in fixture.RegistryCachePaths)
        {
            File.WriteAllText(
                path,
                "{\"kind\":\"re.module-registry\",\"schemaVersion\":999}");
        }
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.QueryModuleRegistryAsync().WaitAsync(Timeout));
        error.Error.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);
        error.Error.Details.Should().ContainKey("reason");
        error.Error.Details!["reason"].Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Daemon_rejects_invalid_module_ids_and_defaults_null_module_queries()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();

        var defaults = await raw.CallAsync(101, new QueryModulesCall(null)).WaitAsync(Timeout);
        var snapshot = defaults.Should().BeOfType<ModulesReply>().Which.Value;
        snapshot.HealthAvailable.Should().BeTrue();
        snapshot.Items.Should().BeEmpty();

        var invalid = await ClientTestData.CaptureApiExceptionAsync(
            () => raw.CallAsync(102, new GetModuleCall("  ")).WaitAsync(Timeout));
        invalid.Error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);

        var registry = await raw.CallAsync(
            103, new QueryModuleRegistryCall(null)).WaitAsync(Timeout);
        registry.Should().BeOfType<ModuleRegistryReply>()
            .Which.Value.Items.Should().ContainSingle(
                offer => offer.Id == "external-sample");
    }

    [Fact]
    public async Task Outcome_union_roundtrips_registered_scalar_and_product_results()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        var generation = fixture.Server!.Launcher.Generations.Current;

        async Task<string> StartAsync<T>(T value, string key)
        {
            var handle = await generation.StartOperationAsync<T>(
                key,
                "outcome-test:" + key,
                "Outcome " + key,
                "test.outcome",
                (_, _) => Task.FromResult(HostedOperationOutcome<T>.Success(value)));
            return handle.OperationId;
        }

        var intId = await StartAsync(42, "int");
        var longId = await StartAsync(9_000_000_000L, "long");
        var boolId = await StartAsync(true, "bool");
        var stringId = await StartAsync("typed value", "string");
        var targetId = await StartAsync(ServerFixtureGame.Target(), "target");

        (await client.GetOperationOutcomeAsync<int>(intId).WaitAsync(Timeout))!
            .Value.Should().Be(42);
        (await client.GetOperationOutcomeAsync<long>(longId).WaitAsync(Timeout))!
            .Value.Should().Be(9_000_000_000L);
        (await client.GetOperationOutcomeAsync<bool>(boolId).WaitAsync(Timeout))!
            .Value.Should().BeTrue();
        (await client.GetOperationOutcomeAsync<string>(stringId).WaitAsync(Timeout))!
            .Value.Should().Be("typed value");
        (await client.GetOperationOutcomeAsync<GameTarget>(targetId).WaitAsync(Timeout))!
            .Value!.Id.Should().Be(ServerFixtureGame.TargetIdValue);

        var mismatch = (await client.GetOperationOutcomeAsync<string>(targetId)
            .WaitAsync(Timeout))!;
        mismatch.IsSuccess.Should().BeFalse();
        mismatch.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);
    }

    [Fact]
    public async Task Module_queries_follow_trust_policy_reloads()
    {
        await using var fixture = await ServerFixture.CreateAsync(seedModule: true);
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var permissive = await client.QueryModulesAsync().WaitAsync(Timeout);
        permissive.TrustMode.Should().Be("permissive");
        permissive.Items.Should().Contain(module => module.Id == "external-sample");
        permissive.Audit.Healthy.Should().BeTrue();
        var permissiveRegistry = await client.QueryModuleRegistryAsync().WaitAsync(Timeout);
        permissiveRegistry.Items.Should().Contain(offer => offer.Id == "external-sample");

        var updated = await client.SetSettingAsync(
                ProductSettingKeys.TrustMode, "pinned", WriteGrant)
            .WaitAsync(Timeout);
        updated.Value.Should().Be("pinned");
        var pinned = await client.QueryModulesAsync().WaitAsync(Timeout);
        pinned.TrustMode.Should().Be("pinned");
        pinned.Items.Should().NotContain(module => module.Id == "external-sample");
        pinned.Audit.Healthy.Should().BeFalse();
        pinned.Audit.Errors.Should().NotBeEmpty();
        var pinnedRegistry = await ClientTestData.CaptureApiExceptionAsync(
            () => client.QueryModuleRegistryAsync().WaitAsync(Timeout));
        pinnedRegistry.Error.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);

        var restoredSetting = await client.SetSettingAsync(
                ProductSettingKeys.TrustMode, "permissive", WriteGrant)
            .WaitAsync(Timeout);
        restoredSetting.Value.Should().Be("permissive");
        var restored = await client.QueryModulesAsync().WaitAsync(Timeout);
        restored.TrustMode.Should().Be("permissive");
        restored.Items.Should().Contain(module => module.Id == "external-sample");
        restored.Audit.Healthy.Should().BeTrue();
        var restoredRegistry = await client.QueryModuleRegistryAsync().WaitAsync(Timeout);
        restoredRegistry.Items.Should().Contain(offer => offer.Id == "external-sample");
    }

    [Fact]
    public async Task Daemon_reports_a_rejected_module_plugin_as_degraded_health()
    {
        await using var fixture = await ServerFixture.CreateAsync(seedConflictPlugin: true);
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var page = await client.QueryModulesAsync().WaitAsync(Timeout);
        var module = page.Items.Should().ContainSingle(
            item => item.Id == "external-conflict").Subject;
        module.Health.Should().NotBeNull();
        module.Health!.State.Should().Be("degraded");
        module.Health.Plugins.Should().ContainKey("re.platform.playstats")
            .WhoseValue.Should().Be("rejected");
        module.Health.Errors.Should().Contain(
            error => error.Contains("already registered", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Daemon_reports_duplicate_root_module_ids_and_refuses_detail_lookup()
    {
        await using var fixture = await ServerFixture.CreateAsync(seedDuplicateRoot: true);
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var page = await client.QueryModulesAsync().WaitAsync(Timeout);
        page.DuplicateIds.Should().Contain("external-sample");
        page.Items.Should().ContainSingle(item => item.Id == "external-sample");
        page.Audit.Healthy.Should().BeFalse();
        page.Audit.Errors.Should().Contain(
            error => error.Contains("installed twice", StringComparison.Ordinal));

        var detail = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetModuleAsync("external-sample").WaitAsync(Timeout));
        detail.Error.Code.Should().Be(ModuleErrorCodes.DuplicateId);
    }

    [Fact]
    public async Task Daemon_pages_module_registry_and_rejects_a_stale_cursor()
    {
        await using var fixture = await ServerFixture.CreateAsync(
            seedModule: true, registryOffers: 3);
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        var overview = await client.GetOverviewAsync().WaitAsync(Timeout);

        var first = await client.QueryModuleRegistryAsync(
            new ModuleRegistryQuery(Page: new PageRequest(2))).WaitAsync(Timeout);
        first.Items.Should().HaveCount(2);
        first.NextCursor.Should().NotBeNullOrWhiteSpace();
        first.Generation.Should().Be(overview.CatalogGeneration);
        first.StateRevision.Should().Be(overview.StateRevision);

        var second = await client.QueryModuleRegistryAsync(
            new ModuleRegistryQuery(Page: new PageRequest(2, first.NextCursor))).WaitAsync(Timeout);
        second.Items.Should().ContainSingle();
        second.NextCursor.Should().BeNull();

        var staleFirst = await client.QueryModuleRegistryAsync(
            new ModuleRegistryQuery(Page: new PageRequest(2))).WaitAsync(Timeout);
        var updated = await client.SetSettingAsync(
                ProductSettingKeys.UpdateChannel, "beta", WriteGrant)
            .WaitAsync(Timeout);
        updated.Value.Should().Be("beta");
        var stale = await ClientTestData.CaptureApiExceptionAsync(
            () => client.QueryModuleRegistryAsync(
                new ModuleRegistryQuery(Page: new PageRequest(2, staleFirst.NextCursor)))
                .WaitAsync(Timeout));
        stale.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);
    }

    [Fact]
    public async Task Daemon_single_step_mutations_refuse_invalid_consent_without_mutating()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        var gameId = ServerFixtureGame.GameIdValue;
        var beforeSetting = (await client.GetSettingAsync(ProductSettingKeys.UpdateChannel)
            .WaitAsync(Timeout)).Value;
        var beforeTrust = (await client.GetSettingAsync(ProductSettingKeys.TrustMode)
            .WaitAsync(Timeout)).Value;
        var beforePolicy = (await client.QueryContentUpdatesAsync(
                new ContentUpdatesQuery(GameId: gameId)).WaitAsync(Timeout))
            .Items.Should().ContainSingle().Subject.Mode;

        var empty = new ConsentGrant();
        var wrongKind = new ConsentGrant(Granted: [EffectKind.Delete]);
        var staleWrite = new ConsentGrant("stale-plan", "stale-hash", [EffectKind.Write]);
        var staleLogin = new ConsentGrant(
            "stale-plan",
            "stale-hash",
            [EffectKind.Write, EffectKind.Network, EffectKind.Secret]);
        var incompleteLogin = new ConsentGrant(Granted: [EffectKind.Write, EffectKind.Network]);

        async Task RefuseAsync(Func<Task> call, string code)
        {
            var error = await ClientTestData.CaptureApiExceptionAsync(call);
            error.Error.Code.Should().Be(code);
        }

        foreach (var grant in new[] { empty, wrongKind })
        {
            await RefuseAsync(
                () => client.SetSettingAsync(
                    ProductSettingKeys.UpdateChannel, "beta", grant).WaitAsync(Timeout),
                ApiErrorCodes.ConsentRequired);
            await RefuseAsync(
                () => client.RenameLocalIdentityAsync("Player", grant).WaitAsync(Timeout),
                ApiErrorCodes.ConsentRequired);
            await RefuseAsync(
                () => client.SetContentUpdatePolicyAsync(new ContentUpdatePolicyCommand(
                    gameId,
                    new ContentUpdatePolicy(ContentUpdateModes.Always),
                    grant)).WaitAsync(Timeout),
                ApiErrorCodes.ConsentRequired);
            await RefuseAsync(
                () => client.SetAccountBindingAsync("consumer", "account", grant)
                    .WaitAsync(Timeout),
                ApiErrorCodes.ConsentRequired);
            await RefuseAsync(
                () => client.StartLoginAsync(
                    new AccountLoginCommand("offline"), grant).WaitAsync(Timeout),
                ApiErrorCodes.ConsentRequired);
            await RefuseAsync(
                () => client.RefreshAccountAsync("account", grant).WaitAsync(Timeout),
                ApiErrorCodes.ConsentRequired);
        }

        await RefuseAsync(
            () => client.StartLoginAsync(
                new AccountLoginCommand("offline"), incompleteLogin).WaitAsync(Timeout),
            ApiErrorCodes.ConsentRequired);
        await RefuseAsync(
            () => client.RefreshAccountAsync("account", incompleteLogin).WaitAsync(Timeout),
            ApiErrorCodes.ConsentRequired);

        foreach (var grant in new[] { staleWrite, staleLogin })
        {
            await RefuseAsync(
                () => client.SetSettingAsync(
                    ProductSettingKeys.UpdateChannel, "beta", grant).WaitAsync(Timeout),
                ApiErrorCodes.ConsentPlanMismatch);
            await RefuseAsync(
                () => client.RenameLocalIdentityAsync("Player", grant).WaitAsync(Timeout),
                ApiErrorCodes.ConsentPlanMismatch);
            await RefuseAsync(
                () => client.SetContentUpdatePolicyAsync(new ContentUpdatePolicyCommand(
                    gameId,
                    new ContentUpdatePolicy(ContentUpdateModes.Always),
                    grant)).WaitAsync(Timeout),
                ApiErrorCodes.ConsentPlanMismatch);
            await RefuseAsync(
                () => client.SetAccountBindingAsync("consumer", "account", grant)
                    .WaitAsync(Timeout),
                ApiErrorCodes.ConsentPlanMismatch);
            await RefuseAsync(
                () => client.StartLoginAsync(
                    new AccountLoginCommand("offline"), grant).WaitAsync(Timeout),
                ApiErrorCodes.ConsentPlanMismatch);
            await RefuseAsync(
                () => client.RefreshAccountAsync("account", grant).WaitAsync(Timeout),
                ApiErrorCodes.ConsentPlanMismatch);
        }

        (await client.GetSettingAsync(ProductSettingKeys.UpdateChannel).WaitAsync(Timeout))
            .Value.Should().Be(beforeSetting);
        (await client.GetSettingAsync(ProductSettingKeys.TrustMode).WaitAsync(Timeout))
            .Value.Should().Be(beforeTrust);
        (await client.QueryContentUpdatesAsync(new ContentUpdatesQuery(GameId: gameId))
                .WaitAsync(Timeout))
            .Items.Should().ContainSingle().Which.Mode.Should().Be(beforePolicy);
        (await client.QueryOperationsAsync(new OperationsQuery(IncludeFinished: true))
                .WaitAsync(Timeout)).Items.Should().BeEmpty();

        var updated = await client.SetSettingAsync(
                ProductSettingKeys.UpdateChannel, "beta", WriteGrant)
            .WaitAsync(Timeout);
        updated.Value.Should().Be("beta");
        var stored = await client.SetContentUpdatePolicyAsync(new ContentUpdatePolicyCommand(
            gameId,
            new ContentUpdatePolicy(ContentUpdateModes.Always),
            WriteGrant)).WaitAsync(Timeout);
        stored.Mode.Should().Be(ContentUpdateModes.Always);
    }

    [Fact]
    public async Task Old_payloads_missing_consent_fail_closed_without_executing()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var gameId = ServerFixtureGame.GameIdValue;
        await using var client = fixture.CreateClient();
        var beforeSetting = (await client.GetSettingAsync(ProductSettingKeys.UpdateChannel)
            .WaitAsync(Timeout)).Value;
        var beforePolicy = (await client.QueryContentUpdatesAsync(
                new ContentUpdatesQuery(GameId: gameId)).WaitAsync(Timeout))
            .Items.Should().ContainSingle().Subject.Mode;

        var correlation = 700u;
        var oldPayloads = new[]
        {
            "{\"type\":\"set-setting\",\"key\":\"updates.channel\",\"value\":\"beta\"}",
            "{\"type\":\"set-account-binding\",\"consumerId\":\"consumer\",\"accountId\":\"account\"}",
            "{\"type\":\"rename-local-identity\",\"displayName\":\"Player\"}",
            "{\"type\":\"start-login\",\"command\":{\"provider\":\"offline\"},"
                + "\"idempotencyKey\":\"act_0123456789abcdef0123456789abcdef\"}",
            "{\"type\":\"refresh-account\",\"accountId\":\"account\","
                + "\"idempotencyKey\":\"act_0123456789abcdef0123456789abcdef\"}",
        };
        foreach (var json in oldPayloads)
        {
            await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
            raw.Hello.Should().NotBeNull();
            var error = await ClientTestData.CaptureApiExceptionAsync(
                () => raw.CallRawJsonAsync(++correlation, json).WaitAsync(Timeout));
            error.Error.Code.Should().Be(DaemonErrorCodes.FrameMalformed, "payload {0}", json);
        }

        foreach (var json in new[]
                 {
                     "{\"type\":\"set-content-update-policy\",\"command\":"
                         + "{\"gameId\":\"eco:fixture\",\"policy\":{\"mode\":\"always\"}}}",
                     "{\"type\":\"set-content-update-policy\",\"command\":"
                         + "{\"gameId\":\"eco:fixture\",\"policy\":{\"mode\":\"always\"},"
                         + "\"consent\":null}}",
                 })
        {
            await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
            raw.Hello.Should().NotBeNull();
            var error = await ClientTestData.CaptureApiExceptionAsync(
                () => raw.CallRawJsonAsync(++correlation, json).WaitAsync(Timeout));
            error.Error.Code.Should().BeOneOf(
                DaemonErrorCodes.FrameMalformed, ApiErrorCodes.ConsentRequired);
        }

        (await client.GetSettingAsync(ProductSettingKeys.UpdateChannel).WaitAsync(Timeout))
            .Value.Should().Be(beforeSetting);
        (await client.QueryContentUpdatesAsync(new ContentUpdatesQuery(GameId: gameId))
                .WaitAsync(Timeout))
            .Items.Should().ContainSingle().Which.Mode.Should().Be(beforePolicy);
    }

    [Fact]
    public async Task Daemon_client_roundtrips_instance_diagnostics_and_bounded_log_reads()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var report = await client.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery(
                    ServerFixtureGame.GameIdValue,
                    ServerFixtureGame.InstanceIdValue,
                    SourceId: "latest",
                    TailLines: 200))
            .WaitAsync(Timeout);
        report.GameId.Should().Be(ServerFixtureGame.GameIdValue);
        report.InstanceId.Should().Be(ServerFixtureGame.InstanceIdValue);
        report.FromLastRun.Should().BeFalse();
        report.Stale.Should().BeFalse();
        report.Findings.Should().ContainSingle(
            finding => finding.Code == "fixture.diagnostic"
                && finding.Severity == ApiSeverity.Warning);
        report.Sources.Should().ContainSingle(source => source.Id == "latest");
        report.CatalogGeneration.Should().NotBeNullOrWhiteSpace();
        report.DaemonEpoch.Should().NotBeNullOrWhiteSpace();

        var last = await client.GetLastInstanceDiagnosticsAsync(
                ServerFixtureGame.GameIdValue,
                ServerFixtureGame.InstanceIdValue)
            .WaitAsync(Timeout);
        last.Should().BeNull("no session-stop snapshot was persisted in this fixture");

        var tail = await client.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    ServerFixtureGame.GameIdValue,
                    ServerFixtureGame.InstanceIdValue,
                    SourceId: "latest",
                    TailLines: 50))
            .WaitAsync(Timeout);
        tail.Source.Should().NotBeNull();
        tail.Source!.Id.Should().Be("latest");
        tail.Lines.Should().NotBeEmpty();
        tail.Lines.Should().OnlyContain(line => !line.Text.Contains("secretfixturetoken123"));
        tail.Lines.Should().Contain(line => line.Text.Contains("***"));

        var missingSource = await ClientTestData.CaptureApiExceptionAsync(
            () => client.ReadInstanceLogAsync(
                    new InstanceLogQuery(
                        ServerFixtureGame.GameIdValue,
                        ServerFixtureGame.InstanceIdValue,
                        SourceId: "not-declared"))
                .WaitAsync(Timeout));
        missingSource.Error.Code.Should().Be(DiagnosticErrorCodes.NoSource);
    }

    [Fact]
    public async Task Worst_case_diagnostics_and_log_replies_fit_the_ordinary_reply_frame()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await File.WriteAllTextAsync(
            fixture.Game.DiagnosticsLogPath,
            string.Join('\n', Enumerable.Repeat(new string('é', 2500), 300)) + "\n");
        fixture.Game.DiagnosticsFindings = Enumerable.Range(0, 100)
            .Select(index => new DiagnosticFinding(
                $"fixture.oversized{index:D3}",
                DiagnosticSeverities.Warning,
                new string('é', 300),
                new string('é', 1200))
            {
                Evidence = Enumerable.Range(0, 5)
                    .Select(line => new DiagnosticEvidence(
                        "latest",
                        line + 1,
                        new string('é', 500)))
                    .ToArray(),
            })
            .ToArray();
        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var tail = await client.ReadInstanceLogAsync(
                new InstanceLogQuery(
                    ServerFixtureGame.GameIdValue,
                    ServerFixtureGame.InstanceIdValue,
                    SourceId: "latest",
                    TailLines: 5000))
            .WaitAsync(Timeout);
        tail.Truncated.Should().BeTrue();
        tail.Lines.Should().NotBeEmpty().And.HaveCountLessThan(300);
        var logFrame = DaemonWireWriter.Prepare(
            DaemonFrameKind.Reply,
            1,
            new InstanceLogReply(tail));
        logFrame.Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);

        var report = await client.QueryInstanceDiagnosticsAsync(
                new InstanceDiagnosticsQuery(
                    ServerFixtureGame.GameIdValue,
                    ServerFixtureGame.InstanceIdValue,
                    SourceId: "latest",
                    TailLines: 200))
            .WaitAsync(Timeout);
        report.Truncated.Should().BeTrue();
        report.Findings.Should().NotBeEmpty().And.HaveCountLessThan(100);
        var reportFrame = DaemonWireWriter.Prepare(
            DaemonFrameKind.Reply,
            2,
            new InstanceDiagnosticsReply(report));
        reportFrame.Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);
    }

    [Fact]
    public void Bounded_module_page_reply_fits_the_ordinary_frame_limit()
    {
        var page = new ModulesPage(
            Enumerable.Range(0, 50)
                .Select(index => ClientTestData.ModuleInfo($"module-{index:D2}"))
                .ToArray(),
            NextCursor: "next-cursor",
            Generation: "catalog-1",
            StateRevision: 17,
            DaemonEpoch: "epoch-1",
            TrustMode: "permissive",
            Root: "/modules",
            BundledRoots: ["/bundle/modules"],
            Audit: ClientTestData.ModuleAudit(),
            Warnings: ["Modules run as trusted code."],
            DuplicateIds: [],
            HealthAvailable: true,
            ObservedAt: ProtocolTestData.At);

        var frame = DaemonWireWriter.Prepare(DaemonFrameKind.Reply, 1, new ModulesReply(page));

        frame.Body.Length.Should().BeLessThanOrEqualTo(DaemonLimits.MaxCallFrameBytes);
    }
}
