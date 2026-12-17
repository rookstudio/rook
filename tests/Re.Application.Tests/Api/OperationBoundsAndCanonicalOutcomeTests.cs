using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Application.Api;
using Re.Application.Operations;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Application.Tests.Api;

public sealed class OperationBoundsAndCanonicalOutcomeTests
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

    [Fact]
    public void Serialize_rejects_a_result_payload_over_one_mebibyte_with_a_typed_error()
    {
        var tooLarge = new string('x', 1024 * 1024);
        var ok = OperationResultContracts.TrySerialize(
            tooLarge, typeof(string), out var payload, out var error);
        ok.Should().BeFalse();
        payload.Should().BeNull();
        error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
        error.Details!["reason"].Should().Contain("1048576");

        var fits = new string('x', 1024 * 1024 - 2);
        OperationResultContracts.TrySerialize(
                fits, typeof(string), out var fittedPayload, out var fittedError)
            .Should().BeTrue(fittedError?.Message);
        fittedPayload.Should().NotBeNull();
    }

    [Fact]
    public async Task Oversized_terminal_results_fail_with_the_typed_result_bound_error()
    {
        var runtime = ApplicationRuntime.Create(Deps());
        var huge = new string('x', 1024 * 1024);
        var handle = await runtime.Operations.StartAsync<string>(
            "key-result-bound",
            "fp-result-bound",
            "Oversized result",
            "test.result-bound",
            (context, ct) => Task.FromResult(OperationRunResult<string>.Success(huge)));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Failed);
        outcome.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
        outcome.Diagnostics.Should().Contain(item =>
            item.Code == ApiErrorCodes.OperationResultUnserializable);
        var record = await runtime.Operations.GetOperationOutcomeRecordAsync(handle.OperationId);
        record.Should().NotBeNull();
        record!.Status.Should().Be(OperationStatus.Failed);
        record.ResultPayload.Should().BeNull();
        record.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
    }

    [Fact]
    public async Task Secret_redaction_expansion_past_the_terminal_bound_fails_closed()
    {
        var runtime = ApplicationRuntime.Create(Deps());
        const string Secret = "a";
        var handle = await runtime.Operations.StartAsync<string>(
            "key-redact-bound-refuse",
            "fp-redact-bound-refuse",
            "Redaction expansion",
            "test.redact-bound",
            async (context, ct) =>
            {
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Secret,
                        "Secret",
                        RequiresAnswer: true),
                    ct).ConfigureAwait(false);
                return OperationRunResult<string>.Success(
                    new string((answer.Text ?? "a")[0], 700_000));
            });
        var prompt = await WaitForPromptAsync(runtime.Api, handle.OperationId);
        await runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(prompt.Prompt.PromptId, Text: Secret));

        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Failed);
        outcome.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
        outcome.Diagnostics.Should().Contain(item =>
            item.Code == ApiErrorCodes.OperationResultUnserializable
            && item.Severity == ApiSeverity.Error);
        var record = await runtime.Operations.GetOperationOutcomeRecordAsync(handle.OperationId);
        record.Should().NotBeNull();
        record!.Status.Should().Be(OperationStatus.Failed);
        record.ResultPayload.Should().BeNull(
            "an expanded redacted payload past the bound must never be stored");
        record.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);
    }

    [Fact]
    public async Task Stored_redacted_payload_stays_within_the_terminal_bound()
    {
        var runtime = ApplicationRuntime.Create(Deps());
        const string Secret = "a";
        var handle = await runtime.Operations.StartAsync<string>(
            "key-redact-bound-store",
            "fp-redact-bound-store",
            "Redaction expansion within bound",
            "test.redact-bound",
            async (context, ct) =>
            {
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Secret,
                        "Secret",
                        RequiresAnswer: true),
                    ct).ConfigureAwait(false);
                return OperationRunResult<string>.Success(
                    new string((answer.Text ?? "a")[0], 300_000));
            });
        var prompt = await WaitForPromptAsync(runtime.Api, handle.OperationId);
        await runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(prompt.Prompt.PromptId, Text: Secret));

        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        var record = await runtime.Operations.GetOperationOutcomeRecordAsync(handle.OperationId);
        record.Should().NotBeNull();
        record!.ResultPayload.Should().NotBeNull();
        Encoding.UTF8.GetByteCount(record.ResultPayload!)
            .Should().BeLessThanOrEqualTo(1024 * 1024);
        record.ResultPayload!.Should().NotContain(Secret);
    }

    [Fact]
    public async Task Log_lines_are_bounded_to_sixteen_kibibytes_without_splitting_utf8()
    {
        var runtime = ApplicationRuntime.Create(Deps());
        var huge = "prefix:" + new string('π', 20000);
        var handle = await runtime.Operations.StartAsync<string>(
            "key-log-bound",
            "fp-log-bound",
            "Bounded log",
            "test.log",
            (context, ct) =>
            {
                context.Log("info", huge);
                return Task.FromResult(OperationRunResult<string>.Success("ok"));
            });
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.IsSuccess.Should().BeTrue();

        var events = ApiFixtures.CollectSync(runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        var log = events.OfType<OperationLogEvent>().Should().ContainSingle().Subject;
        Encoding.UTF8.GetByteCount(log.Message).Should().BeLessThanOrEqualTo(16 * 1024);
        log.Message.Should().StartWith("prefix:ππ");
        log.Message.Should().NotContain("\uFFFD");
        log.Message.Length.Should().BeLessThan(huge.Length);
    }

    [Fact]
    public async Task Live_and_reopened_outcomes_and_the_record_accessor_share_canonical_redaction()
    {
        const string Secret = "secret-token-42";
        var store = new StoreOperationStore(new InMemoryStore());
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var handle = await runtime.Operations.StartAsync<LaunchOutcome>(
            "key-canonical-live",
            "fp-canonical-live",
            "Canonical outcome",
            "test.canonical",
            async (context, ct) =>
            {
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Secret,
                        "Secret",
                        RequiresAnswer: true),
                    ct).ConfigureAwait(false);
                var secret = answer.Text ?? string.Empty;
                return OperationRunResult<LaunchOutcome>.Success(new LaunchOutcome(
                    Approved: true,
                    Started: true,
                    Successful: true,
                    ExitCode: 3,
                    Error: $"err:{secret}:end",
                    Consent: null,
                    Caveat: $"caveat:{secret}",
                    Recovered: [],
                    Refusal: null,
                    RecoveryRequired: false,
                    Diagnostics: [],
                    SessionId: $"session-{secret}",
                    Detached: false));
            });

        var prompt = await WaitForPromptAsync(runtime.Api, handle.OperationId);
        (await runtime.Api.AnswerPromptAsync(
                handle.OperationId,
                new PromptAnswer(prompt.Prompt.PromptId, Text: Secret)))
            .Accepted.Should().BeTrue();

        var handleOutcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        handleOutcome.IsSuccess.Should().BeTrue(handleOutcome.Error?.Message);
        handleOutcome.Value!.Caveat.Should().Be("caveat:***");
        handleOutcome.Value.Error.Should().NotContain(Secret);

        var live = await runtime.Api.GetOperationOutcomeAsync<LaunchOutcome>(handle.OperationId);
        live.Should().NotBeNull();
        live!.IsSuccess.Should().BeTrue(live.Error?.Message);
        live.Value!.Caveat.Should().Be("caveat:***");
        live.Value.Error.Should().Be("err:***:***");
        live.Value.SessionId.Should().Be("session-***");

        var record = await runtime.Operations.GetOperationOutcomeRecordAsync(handle.OperationId);
        record.Should().NotBeNull();
        record!.ResultPayload.Should().NotBeNull().And.NotContain(Secret);
        OperationResultContracts.TryDeserialize<LaunchOutcome>(
                record.ResultPayload,
                record.ResultContract,
                out var decoded,
                out var decodeError)
            .Should().BeTrue(decodeError?.Message);
        decoded!.Caveat.Should().Be("caveat:***");

        var reopened = await ApplicationRuntime.CreateAsync(Deps(), store);
        var reopenedOutcome = await reopened.Api.GetOperationOutcomeAsync<LaunchOutcome>(
            handle.OperationId);
        reopenedOutcome!.Value!.Caveat.Should().Be(live.Value.Caveat);
        reopenedOutcome.Value.Error.Should().Be(live.Value.Error);
        reopenedOutcome.Value.SessionId.Should().Be(live.Value.SessionId);
    }

    [Fact]
    public async Task Non_generic_outcome_record_accessor_waits_for_a_live_operation()
    {
        var runtime = ApplicationRuntime.Create(Deps());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await runtime.Operations.StartAsync<string>(
            "key-record-wait",
            "fp-record-wait",
            "Wait for record",
            "test.record",
            async (context, ct) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
                return OperationRunResult<string>.Success("done");
            });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var recordTask = runtime.Operations.GetOperationOutcomeRecordAsync(handle.OperationId);
        await Task.Delay(50);
        recordTask.IsCompleted.Should().BeFalse("the accessor waits for the live terminal state");
        release.SetResult();
        var record = await recordTask.WaitAsync(TimeSpan.FromSeconds(5));
        record.Should().NotBeNull();
        record!.Status.Should().Be(OperationStatus.Succeeded);
        record.ResultPayload.Should().Be("\"done\"");
        (await runtime.Operations.GetOperationOutcomeRecordAsync("missing")).Should().BeNull();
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
}
