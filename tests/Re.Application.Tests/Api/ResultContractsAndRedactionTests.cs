using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Application.Operations;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Application.Tests.Api;

public sealed class ResultContractsAndRedactionTests
{
    private static ApplicationApiDependencies Deps()
    {
        var registry = new GameStatusRegistry();
        registry.Add(new ApiFakeGame(ApiFixtures.Status()));
        return new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Settings = new ApiFakeSettings(),
            LocalIdentities = new ApiFakeLocalIdentities(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        };
    }

    private sealed record UnregisteredGuardResult(string Value);

    [Fact]
    public void Registry_lookup_is_closed_and_never_synthesizes_ids()
    {
        OperationResultContracts.TryGet(typeof(GameTarget), out var gameTarget).Should().BeTrue();
        gameTarget.Id.Should().Be("re.application.result.game-target");
        OperationResultContracts.TryGet(typeof(ContentProfile), out _).Should().BeFalse(
            "a product type with source-generated metadata but no registry entry is not a contract");
        OperationResultContracts.TryGet(typeof(UnregisteredGuardResult), out _).Should().BeFalse();

        var unregistered = () => OperationResultContracts.For(typeof(ContentProfile));
        unregistered.Should().Throw<ArgumentException>();
        var noMetadata = () => OperationResultContracts.For(typeof(UnregisteredGuardResult));
        noMetadata.Should().Throw<ArgumentException>();

        OperationResultContracts.TryResolveType(
                new OperationResultContract("re.application.result.unknown"),
                out _)
            .Should().BeFalse();
        OperationResultContracts.TryResolveType(
                new OperationResultContract(gameTarget.Id, "schema-digest-mismatch"),
                out _)
            .Should().BeFalse();
    }

    [Fact]
    public void Serialize_rejects_metadata_types_outside_the_registry()
    {
        var profile = ApiFixtures.Profile();
        OperationResultContracts.TrySerialize(
                profile, typeof(ContentProfile), out var payload, out var error)
            .Should().BeFalse();
        payload.Should().BeNull();
        error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);

