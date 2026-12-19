using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Application.Product;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Application.Tests.Api;

public sealed class SettingsContractsAndGuardsTests
{
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    private static ApplicationRuntime Runtime(Action<ApplicationApiDependencies>? configure = null)
    {
        var games = new GameStatusRegistry();
        games.Add(new ApiFakeGame(ApiFixtures.Status()));
        var deps = new ApplicationApiDependencies
        {
            Games = games,
            Targets = new GameTargetRegistry(games),
            Settings = new ApiFakeSettings(),
            LocalIdentities = new ApiFakeLocalIdentities(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        };
        configure?.Invoke(deps);
        return ApplicationRuntime.Create(deps);
    }

    [Fact]
    public async Task Settings_snapshot_get_and_set_validate_keys_and_value_kinds()
    {
        var runtime = Runtime();
        var snapshot = await runtime.Api.GetSettingsAsync();
        snapshot.CatalogGeneration.Should().Be("gen-1");
        snapshot.StateRevision.Should().Be(0);
        snapshot.DaemonEpoch.Should().Be(runtime.State.Snapshot().DaemonEpoch);
        snapshot.Settings.Should().Contain(item => item.Key == ProductSettingKeys.TrustMode
            && item.ValueKind == "enum");
        snapshot.Settings.Should().Contain(item => item.Key == ProductSettingKeys.UpdateChannel);

        var one = await runtime.Api.GetSettingAsync(ProductSettingKeys.TrustMode);
        one.Value.Should().Be("permissive");

        var invalid = () => runtime.Api.SetSettingAsync(
            ProductSettingKeys.UpdateChannel, "nightly", WriteGrant);
        (await invalid.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("SETTINGS_INVALID_VALUE");

        var unknown = () => runtime.Api.GetSettingAsync("no.such.key");
        (await unknown.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("SETTINGS_UNKNOWN_KEY");

        var changed = await runtime.Api.SetSettingAsync(
            ProductSettingKeys.UpdateChannel, "beta", WriteGrant);
        changed.Value.Should().Be("beta");
        changed.Source.Should().Be("store");
        runtime.State.Snapshot().Revision.Should().Be(1);
    }

    [Fact]
    public async Task Trust_mode_change_emits_catalog_changed_and_other_settings_emit_domain_change()
    {
        var runtime = Runtime();
        var initial = runtime.State.Snapshot();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var watcher = runtime.Api.WatchStateAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch), null, cts.Token)
            .GetAsyncEnumerator();

        await runtime.Api.SetSettingAsync(ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        (await watcher.MoveNextAsync()).Should().BeTrue();
        var stale = watcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        stale.Reason.Should().Be("catalog.changed");
        var current = runtime.State.Snapshot();
        current.CatalogGeneration.Should().NotBe("gen-1");
        current.Revision.Should().Be(1);
        stale.CatalogGeneration.Should().Be(current.CatalogGeneration);

        await using var replay = runtime.Api.WatchStateAsync(
                new StateCursor(0, current.CatalogGeneration, current.DaemonEpoch), null, cts.Token)
            .GetAsyncEnumerator();
        (await replay.MoveNextAsync()).Should().BeTrue();
        var catalog = replay.Current.Should().BeOfType<CatalogChangedEvent>().Subject;
        catalog.TrustMode.Should().Be("pinned");
        catalog.CatalogGeneration.Should().Be(current.CatalogGeneration);
        catalog.CatalogDigest.Should().NotBe("digest-1");

        await runtime.Api.SetSettingAsync(ProductSettingKeys.UpdateChannel, "beta", WriteGrant);
        (await replay.MoveNextAsync()).Should().BeTrue();
        replay.Current.Should().BeOfType<DomainChangedEvent>()
            .Which.Domain.Should().Be("settings");
    }

    [Fact]
    public async Task Trust_mode_reload_contract_publishes_after_success_and_rolls_back_on_failure()
    {
        CatalogReloadRequest? observed = null;
        var runtime = Runtime(deps =>
        {
            deps.Settings = new ApiFakeSettings();
            deps.ReloadCatalog = (request, ct) =>
            {
                observed = request;
                return Task.FromResult(new CatalogReloadResult(
                    "gen-pinned", "digest-pinned", "pinned", "4", ["eco:test"]));
            };
        });
        var initial = runtime.State.Snapshot();
        var saved = await runtime.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        saved.Value.Should().Be("pinned");
        observed.Should().Be(new CatalogReloadRequest("pinned", "permissive"));
        var current = runtime.State.Snapshot();
        current.CatalogGeneration.Should().Be("gen-pinned");
        current.DaemonEpoch.Should().Be(initial.DaemonEpoch);
        current.Revision.Should().Be(1);
        var settings = await runtime.Api.GetSettingsAsync();
        settings.CatalogGeneration.Should().Be("gen-pinned");
        settings.StateRevision.Should().Be(1);
        runtime.Dependencies.CatalogGeneration.Should().Be("gen-1",
            "generation dependencies must not be the source of the advertised catalog identity");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var replay = runtime.Api.WatchStateAsync(
                new StateCursor(0, current.CatalogGeneration, current.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator();
        (await replay.MoveNextAsync()).Should().BeTrue();
        var catalog = replay.Current.Should().BeOfType<CatalogChangedEvent>().Subject;
        catalog.CatalogGeneration.Should().Be("gen-pinned");
        catalog.CatalogDigest.Should().Be("digest-pinned");
        catalog.TrustMode.Should().Be("pinned");
        catalog.ChangedModules.Should().Contain("eco:test");

        var failing = Runtime(deps =>
        {
            deps.Settings = new ApiFakeSettings();
            deps.ReloadCatalog = (_, _) =>
                throw new InvalidOperationException("reload exploded password=reload-secret");
        });
        var before = failing.State.Snapshot();
        var change = () => failing.Api.SetSettingAsync(
            ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        var error = (await change.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
        error.Details!["reason"].Should().NotContain("reload-secret");
        (await failing.Api.GetSettingAsync(ProductSettingKeys.TrustMode)).Value
            .Should().Be("permissive");
        failing.State.Snapshot().Should().Be(before);

        var mismatched = Runtime(deps =>
        {
            deps.Settings = new ApiFakeSettings();
            deps.ReloadCatalog = (_, _) => Task.FromResult(new CatalogReloadResult(
                "gen-bad", "digest-bad", "permissive", "4"));
        });
        var badBefore = mismatched.State.Snapshot();
        var badChange = () =>
            mismatched.Api.SetSettingAsync(ProductSettingKeys.TrustMode, "pinned", WriteGrant);
        (await badChange.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
        (await mismatched.Api.GetSettingAsync(ProductSettingKeys.TrustMode)).Value
            .Should().Be("permissive");
        mismatched.State.Snapshot().Should().Be(badBefore);
    }

    [Fact]
    public async Task Settings_and_identity_mutations_require_planless_write_consent_without_side_effects()
    {
        var reloads = 0;
        var runtime = Runtime(deps =>
        {
            deps.Settings = new ApiFakeSettings();
            deps.LocalIdentities = new ApiFakeLocalIdentities(
                new LocalIdentity("local-1", "Default", ApiFixtures.Start, ApiFixtures.Start));
            deps.ReloadCatalog = (request, ct) =>
            {
                reloads++;
                return Task.FromResult(new CatalogReloadResult(
                    $"gen-{request.TrustMode}",
                    $"digest-{request.TrustMode}",
                    request.TrustMode,
                    "4"));
            };
        });
        var before = runtime.State.Snapshot();

        foreach (var (key, value) in new[]
                 {
                     (ProductSettingKeys.UpdateChannel, "beta"),
                     (ProductSettingKeys.TrustMode, "pinned"),
                 })
        {
            var missing = () => runtime.Api.SetSettingAsync(key, value, new ConsentGrant());
            (await missing.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

            var incomplete = () => runtime.Api.SetSettingAsync(
                key, value, new ConsentGrant(Granted: [EffectKind.Delete]));
            (await incomplete.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

            var stale = () => runtime.Api.SetSettingAsync(
                key,
                value,
                new ConsentGrant("stale-plan", "stale-hash", [EffectKind.Write]));
            (await stale.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        }

        var renameMissing = () => runtime.Api.RenameLocalIdentityAsync("Player", new ConsentGrant());
        (await renameMissing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var renameIncomplete = () => runtime.Api.RenameLocalIdentityAsync(
            "Player", new ConsentGrant(Granted: [EffectKind.Delete]));
        (await renameIncomplete.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var renameStale = () => runtime.Api.RenameLocalIdentityAsync(
            "Player",
            new ConsentGrant("stale-plan", "stale-hash", [EffectKind.Write]));
        (await renameStale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        reloads.Should().Be(0, "a refused trust-mode change must not reload or roll back catalog");
        (await runtime.Api.GetSettingAsync(ProductSettingKeys.UpdateChannel)).Value
            .Should().Be("stable");
        (await runtime.Api.GetSettingAsync(ProductSettingKeys.TrustMode)).Value
            .Should().Be("permissive");
        (await runtime.Api.GetLocalIdentityAsync())!.DisplayName.Should().Be("Default");
        runtime.State.Snapshot().Should().Be(before);

        var changed = await runtime.Api.SetSettingAsync(
            ProductSettingKeys.UpdateChannel, "beta", WriteGrant);
        changed.Value.Should().Be("beta");
        var renamed = await runtime.Api.RenameLocalIdentityAsync("Player", WriteGrant);
        renamed.DisplayName.Should().Be("Player");
    }

    [Fact]
    public async Task Local_identity_reads_and_renames_and_missing_capabilities_fail_closed()
    {
        var runtime = Runtime(deps => deps.LocalIdentities = new ApiFakeLocalIdentities(
            new LocalIdentity("local-1", "Default", ApiFixtures.Start, ApiFixtures.Start)));
        (await runtime.Api.GetLocalIdentityAsync())!.DisplayName.Should().Be("Default");
        var renamed = await runtime.Api.RenameLocalIdentityAsync("Player", WriteGrant);
        renamed.DisplayName.Should().Be("Player");

        var missing = Runtime(deps =>
        {
            deps.Settings = null;
            deps.LocalIdentities = null;
        });
        var missingSettings = () => missing.Api.GetSettingsAsync();
        (await missingSettings.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        var missingIdentity = () => missing.Api.GetLocalIdentityAsync();
        (await missingIdentity.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
    }

    [Fact]
    public void Api_redaction_masks_secret_keys_and_inline_assignments()
    {
        var details = ApiRedaction.Redact(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["username"] = "alice",
            ["accessToken"] = "token-value",
            ["password"] = "hunter2",
        })!;
        details["username"].Should().Be("alice");
        details["accessToken"].Should().Be("***");
        details["password"].Should().Be("***");

        var error = ApiRedaction.Redact(new ApiError(
            "account.failed",
            "password=hunter2 rejected token: abc123 {\"secret\":\"s3\"} Authorization Bearer b3ar",
            Details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["apiKey"] = "key-value",
                ["nested"] = "refresh_token=rotating-value",
                ["note"] = "token: value-with-space",
            }));
        error.Message.Should().NotContain("hunter2")
            .And.NotContain("abc123")
            .And.NotContain("s3")
            .And.NotContain("b3ar");
        error.Details!["apiKey"].Should().Be("***");
        error.Details["nested"].Should().NotContain("rotating-value");
        error.Details["note"].Should().NotContain("value-with-space");

        var quoted = ApiRedaction.RedactText(
            "password=\"two word secret\" token='single word secret' api_key=plain-secret");
        quoted.Should().NotContain("two word secret")
            .And.NotContain("word secret")
            .And.NotContain("single word secret")
            .And.NotContain("plain-secret");
        quoted.Should().Contain("\"***\"").And.Contain("'***'");

        var outcome = ApiRedaction.Redact(new LaunchOutcome(
            Approved: false,
            Started: false,
            Successful: false,
            ExitCode: null,
            Error: "password=outcome-secret",
            Consent: "consent for token: consent-secret",
            Caveat: "refresh_token=caveat-secret",
            Recovered: ["credential=recovered-secret"],
            Refusal: new LaunchRefusalView("launch.refused", "secret: refusal-secret"),
            RecoveryRequired: false,
            Diagnostics:
            [
                new ApiDiagnostic(
                    "x",
                    ApiSeverity.Error,
                    "token: diagnostic-secret",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["password"] = "detail-secret",
                    }),
            ],
            SessionId: "session",
            Detached: false));
        var serialized = JsonSerializer.Serialize(outcome, ApplicationApiJsonContext.Default.LaunchOutcome);
        serialized.Should().NotContain("outcome-secret")
            .And.NotContain("consent-secret")
            .And.NotContain("caveat-secret")
            .And.NotContain("recovered-secret")
            .And.NotContain("refusal-secret")
            .And.NotContain("diagnostic-secret")
            .And.NotContain("detail-secret");
    }

    [Fact]
    public void PromptAnswer_round_trips_through_the_generated_json_context()
    {
        var answer = new PromptAnswer(
            "op-1:p1",
            Confirmed: true,
            Text: "value",
            SelectedIndex: 2);
        var json = JsonSerializer.Serialize(answer, ApplicationApiJsonContext.Default.PromptAnswer);
        var roundTrip = JsonSerializer.Deserialize(
            json, ApplicationApiJsonContext.Default.PromptAnswer);
        roundTrip.Should().BeEquivalentTo(answer);
    }

    [Fact]
    public void Application_api_json_context_has_metadata_for_every_public_contract_type()
    {
        Type[] types =
        [
            typeof(PromptAnswer),
            typeof(PromptAnswerResult),
            typeof(StateCursor),
            typeof(StateEvent),
            typeof(DeploymentPurgePlanQuery),
            typeof(ContentUpdateCheckQuery),
            typeof(ContentUpdateCheckCommand),
            typeof(ContentUpdateCheckOutcome),
            typeof(LauncherContentDeploymentVerification),
            typeof(OperationFinishedEvent),
            typeof(OperationResultContract),
            typeof(OperationOutcome<ContentUpdateCheckOutcome>),
            typeof(OperationOutcome<int>),
            typeof(OperationOutcome<long>),
            typeof(OperationOutcome<bool>),
            typeof(OperationOutcome<string>),
            typeof(Page<GameCard>),
            typeof(SettingsSnapshot),
            typeof(AccountsState),
        ];
        foreach (var type in types)
            ApplicationApiJsonContext.Default.GetTypeInfo(type).Should().NotBeNull(type.FullName);

        typeof(OperationFinishedEvent).GetProperty("Value").Should().BeNull(
            "terminal events carry a result contract, not a JsonElement payload");
        ApplicationApiJsonContext.Default.GetTypeInfo(typeof(JsonElement)).Should().BeNull(
            "JsonElement is not a registered wire contract");
        var contractIds = OperationResultContracts.All.Select(item => item.Id).ToArray();
        contractIds.Should().OnlyHaveUniqueItems();
        foreach (var contract in OperationResultContracts.All)
        {
            OperationResultContracts.TryResolveType(contract, out var type).Should().BeTrue(contract.Id);
            ApplicationApiJsonContext.Default.GetTypeInfo(type).Should().NotBeNull(contract.Id);
            OperationResultContracts.For(type).Should().Be(contract);
        }
        OperationResultContracts.TrySerialize(
                new UnregisteredGuardResult("x"),
                typeof(UnregisteredGuardResult),
                out var payload,
                out var failure)
            .Should().BeFalse();
        payload.Should().BeNull();
        failure!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
        OperationResultContracts.TryDeserialize<GameTarget>(
                "{}",
                new OperationResultContract("re.application.result.unknown"),
                out _,
                out var unsupported)
            .Should().BeFalse();
        unsupported!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);
    }

    private sealed record UnregisteredGuardResult(string Value);

    [Fact]
    public void Runtime_and_state_hub_require_closed_non_empty_catalog_identity()
    {
        var games = new GameStatusRegistry();
        var missing = () => ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = games,
            CatalogGeneration = "",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
        });
        missing.Should().Throw<ArgumentException>();

        var badTrust = () => ApplicationRuntime.Create(new ApplicationApiDependencies
        {
            Games = games,
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "unknown",
            ModuleContractVersion = "4",
        });
        badTrust.Should().Throw<ArgumentException>();

        var missingDigest = () => new StateHub("gen-1", "", "permissive", "4");
        missingDigest.Should().Throw<ArgumentException>();
        var badHubTrust = () => new StateHub("gen-1", "digest-1", "bogus", "4");
        badHubTrust.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Application_api_json_context_round_trips_snapshots_and_events_without_reflection()
    {
        var card = new GameCard(
            "eco:test",
            "Test Game",
            true,
            "all set",
            LauncherGameInstallState.Installed,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            [new GameReadinessStep("Setup", true)],
            [],
            new Dictionary<string, string>(),
            null,
            null,
            null,
            null,
            null,
            new NextAction("game.launch", "eco:test"),
            null);
        var json = JsonSerializer.Serialize(card, ApplicationApiJsonContext.Default.GameCard);
        var roundTrip = JsonSerializer.Deserialize(json, ApplicationApiJsonContext.Default.GameCard);
        roundTrip.Should().BeEquivalentTo(card);

        OperationEvent evt = new OperationLogEvent(
            "op", 1, ApiFixtures.Start, "info", "hello");
        var eventJson = JsonSerializer.Serialize(
            evt, ApplicationApiJsonContext.Default.OperationEvent);
        eventJson.Should().Contain("\"type\":\"log\"");
        var eventRoundTrip = JsonSerializer.Deserialize(
            eventJson, ApplicationApiJsonContext.Default.OperationEvent);
        eventRoundTrip.Should().BeOfType<OperationLogEvent>();

        var state = new StateEvent[]
        {
            new DomainChangedEvent(1, ApiFixtures.Start, "targets", "eco:test"),
            new ResyncRequiredEvent(2, ApiFixtures.Start, "catalog.changed"),
        };
        JsonSerializer.Serialize(
            (StateEvent)state[0], ApplicationApiJsonContext.Default.StateEvent)
            .Should().Contain("\"type\":\"domain-changed\"");
    }

    [Fact]
    public void Contracts_and_api_implementations_keep_presentation_and_argv_out()
    {
        var root = RepoRoot();
        var contractFiles = Directory.GetFiles(
            Path.Combine(root, "src", "Re.Product", "Api"), "*.cs");
        contractFiles.Should().NotBeEmpty();
        foreach (var file in contractFiles)
        {
            var text = File.ReadAllText(file);
            text.Should().NotContain("PresentationView", file)
                .And.NotContain("RichProductResult", file)
                .And.NotContain("ResultField", file)
                .And.NotContain("LauncherNextCommand", file)
                .And.NotContain("NextCommand", file)
                .And.NotContain("--yes", file)
                .And.NotContain("Spectre", file)
                .And.NotContain("Respect.CommandLine", file)
                .And.NotContain("Re.Cli.", file)
                .And.NotContain("Re.Daemon", file)
                .And.NotContain("JsonElement", file)
                .And.NotContain("payloadJson", file)
                .And.NotContain("dataJson", file);
        }

        var productProject = File.ReadAllText(
            Path.Combine(root, "src", "Re.Product", "Re.Product.csproj"));
        var productReferences = productProject
            .Split('\n')
            .Where(line => line.Contains("ProjectReference", StringComparison.Ordinal))
            .ToArray();
        foreach (var forbidden in new[]
                 {
                     "Re.Application", "Re.Cli", "Re.Host", "Re.Kernel", "Re.Daemon",
                     "Re.LauncherHost", "Re.Modules", "Re.Cli.UiKit",
                 })
        {
            productReferences.Should().NotContain(
                line => line.Contains(forbidden, StringComparison.Ordinal), forbidden);
        }

        var implementationFiles = Directory.GetFiles(
            Path.Combine(root, "src", "Re.Application", "Api"), "*.cs");
        implementationFiles.Should().NotBeEmpty();
        foreach (var file in implementationFiles)
        {
            var text = File.ReadAllText(file);
            text.Should().NotContain("PresentationView", file)
                .And.NotContain("RichProductResult", file)
                .And.NotContain("ResultField", file)
                .And.NotContain("Re.Cli", file)
                .And.NotContain("Re.Cli.UiKit", file)
                .And.NotContain("Spectre", file)
                .And.NotContain("Process.Start", file);
        }

        var cliStatus = File.ReadAllText(
            Path.Combine(root, "src", "Re.Cli", "Commands", "PlatformStatusCommand.cs"));
        cliStatus.Should().NotContain("class GameStatusProjection");
        File.Exists(Path.Combine(
                root, "src", "Re.Application", "Product", "GameStatusProjection.cs"))
            .Should().BeTrue();
        var projection = File.ReadAllText(Path.Combine(
            root, "src", "Re.Application", "Product", "GameStatusProjection.cs"));
        projection.Should().Contain("public static class GameStatusProjection");
    }

    [Fact]
    public void Application_and_product_api_source_paths_avoid_reflection_json_serialization()
    {
        var root = RepoRoot();
        var applicationApiFiles = Directory.GetFiles(
            Path.Combine(root, "src", "Re.Application", "Api"), "*.cs");
        applicationApiFiles.Should().NotBeEmpty();
        foreach (var file in applicationApiFiles)
        {
            var text = File.ReadAllText(file);
            text.Should().NotContain("JsonSerializer.", file);
            text.Should().NotContain("JsonSerializer.Serialize(secret", file);
        }

        var productApiFiles = Directory.GetFiles(
            Path.Combine(root, "src", "Re.Product", "Api"), "*.cs");
        productApiFiles.Should().NotBeEmpty();
        foreach (var file in productApiFiles)
        {
            foreach (var line in File.ReadAllLines(file))
            {
                if (!line.Contains("JsonSerializer.", StringComparison.Ordinal))
                    continue;
                (line.Contains(", info)", StringComparison.Ordinal)
                    || line.Contains("JsonTypeInfo", StringComparison.Ordinal)
                    || line.Contains("GetTypeInfo", StringComparison.Ordinal)
                    || line.Contains("ApplicationApiJsonContext.Default", StringComparison.Ordinal))
                    .Should().BeTrue(
                        $"{Path.GetFileName(file)} must pass source-generated JSON metadata: {line}");
            }
        }
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
