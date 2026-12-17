using System.Globalization;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.Daemon.Tests.Protocol;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class ApplicationApiRoundTripTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Every_closed_call_discriminator_maps_to_a_typed_reply_or_domain_error()
    {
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
        var updated = await client.SetSettingAsync(ProductSettingKeys.UpdateChannel, "beta")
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
}