        OperationResultContracts.TrySerialize(
                new UnregisteredGuardResult("x"),
                typeof(UnregisteredGuardResult),
                out payload,
                out error)
            .Should().BeFalse();
        payload.Should().BeNull();
        error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
    }

    [Fact]
    public void Deserialize_validates_contract_before_null_payload_shortcut()
    {
        var gameTarget = OperationResultContracts.For(typeof(GameTarget));
        OperationResultContracts.TryDeserialize<GameTarget>(
                payload: null,
                contract: new OperationResultContract("re.application.result.unknown"),
                out _,
                out var unknown)
            .Should().BeFalse();
        unknown!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);

        OperationResultContracts.TryDeserialize<GameTarget>(
                payload: null, contract: null, out _, out var missing)
            .Should().BeFalse();
        missing!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);

        OperationResultContracts.TryDeserialize<GameTarget>(
                payload: null,
                contract: new OperationResultContract(gameTarget.Id, "schema-digest-mismatch"),
                out _,
                out var digestMismatch)
            .Should().BeFalse();
        digestMismatch!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);

        OperationResultContracts.TryDeserialize<ContentProfile>(
                payload: null,
                contract: new OperationResultContract("re.application.result.content-profile"),
                out _,
                out var unregisteredMetadata)
            .Should().BeFalse();
        unregisteredMetadata!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);

        OperationResultContracts.TryDeserialize<UnregisteredGuardResult>(
                payload: null, contract: gameTarget, out _, out var unregisteredType)
            .Should().BeFalse();
        unregisteredType!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);

        OperationResultContracts.TryDeserialize<GameTarget>(
                payload: null, contract: gameTarget, out var value, out var matched)
            .Should().BeTrue();
        value.Should().BeNull();
        matched.Should().BeNull();
    }

    [Fact]
    public void Deserialize_rejects_malformed_payloads_with_typed_unserializable_error()
    {
        var contract = OperationResultContracts.For(typeof(GameTarget));
        OperationResultContracts.TryDeserialize<GameTarget>(
                "{not-json", contract, out _, out var malformed)
            .Should().BeFalse();
        malformed!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
        malformed.Details!["contract"].Should().Be(contract.Id);

        OperationResultContracts.TryDeserialize<GameTarget>(
                "[]", contract, out _, out var wrongShape)
            .Should().BeFalse();
        wrongShape!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
    }

    [Fact]
    public async Task Live_and_reopened_mismatched_generic_outcome_fail_consistently()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var target = ApiFixtures.Status().Targets[0];
        var handle = await runtime.Operations.StartAsync<GameTarget>(
            "key-outcome-mismatch",
            "fp-outcome-mismatch",
            "Outcome mismatch",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<GameTarget>.Success(target)));
        (await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();

        var liveMatch = await runtime.Api.GetOperationOutcomeAsync<GameTarget>(handle.OperationId);
        liveMatch!.Status.Should().Be(OperationStatus.Succeeded);
        liveMatch.Value.Should().BeEquivalentTo(target);
        (await runtime.Api.GetOperationOutcomeAsync<GameTarget>("missing")).Should().BeNull();

        var liveMismatch = await runtime.Api.GetOperationOutcomeAsync<string>(handle.OperationId);
        liveMismatch.Should().NotBeNull();
        liveMismatch!.Status.Should().Be(OperationStatus.Failed);
        liveMismatch.Value.Should().BeNull();
        liveMismatch.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);
        liveMismatch.Diagnostics.Should().Contain(item =>
            item.Code == ApiErrorCodes.OperationResultUnsupported);

        var reopened = await ApplicationRuntime.CreateAsync(Deps(), store);
        var reopenMatch = await reopened.Api.GetOperationOutcomeAsync<GameTarget>(handle.OperationId);
        reopenMatch!.Status.Should().Be(OperationStatus.Succeeded);
        reopenMatch.Value.Should().BeEquivalentTo(target);
        var reopenMismatch = await reopened.Api.GetOperationOutcomeAsync<string>(handle.OperationId);
        reopenMismatch.Should().NotBeNull();
        reopenMismatch!.Status.Should().Be(OperationStatus.Failed);
        reopenMismatch.Value.Should().BeNull();
        reopenMismatch.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);
        reopenMismatch.Diagnostics.Should().Contain(item =>
            item.Code == ApiErrorCodes.OperationResultUnsupported);
    }

    private static async Task<OperationPromptEvent> WaitForPromptAsync(
        IApplicationApi api, string operationId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var watcher = api.WatchOperationAsync(operationId, 0, cts.Token)
            .GetAsyncEnumerator(cts.Token);
        while (await watcher.MoveNextAsync())
        {
            if (watcher.Current is OperationPromptEvent prompt)
                return prompt;
        }
        throw new InvalidOperationException("No prompt event was emitted.");
    }

    private static async Task<(OperationHandle<LaunchOutcome> Handle, string Payload)> RunLaunchWithSecretAsync(
        ApplicationRuntime runtime,
        IOperationStore store,
        string secret)
    {
        var handle = await runtime.Operations.StartAsync<LaunchOutcome>(
            "key-redact-" + Guid.NewGuid().ToString("n"),
            "fp-redact-" + Guid.NewGuid().ToString("n"),
            "Redact launch outcome",
            "test",
            async (context, ct) =>
            {
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty, PromptKind.Secret, "Secret token", RequiresAnswer: true),
                    ct).ConfigureAwait(false);
                var value = answer.Text ?? string.Empty;
                var outcome = new LaunchOutcome(
                    Approved: true,
                    Started: true,
                    Successful: true,
                    ExitCode: 1,
                    Error: $"err:{value}:end",
                    Consent: "consent-value",
                    Caveat: $"caveat:{value}",
                    Recovered: [$"line-{value}"],
                    Refusal: new LaunchRefusalView("refusal.code", $"refusal-{value}"),
                    RecoveryRequired: false,
                    Diagnostics:
                    [
                        new ApiDiagnostic(
                            "redact.test",
                            ApiSeverity.Warning,
                            $"diag-{value}"),
                    ],
                    SessionId: $"session-{value}",
                    Detached: false);
                return OperationRunResult<LaunchOutcome>.Success(outcome);
            },
            gameId: "eco:test");
        var prompt = await WaitForPromptAsync(runtime.Api, handle.OperationId);
        await runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(prompt.Prompt.PromptId, Text: secret));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.IsSuccess.Should().BeTrue(outcome.Error?.Message);
        var record = await store.LoadAsync(handle.OperationId);
        record.Should().NotBeNull();
        record!.ResultPayload.Should().NotBeNull();
        return (handle, record.ResultPayload!);
    }

    private static void AssertAllJsonStringsLackSecret(JsonElement element, string secret)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                element.GetString()!.Should().NotContain(secret);
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    AssertAllJsonStringsLackSecret(property.Value, secret);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    AssertAllJsonStringsLackSecret(item, secret);
                break;
        }
    }

    [Theory]
    [InlineData("e")]
    [InlineData("1")]
    [InlineData("approved")]
    public async Task Short_and_property_name_secrets_preserve_json_structure_and_survive_reopen(
        string secret)
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var (handle, payload) = await RunLaunchWithSecretAsync(runtime, store, secret);

        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        root.GetProperty("approved").GetBoolean().Should().BeTrue();
        root.GetProperty("started").GetBoolean().Should().BeTrue();
        root.GetProperty("successful").GetBoolean().Should().BeTrue();
        root.GetProperty("recoveryRequired").GetBoolean().Should().BeFalse();
        root.GetProperty("detached").GetBoolean().Should().BeFalse();
        root.GetProperty("exitCode").GetInt32().Should().Be(1);
        root.GetProperty("error").ValueKind.Should().Be(JsonValueKind.String);
        root.GetProperty("sessionId").ValueKind.Should().Be(JsonValueKind.String);
        AssertAllJsonStringsLackSecret(root, secret);

        var reopened = await ApplicationRuntime.CreateAsync(Deps(), store);
        var reopenedOutcome = await reopened.Api
            .GetOperationOutcomeAsync<LaunchOutcome>(handle.OperationId);
        reopenedOutcome.Should().NotBeNull();
        reopenedOutcome!.Status.Should().Be(OperationStatus.Succeeded);
        reopenedOutcome.Value.Should().NotBeNull();
        reopenedOutcome.Value!.Approved.Should().BeTrue();
        reopenedOutcome.Value.Started.Should().BeTrue();
        reopenedOutcome.Value.Successful.Should().BeTrue();
        reopenedOutcome.Value.ExitCode.Should().Be(1);
        reopenedOutcome.Value.Detached.Should().BeFalse();
        reopenedOutcome.Value.RecoveryRequired.Should().BeFalse();
        reopenedOutcome.Value.Error.Should().NotContain(secret);
        reopenedOutcome.Value.SessionId.Should().NotContain(secret);
        var finished = ApiFixtures.CollectSync(
                reopened.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Should().ContainSingle().Subject;
        finished.Status.Should().Be(OperationStatus.Succeeded);
        finished.ResultContract.Should().Be(
            OperationResultContracts.For(typeof(LaunchOutcome)));
    }

    [Theory]
    [InlineData("q\"uo\\te\nπ")]
    [InlineData("tab\tquote\"backslash\\\r\nline")]
    public async Task Escaped_and_unicode_secret_answers_redact_without_corrupting_payload(
        string secret)
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var handle = await runtime.Operations.StartAsync<LaunchOutcome>(
            "key-escape-" + Guid.NewGuid().ToString("n"),
            "fp-escape-" + Guid.NewGuid().ToString("n"),
            "Escaped secret",
            "test",
            async (context, ct) =>
            {
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty, PromptKind.Secret, "Escaped secret", RequiresAnswer: true),
                    ct).ConfigureAwait(false);
                return OperationRunResult<LaunchOutcome>.Success(new LaunchOutcome(
                    Approved: true,
                    Started: true,
                    Successful: true,
                    ExitCode: 7,
                    Error: null,
                    Consent: null,
                    Caveat: answer.Text,
                    Recovered: [],
                    Refusal: null,
                    RecoveryRequired: false,
                    Diagnostics: [],
                    SessionId: "session",
                    Detached: true));
            });
        var prompt = await WaitForPromptAsync(runtime.Api, handle.OperationId);
        await runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(prompt.Prompt.PromptId, Text: secret));
        (await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();

        var record = await store.LoadAsync(handle.OperationId);
        var payload = record!.ResultPayload!;
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        root.GetProperty("caveat").GetString().Should().Be("***");
        root.GetProperty("approved").GetBoolean().Should().BeTrue();
        root.GetProperty("detached").GetBoolean().Should().BeTrue();
        root.GetProperty("exitCode").GetInt32().Should().Be(7);

        var reopened = await ApplicationRuntime.CreateAsync(Deps(), store);
        var outcome = await reopened.Api.GetOperationOutcomeAsync<LaunchOutcome>(
            handle.OperationId);
        outcome!.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value!.Caveat.Should().Be("***");
        outcome.Value.ExitCode.Should().Be(7);
        outcome.Value.Detached.Should().BeTrue();
    }
}
