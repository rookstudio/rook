using FluentAssertions;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Application.Tests.Api;

public sealed class SurfaceFormApiTests
{
    private const string SurfaceId = "proton.forms";
    private const string FormItemId = "proton.form:mapping";
    private const string ReadOnlyItemId = "proton.form:readonly";
    private const string PlainItemId = "proton.form:plain";
    private const string Revision = "rev:fixture-1";
    private const string RevisionB = "rev:fixture-2";

    private static readonly SettingField[] DefaultFields =
    [
        new SettingField("mode", "enum", "Mode", "standard", ["standard", "fast"], false),
        new SettingField("label", "string", "Label", null, null, false),
        new SettingField("count", "int", "Count", "1", null, false),
        new SettingField("enabled", "bool", "Enabled", "true", null, false),
        new SettingField("fixed", "string", "Fixed", "locked", null, true),
    ];

    [Fact]
    public async Task Plan_binds_effects_and_canonical_inputs_without_echoing_values()
    {
        var provider = new FakeFormProvider(DefaultSurface());
        var runtime = Runtime(provider);
        var api = ((ISurfaceFormApi)runtime.Api);
        var request = Request();

        var plan = await api.PlanSurfaceFormAsync(request);

        plan.PlanId.Should().StartWith("surface.form:");
        plan.CanApply.Should().BeTrue();
        plan.Diagnostics.Should().BeEmpty();
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write]);
        var effect = plan.Effects.Should().ContainSingle().Which;
        effect.Kind.Should().Be(EffectKind.Write);
        effect.Scope.Should().Be($"surface:{SurfaceId}/item:{FormItemId}");
        effect.Detail.Should().Contain("Apply").And.Contain("Mapping");
        foreach (var raw in request.Values.Values)
            effect.Detail.Should().NotContain(raw);
        provider.ReadCalled.Should().BeTrue();
        provider.SubmitCalls.Should().Be(0);
        runtime.State.Snapshot().Revision.Should().Be(0);

        var leadingZeros = Values();
        leadingZeros["count"] = "0007";
        var canonicalPlan = await api.PlanSurfaceFormAsync(Request(values: leadingZeros));
        canonicalPlan.PlanHash.Should().Be(plan.PlanHash);

        var changed = Values();
        changed["count"] = "8";
        var changedPlan = await api.PlanSurfaceFormAsync(Request(values: changed));
        changedPlan.PlanHash.Should().NotBe(plan.PlanHash);
    }

    [Fact]
    public async Task Plan_hash_binds_owner_game_revision_schema_and_effect_set()
    {
        var provider = new FakeFormProvider(DefaultSurface());
        var runtime = Runtime(provider);
        var api = ((ISurfaceFormApi)runtime.Api);
        var basePlan = await api.PlanSurfaceFormAsync(Request());

        var ownerRuntime = Runtime(new FakeFormProvider(DefaultSurface()), owner: null);
        var ownerPlan = await ((ISurfaceFormApi)ownerRuntime.Api).PlanSurfaceFormAsync(Request());
        ownerPlan.PlanHash.Should().NotBe(basePlan.PlanHash);

        provider.Surface = WithGameId(provider.Surface, "eco:other");
        var gamePlan = await api.PlanSurfaceFormAsync(Request());
        gamePlan.PlanHash.Should().NotBe(basePlan.PlanHash);

        provider.Surface = SurfaceWithForm(DefaultForm() with { Revision = RevisionB });
        var revisionPlan = await api.PlanSurfaceFormAsync(Request(revision: RevisionB));
        revisionPlan.PlanHash.Should().NotBe(basePlan.PlanHash);

        provider.Surface = SurfaceWithForm(DefaultForm() with
        {
            Fields =
            [
                new SettingField("mode", "enum", "Changed", "standard", ["standard", "fast"], false),
                new SettingField("label", "string", "Label", null, null, false),
                new SettingField("count", "int", "Count", "1", null, false),
                new SettingField("enabled", "bool", "Enabled", "true", null, false),
                new SettingField("fixed", "string", "Fixed", "locked", null, true),
            ],
        });
        var schemaPlan = await api.PlanSurfaceFormAsync(Request());
        schemaPlan.PlanHash.Should().NotBe(basePlan.PlanHash);

        provider.Surface = SurfaceWithForm(DefaultForm() with
        {
            Effects = [SurfaceFormEffects.Write, SurfaceFormEffects.Network],
        });
        var networkPlan = await api.PlanSurfaceFormAsync(Request());
        networkPlan.PlanHash.Should().NotBe(basePlan.PlanHash);
        networkPlan.RequiredGrants.Should().BeEquivalentTo(
            [EffectKind.Write, EffectKind.Network]);

        provider.Surface = SurfaceWithForm(DefaultForm() with
        {
            Effects = [SurfaceFormEffects.Network, SurfaceFormEffects.Write],
        });
        var reorderedPlan = await api.PlanSurfaceFormAsync(Request());
        reorderedPlan.PlanHash.Should().Be(networkPlan.PlanHash);
    }

    [Fact]
    public async Task Zero_field_action_allows_empty_values()
    {
        var form = new SurfaceForm(
            [],
            Submit: "Reset",
            Revision: "rev:reset",
            Effects: [SurfaceFormEffects.Delete]);
        var request = Request(itemId: FormItemId, revision: "rev:reset", values: EmptyValues());
        var provider = new FakeFormProvider(new ModuleSurface(
            SurfaceId,
            "Proton Forms",
            [
                new SurfaceSection(
                    "forms",
                    "Forms",
                    [new SurfaceItem(FormItemId, "Reset", null, "eco:test") { Form = form }]),
            ]));
        var runtime = Runtime(provider);
        var api = ((ISurfaceFormApi)runtime.Api);

        var plan = await api.PlanSurfaceFormAsync(request);
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Delete]);
        var handle = await api.SubmitSurfaceFormAsync(request, Consent(plan));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().BeTrue();
        provider.Submissions.Should().ContainSingle();
        provider.Submissions[0].Values.Should().BeEmpty();
    }

    [Fact]
    public async Task Read_only_unsupported_and_missing_items_are_refused_without_writes()
    {
        var provider = new FakeFormProvider(DefaultSurface());
        var runtime = Runtime(provider);
        var api = ((ISurfaceFormApi)runtime.Api);

        var readOnly = () => api.PlanSurfaceFormAsync(
            Request(itemId: ReadOnlyItemId, values: EmptyValues()));
        (await readOnly.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.ReadOnly);
        var readOnlySubmit = () => api.SubmitSurfaceFormAsync(
            Request(itemId: ReadOnlyItemId, values: EmptyValues()),
            new ConsentGrant());
        (await readOnlySubmit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.ReadOnly);

        var plain = () => api.PlanSurfaceFormAsync(
            Request(itemId: PlainItemId, values: EmptyValues()));
        (await plain.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.Unsupported);
        var plainSubmit = () => api.SubmitSurfaceFormAsync(
            Request(itemId: PlainItemId, values: EmptyValues()),
            new ConsentGrant());
        (await plainSubmit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.Unsupported);

        var missing = () => api.PlanSurfaceFormAsync(Request(itemId: "proton.form:missing"));
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.ItemNotFound);
        var missingSubmit = () => api.SubmitSurfaceFormAsync(
            Request(itemId: "proton.form:missing"),
            new ConsentGrant());
        (await missingSubmit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.ItemNotFound);

        var unknownSurface = () => api.PlanSurfaceFormAsync(
            new SurfaceFormRequest("proton.missing", FormItemId, Revision, Values()));
        (await unknownSurface.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceErrorCodes.SurfaceNotFound);

        var plainProvider = new FakePlainProvider(DefaultSurface());
        var plainRuntime = Runtime(plainProvider);
        var unsupported = () => ((ISurfaceFormApi)plainRuntime.Api)
            .PlanSurfaceFormAsync(Request());
        (await unsupported.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.Unsupported);
        plainProvider.ReadCalled.Should().BeTrue();

        provider.SubmitCalls.Should().Be(0);
        runtime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Submit_requires_matching_plan_and_grants_before_provider_call()
    {
        var provider = new FakeFormProvider(SurfaceWithForm(DefaultForm() with
        {
            Effects = [SurfaceFormEffects.Write, SurfaceFormEffects.Network],
        }));
        var runtime = Runtime(provider);
        var api = ((ISurfaceFormApi)runtime.Api);
        var request = Request();
        var plan = await api.PlanSurfaceFormAsync(request);

        var missing = () => api.SubmitSurfaceFormAsync(request, new ConsentGrant());
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var wrongHash = () => api.SubmitSurfaceFormAsync(
            request,
            new ConsentGrant(plan.PlanId, "wrong", [EffectKind.Write, EffectKind.Network]));
        (await wrongHash.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var wrongId = () => api.SubmitSurfaceFormAsync(
            request,
            new ConsentGrant("other-plan", plan.PlanHash, [EffectKind.Write, EffectKind.Network]));
        (await wrongId.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var missingNetwork = () => api.SubmitSurfaceFormAsync(
            request,
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write]));
        (await missingNetwork.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        provider.SubmitCalls.Should().Be(0);
        (await runtime.Api.QueryOperationsAsync(new OperationsQuery())).Items.Should().BeEmpty();
        runtime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Submit_passes_canonical_values_invalidates_and_refreshes_without_persisting_inputs()
    {
        var provider = new FakeFormProvider(DefaultSurface());
        provider.OnSubmit = (_, _) =>
        {
            provider.Surface = SurfaceWithForm(DefaultForm() with { Revision = RevisionB });
            return Task.CompletedTask;
        };
        var runtime = Runtime(provider);
        var api = ((ISurfaceFormApi)runtime.Api);
        var values = Values();
        values["count"] = "007";
        var request = Request(values: values);
        var plan = await api.PlanSurfaceFormAsync(request);

        var handle = await api.SubmitSurfaceFormAsync(request, Consent(plan));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var events = ApiFixtures.CollectSync(handle.Watch(0));

        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.IsSuccess.Should().BeTrue();
        outcome.Value.Should().BeTrue();
        outcome.Error.Should().BeNull();
        provider.Submissions.Should().ContainSingle();
        var submitted = provider.Submissions[0];
        submitted.SurfaceId.Should().Be(SurfaceId);
        submitted.ItemId.Should().Be(FormItemId);
        submitted.Revision.Should().Be(Revision);
        submitted.Values.Should().BeEquivalentTo(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["mode"] = "fast",
            ["label"] = "My label",
            ["count"] = "7",
            ["enabled"] = "false",
        });
        submitted.Values.Should().NotContainKey("fixed");
        events.OfType<OperationFinishedEvent>().Should().ContainSingle(evt =>
            evt.Status == OperationStatus.Succeeded && evt.Error == null);
        runtime.State.Snapshot().Revision.Should().BeGreaterThan(0);

        var summary = await runtime.Api.GetOperationAsync(handle.OperationId);
        summary.Should().NotBeNull();
        summary!.Title.Should().Contain("Apply").And.Contain(SurfaceId);
        summary.Title.Should().NotContain("My label").And.NotContain("fast");

        var refreshed = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });
        var surface = refreshed.Surfaces.Should().ContainSingle().Which;
        FindItem(surface, FormItemId).Form!.Revision.Should().Be(RevisionB);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stateEvents = await ApiFixtures.CollectUntilAsync(
            runtime.Api.WatchStateAsync(
                new StateCursor(0, "gen-1", runtime.State.Snapshot().DaemonEpoch)),
            evt => evt is DomainChangedEvent domain && domain.Domain == "surfaces",
            cts.Token);
        stateEvents.OfType<DomainChangedEvent>().Should().Contain(evt =>
            evt.Domain == "surfaces" && evt.OperationId == handle.OperationId);
    }

    [Fact]
    public async Task Rejects_malformed_stale_tampered_and_effect_changed_submissions()
    {
        var provider = new FakeFormProvider(DefaultSurface());
        var runtime = Runtime(provider);
        var api = ((ISurfaceFormApi)runtime.Api);
        var request = Request();
        var plan = await api.PlanSurfaceFormAsync(request);

        var stale = () => api.PlanSurfaceFormAsync(Request(revision: RevisionB));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.Stale);

        var changedEffects = new FakeFormProvider(SurfaceWithForm(DefaultForm() with
        {
            Effects = [SurfaceFormEffects.Write, SurfaceFormEffects.Network],
        }));
        var changedEffectsRuntime = Runtime(changedEffects);
        var changedEffectsApi = (ISurfaceFormApi)changedEffectsRuntime.Api;
        var changedEffectsPlan = await changedEffectsApi.PlanSurfaceFormAsync(request);
        changedEffects.Surface = SurfaceWithForm(DefaultForm() with
        {
            Effects = [SurfaceFormEffects.Write, SurfaceFormEffects.Network, SurfaceFormEffects.Process],
        });
        var tamperedEffects = () => changedEffectsApi.SubmitSurfaceFormAsync(
            request,
            Consent(changedEffectsPlan));
        (await tamperedEffects.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        changedEffects.SubmitCalls.Should().Be(0);

        var changedRevision = new FakeFormProvider(DefaultSurface());
        var changedRevisionRuntime = Runtime(changedRevision);
        var changedRevisionApi = (ISurfaceFormApi)changedRevisionRuntime.Api;
        var changedRevisionPlan = await changedRevisionApi.PlanSurfaceFormAsync(request);
        changedRevision.Surface = SurfaceWithForm(DefaultForm() with { Revision = RevisionB });
        var staleSubmit = () => changedRevisionApi.SubmitSurfaceFormAsync(
            request,
            Consent(changedRevisionPlan));
        (await staleSubmit.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(SurfaceFormCodes.Stale);
        changedRevision.SubmitCalls.Should().Be(0);

        var tamperedValues = Values();
        tamperedValues["count"] = "8";
        var changedValue = () => api.SubmitSurfaceFormAsync(
            Request(values: tamperedValues),
            Consent(plan));
        (await changedValue.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        runtime.State.PublishDomain("unrelated");
        var stalePlan = () => api.SubmitSurfaceFormAsync(request, Consent(plan));
        (await stalePlan.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var freshProvider = new FakeFormProvider(DefaultSurface());
        var freshRuntime = Runtime(freshProvider);
        var freshApi = (ISurfaceFormApi)freshRuntime.Api;
        var invalidInputs = new (string Because, SurfaceFormRequest Request)[]
        {
            ("missing editable key", Request(values: Without(Values(), "label"))),
            ("read-only field supplied", Request(values: With(Values(), "fixed", "changed"))),
            ("unknown field supplied", Request(values: Without(With(Values(), "extra", "extra-data"), "label"))),
            ("int value", Request(values: With(Values(), "count", "seven"))),
            ("int overflow", Request(values: With(Values(), "count", "2147483648"))),
            ("bool value", Request(values: With(Values(), "enabled", "TRUE"))),
            ("enum value", Request(values: With(Values(), "mode", "other"))),
        };
        foreach (var (because, invalid) in invalidInputs)
        {
            var action = () => freshApi.PlanSurfaceFormAsync(invalid);
            var error = (await action.Should().ThrowAsync<ApiException>(because: because))
                .Which.Error;
            error.Code.Should().Be(SurfaceFormCodes.InputInvalid);
            foreach (var value in invalid.Values.Values)
                error.Message.Should().NotContain(value);
        }
        freshProvider.SubmitCalls.Should().Be(0);
        freshRuntime.State.Snapshot().Revision.Should().Be(0);

        foreach (var (because, invalid) in new[]
        {
            ("blank string", Request(values: With(Values(), "label", "   "))),
            ("multiline string", Request(values: With(Values(), "label", "one\ntwo"))),
            ("too long string", Request(values: With(Values(), "label", new string('x', 513)))),
        })
        {
            Func<Task> action = () => freshApi.PlanSurfaceFormAsync(invalid);
            var error = (await action.Should().ThrowAsync<ApiException>(because: because))
                .Which.Error;
            error.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
            foreach (var value in invalid.Values.Values)
                error.Message.Should().NotContain(value);
        }

        var structural = () => freshApi.PlanSurfaceFormAsync(
            Request(values: With(Values(), "label", "secret-value\nline")));
        var structuralError = (await structural.Should().ThrowAsync<ApiException>()).Which.Error;
        structuralError.Code.Should().Be(ApiErrorCodes.ArgumentInvalid);
        structuralError.Message.Should().NotContain("secret-value");
        freshProvider.SubmitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Fresh_re_resolve_refuses_a_stale_form_before_provider_write()
    {
        var initial = DefaultSurface();
        var changed = SurfaceWithForm(DefaultForm() with { Revision = RevisionB });
        var provider = new FakeFormProvider(initial);
        var runtime = Runtime(provider);
        var api = (ISurfaceFormApi)runtime.Api;
        var request = Request();
        var plan = await api.PlanSurfaceFormAsync(request);
        provider.ReadQueue = new Queue<ModuleSurface>(new[] { initial, changed });

        var handle = await api.SubmitSurfaceFormAsync(request, Consent(plan));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        outcome.Status.Should().Be(OperationStatus.Failed);
        outcome.Error!.Code.Should().Be(SurfaceFormCodes.Stale);
        provider.SubmitCalls.Should().Be(0);
        runtime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Provider_refusals_map_codes_redact_messages_and_do_not_commit_state()
    {
        var typed = new FakeFormProvider(DefaultSurface())
        {
            SubmitFailure = new SurfaceEditException("surface.form-stale", "token=supersecret"),
        };
        var typedOutcome = await SubmitFailureOutcomeAsync(typed);
        typedOutcome.Status.Should().Be(OperationStatus.Failed);
        typedOutcome.Error!.Code.Should().Be("surface.form-stale");
        typedOutcome.Error.Message.Should().NotContain("supersecret");

        var generic = new FakeFormProvider(DefaultSurface())
        {
            SubmitFailure = new InvalidOperationException("password=hunter2"),
        };
        var genericOutcome = await SubmitFailureOutcomeAsync(generic);
        genericOutcome.Status.Should().Be(OperationStatus.Failed);
        genericOutcome.Error!.Code.Should().Be(SurfaceFormCodes.Rejected);
        genericOutcome.Error.Message.Should().NotContain("hunter2");
        genericOutcome.Error.Details!["reason"].Should().NotContain("hunter2");

        var unsafeCode = new FakeFormProvider(DefaultSurface())
        {
            SubmitFailure = new SurfaceEditException("bad code!", "refused"),
        };
        var unsafeOutcome = await SubmitFailureOutcomeAsync(unsafeCode);
        unsafeOutcome.Error!.Code.Should().Be(SurfaceFormCodes.Rejected);

        var unsupported = new FakeFormProvider(DefaultSurface())
        {
            SubmitFailure = new NotSupportedException("unavailable"),
        };
        var unsupportedOutcome = await SubmitFailureOutcomeAsync(unsupported);
        unsupportedOutcome.Error!.Code.Should().Be(SurfaceFormCodes.Unsupported);

        var echoed = new FakeFormProvider(DefaultSurface())
        {
            SubmitFailure = new InvalidOperationException("rejected My label and fast"),
        };
        var echoedOutcome = await SubmitFailureOutcomeAsync(echoed);
        echoedOutcome.Error!.Code.Should().Be(SurfaceFormCodes.Rejected);
        echoedOutcome.Error.Details!["reason"].Should().NotContain("My label");
        echoedOutcome.Error.Details!["reason"].Should().NotContain("fast");
    }

    [Fact]
    public async Task Cancellation_stops_form_submission_without_publishing_state()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeFormProvider(DefaultSurface())
        {
            OnSubmit = async (_, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            },
        };
        var runtime = Runtime(provider);
        var api = (ISurfaceFormApi)runtime.Api;
        var request = Request();
        var plan = await api.PlanSurfaceFormAsync(request);
        var handle = await api.SubmitSurfaceFormAsync(request, Consent(plan));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var cancel = await runtime.Api.CancelOperationAsync(handle.OperationId);
        cancel.Accepted.Should().BeTrue();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        outcome.Status.Should().Be(OperationStatus.Canceled);
        outcome.Error.Should().BeNull();
        provider.SubmitCalls.Should().Be(1);
        runtime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Submission_is_idempotent_while_live_and_conflicts_on_changed_inputs()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeFormProvider(DefaultSurface())
        {
            OnSubmit = async (_, ct) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
            },
        };
        var runtime = Runtime(provider);
        var api = (ISurfaceFormApi)runtime.Api;
        var request = Request();
        var plan = await api.PlanSurfaceFormAsync(request);
        var consent = Consent(plan);

        var first = await api.SubmitSurfaceFormAsync(
            request, consent, idempotencyKey: "surface-form-key");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var joined = await api.SubmitSurfaceFormAsync(
            request, consent, idempotencyKey: "surface-form-key");
        joined.AlreadyRunning.Should().BeTrue();
        joined.OperationId.Should().Be(first.OperationId);

        var changed = Values();
        changed["count"] = "9";
        var changedRequest = Request(values: changed);
        var changedPlan = await api.PlanSurfaceFormAsync(changedRequest);
        var conflict = () => api.SubmitSurfaceFormAsync(
            changedRequest,
            new ConsentGrant(
                changedPlan.PlanId,
                changedPlan.PlanHash,
                changedPlan.RequiredGrants),
            idempotencyKey: "surface-form-key");
        (await conflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        var changedConsent = new ConsentGrant(
            plan.PlanId,
            plan.PlanHash,
            [EffectKind.Write, EffectKind.Read]);
        var consentConflict = () => api.SubmitSurfaceFormAsync(
            request,
            changedConsent,
            idempotencyKey: "surface-form-key");
        (await consentConflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        release.TrySetResult();
        var outcome = await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        provider.SubmitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Authorized_module_placement_runs_submission_and_refused_module_does_not()
    {
        var provider = new FakeFormProvider(DefaultSurface());
        var operations = new List<string>();
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry(provider, "proton");
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "proton",
                    OnAuthorize = (_, operation) => operations.Add(operation),
                };
            });
        var api = (ISurfaceFormApi)runtime.Api;
        var request = Request();
        var plan = await api.PlanSurfaceFormAsync(request);
        var handle = await api.SubmitSurfaceFormAsync(request, Consent(plan));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        outcome.Status.Should().Be(OperationStatus.Succeeded);
        provider.SubmitCalls.Should().Be(1);
        operations.Should().Contain("surface.form");

        var refused = new FakeFormProvider(DefaultSurface());
        var refusedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry(refused, "proton");
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "proton",
                    OnAuthorize = (_, _) => throw new ApiException(new ApiError(
                        "sandbox.unavailable",
                        "module is sandboxed")),
                };
            });
        var refusedPlan = () => ((ISurfaceFormApi)refusedRuntime.Api)
            .PlanSurfaceFormAsync(Request());
        (await refusedPlan.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        refused.ReadCalled.Should().BeFalse();
        refused.SubmitCalls.Should().Be(0);
    }

    [Fact]
    public async Task Schema_accepts_valid_forms_and_rejects_invalid_forms()
    {
        (await IsSurfaceAcceptedAsync(DefaultSurface())).Should().BeTrue();
        (await IsSurfaceAcceptedAsync(SurfaceWithForm(DefaultForm(), gameId: "eco:test")))
            .Should().BeTrue();
        (await IsSurfaceAcceptedAsync(SurfaceWithForm(DefaultForm(), gameId: null)))
            .Should().BeTrue();
        (await IsSurfaceAcceptedAsync(SurfaceWithForm(new SurfaceForm(
            [new SettingField("fixed", "string", "Fixed", "locked", null, true)],
            Submit: null))))
            .Should().BeTrue();
        (await IsSurfaceAcceptedAsync(SurfaceWithForm(new SurfaceForm(
            [],
            "Reset",
            "rev:reset",
            [SurfaceFormEffects.Delete]))))
            .Should().BeTrue();
        var maxFields = Enumerable.Range(0, 32)
            .Select(index => new SettingField($"f{index}", "string", "Label", null, null, false))
            .ToArray();
        (await IsSurfaceAcceptedAsync(SurfaceWithForm(new SurfaceForm(
            maxFields, "Apply", Revision, ["write"]))))
            .Should().BeTrue();
        var maxChoices = Enumerable.Range(0, 128)
            .Select(index => $"choice-{index}")
            .ToArray();
        (await IsSurfaceAcceptedAsync(SurfaceWithForm(new SurfaceForm(
            [
                new SettingField("mode", "enum", "Mode", "choice-0", maxChoices, false),
            ],
            "Apply",
            Revision,
            ["write"]))))
            .Should().BeTrue();
        var longName = new string('n', 512);
        (await IsSurfaceAcceptedAsync(SurfaceWithForm(new SurfaceForm(
            [new SettingField(longName, "string", "Label", null, null, false)],
            "Apply",
            Revision,
            ["write"]))))
            .Should().BeTrue();

        var packageOnly = new ModuleSurface(
            SurfaceId,
            "Proton Forms",
            [
                new SurfaceSection(
                    "forms",
                    "Forms",
                    [
                        new SurfaceItem(FormItemId, "Package", null, "eco:test")
                        {
                            Package = ValidPackage(),
                        },
                    ]),
            ]);
        (await IsSurfaceAcceptedAsync(packageOnly)).Should().BeTrue();

        var stringField = new SettingField("label", "string", "Label", null, null, false);
        var invalid = new (string Because, ModuleSurface Surface)[]
        {
            ("package alongside form", new ModuleSurface(
                SurfaceId,
                "Proton Forms",
                [
                    new SurfaceSection(
                        "forms",
                        "Forms",
                        [
                            new SurfaceItem(FormItemId, "Both", null, "eco:test")
                            {
                                Package = ValidPackage(),
                                Form = DefaultForm(),
                            },
                        ]),
                ])),
            ("too many fields", SurfaceWithForm(new SurfaceForm(
                Enumerable.Range(0, 33)
                    .Select(index => new SettingField(
                        $"f{index}", "string", "Label", null, null, false))
                    .ToArray(),
                "Apply",
                Revision,
                ["write"]))),
            ("null fields list", SurfaceWithForm(new SurfaceForm(
                null!, "Apply", Revision, ["write"]))),
            ("duplicate field names", SurfaceWithForm(new SurfaceForm(
                [
                    new SettingField("same", "string", "A", null, null, false),
                    new SettingField("same", "string", "B", null, null, false),
                ],
                "Apply",
                Revision,
                ["write"]))),
            ("null field", SurfaceWithForm(new SurfaceForm(
                [null!], "Apply", Revision, ["write"]))),
            ("blank field name", SurfaceWithForm(new SurfaceForm(
                [new SettingField(" ", "string", "Label", null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("multiline field name", SurfaceWithForm(new SurfaceForm(
                [new SettingField("bad\nname", "string", "Label", null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("long field name", SurfaceWithForm(new SurfaceForm(
                [new SettingField(new string('n', 513), "string", "Label", null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("null field name", SurfaceWithForm(new SurfaceForm(
                [new SettingField(null!, "string", "Label", null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("unknown field type", SurfaceWithForm(new SurfaceForm(
                [new SettingField("label", "float", "Label", null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("null field type", SurfaceWithForm(new SurfaceForm(
                [new SettingField("label", null!, "Label", null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("blank label", SurfaceWithForm(new SurfaceForm(
                [new SettingField("label", "string", " ", null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("multiline label", SurfaceWithForm(new SurfaceForm(
                [new SettingField("label", "string", "bad\tlabel", null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("long label", SurfaceWithForm(new SurfaceForm(
                [new SettingField("label", "string", new string('l', 513), null, null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("enum missing choices", SurfaceWithForm(new SurfaceForm(
                [new SettingField("mode", "enum", "Mode", "standard", null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("enum empty choices", SurfaceWithForm(new SurfaceForm(
                [new SettingField("mode", "enum", "Mode", "standard", [], false)],
                "Apply",
                Revision,
                ["write"]))),
            ("too many choices", SurfaceWithForm(new SurfaceForm(
                [
                    new SettingField(
                        "mode",
                        "enum",
                        "Mode",
                        "choice-0",
                        Enumerable.Range(0, 129).Select(index => $"choice-{index}").ToArray(),
                        false),
                ],
                "Apply",
                Revision,
                ["write"]))),
            ("duplicate choices", SurfaceWithForm(new SurfaceForm(
                [new SettingField("mode", "enum", "Mode", "a", ["a", "a"], false)],
                "Apply",
                Revision,
                ["write"]))),
            ("null choice", SurfaceWithForm(new SurfaceForm(
                [new SettingField("mode", "enum", "Mode", null, ["a", null!], false)],
                "Apply",
                Revision,
                ["write"]))),
            ("blank choice", SurfaceWithForm(new SurfaceForm(
                [new SettingField("mode", "enum", "Mode", null, ["a", " "], false)],
                "Apply",
                Revision,
                ["write"]))),
            ("multiline choice", SurfaceWithForm(new SurfaceForm(
                [new SettingField("mode", "enum", "Mode", null, ["bad\nchoice"], false)],
                "Apply",
                Revision,
                ["write"]))),
            ("long choice", SurfaceWithForm(new SurfaceForm(
                [
                    new SettingField(
                        "mode", "enum", "Mode", null, [new string('c', 513)], false),
                ],
                "Apply",
                Revision,
                ["write"]))),
            ("invalid int default", SurfaceWithForm(new SurfaceForm(
                [new SettingField("count", "int", "Count", "seven", null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("int overflow default", SurfaceWithForm(new SurfaceForm(
                [new SettingField("count", "int", "Count", "2147483648", null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("invalid bool default", SurfaceWithForm(new SurfaceForm(
                [new SettingField("enabled", "bool", "Enabled", "TRUE", null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("enum default outside choices", SurfaceWithForm(new SurfaceForm(
                [new SettingField("mode", "enum", "Mode", "other", ["standard"], false)],
                "Apply",
                Revision,
                ["write"]))),
            ("blank string default", SurfaceWithForm(new SurfaceForm(
                [new SettingField("label", "string", "Label", "  ", null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("multiline string default", SurfaceWithForm(new SurfaceForm(
                [new SettingField("label", "string", "Label", "one\ntwo", null, false)],
                "Apply",
                Revision,
                ["write"]))),
            ("long string default", SurfaceWithForm(new SurfaceForm(
                [
                    new SettingField(
                        "label", "string", "Label", new string('d', 513), null, false),
                ],
                "Apply",
                Revision,
                ["write"]))),
            ("missing revision", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", null, ["write"]))),
            ("empty revision", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", "", ["write"]))),
            ("blank revision", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", "bad rev", ["write"]))),
            ("path revision", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", "bad/rev", ["write"]))),
            ("long revision", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", new string('r', 129), ["write"]))),
            ("null effects", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", Revision, null))),
            ("empty effects", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", Revision, []))),
            ("unknown effect", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", Revision, ["execute"]))),
            ("uppercase effect", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", Revision, ["Write"]))),
            ("duplicate effects", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", Revision, ["write", "write"]))),
            ("null effect", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply", Revision, ["write", null!]))),
            ("read-only revision", SurfaceWithForm(new SurfaceForm(
                [stringField], null, Revision, null))),
            ("read-only effects", SurfaceWithForm(new SurfaceForm(
                [stringField], null, null, ["write"]))),
            ("blank submit", SurfaceWithForm(new SurfaceForm(
                [stringField], " ", Revision, ["write"]))),
            ("multiline submit", SurfaceWithForm(new SurfaceForm(
                [stringField], "Apply\nnow", Revision, ["write"]))),
            ("long submit", SurfaceWithForm(new SurfaceForm(
                [stringField], new string('s', 513), Revision, ["write"]))),
        };
        foreach (var (because, surface) in invalid)
            (await IsSurfaceAcceptedAsync(surface)).Should().BeFalse(because);
    }

    [Fact]
    public async Task Overview_redacts_form_display_text_and_preserves_canonical_fields()
    {
        var form = new SurfaceForm(
            [
                new SettingField(
                    "label",
                    "string",
                    "password=labelsecret",
                    "token=defaultsecret",
                    null,
                    false),
                new SettingField(
                    "mode",
                    "enum",
                    "Mode",
                    null,
                    ["Bearer choicesecret", "standard"],
                    false),
            ],
            Submit: "token=submitsecret",
            Revision: "rev:redact",
            Effects: [SurfaceFormEffects.Write]);
        var provider = new FakeFormProvider(SurfaceWithForm(form));
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry(provider, null));

        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });

        var surface = snapshot.Surfaces.Should().ContainSingle().Which;
        var redactedForm = FindItem(surface, FormItemId).Form!;
        redactedForm.Submit.Should().NotContain("submitsecret");
        redactedForm.Revision.Should().Be("rev:redact");
        redactedForm.Effects.Should().Equal(SurfaceFormEffects.Write);
        redactedForm.Fields[0].Name.Should().Be("label");
        redactedForm.Fields[0].Label.Should().NotContain("labelsecret");
        redactedForm.Fields[0].Default.Should().NotContain("defaultsecret");
        redactedForm.Fields[1].Name.Should().Be("mode");
        redactedForm.Fields[1].Choices!.Should().NotContain(choice =>
            choice.Contains("choicesecret", StringComparison.Ordinal));
    }

    private static async Task<OperationOutcome<bool>> SubmitFailureOutcomeAsync(
        FakeFormProvider provider)
    {
        var runtime = Runtime(provider);
        var api = (ISurfaceFormApi)runtime.Api;
        var request = Request();
        var plan = await api.PlanSurfaceFormAsync(request);
        var handle = await api.SubmitSurfaceFormAsync(request, Consent(plan));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        runtime.State.Snapshot().Revision.Should().Be(0);
        return outcome;
    }

    private static async Task<bool> IsSurfaceAcceptedAsync(ModuleSurface surface)
    {
        var provider = new FakeFormProvider(surface);
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry(provider, null));
        var snapshot = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: true, IncludeStats: true) { IncludeSurfaces = true });
        if (snapshot.Surfaces.Count == 1)
        {
            snapshot.Surfaces[0].Id.Should().Be(surface.Id);
            snapshot.Diagnostics.Should().BeEmpty();
            return true;
        }
        snapshot.Surfaces.Should().BeEmpty();
        snapshot.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == SurfaceErrorCodes.SurfaceInvalid);
        return false;
    }

    private static ApplicationRuntime Runtime(
        IModuleSurfaceProvider provider,
        string? owner = "proton") =>
        ApiFixtures.Runtime(
            [],
            configure: deps => deps.Surfaces = Registry(provider, owner));

    private static ModuleSurfaceRegistry Registry(
        IModuleSurfaceProvider provider,
        string? owner)
    {
        var registry = new ModuleSurfaceRegistry();
        registry.Register(provider, owner);
        return registry;
    }

    private static SurfaceForm DefaultForm() =>
        new(DefaultFields, "Apply", Revision, [SurfaceFormEffects.Write]);

    private static ModuleSurface DefaultSurface() => SurfaceWithForm(DefaultForm());

    private static ModuleSurface SurfaceWithForm(
        SurfaceForm form,
        string? gameId = "eco:test") =>
        new(
            SurfaceId,
            "Proton Forms",
            [
                new SurfaceSection(
                    "forms",
                    "Forms",
                    [
                        new SurfaceItem(
                            FormItemId,
                            "Mapping",
                            "Game mappings",
                            gameId)
                        {
                            Form = form,
                        },
                        new SurfaceItem(ReadOnlyItemId, "Status", "Read only")
                        {
                            Form = new SurfaceForm(
                                [new SettingField("version", "string", "Version", null, null, true)],
                                Submit: null),
                        },
                        new SurfaceItem(PlainItemId, "Info", "No form"),
                    ]),
            ]);

    private static ModuleSurface WithGameId(ModuleSurface surface, string? gameId) =>
        surface with
        {
            Sections = surface.Sections
                .Select(section => section with
                {
                    Items = section.Items
                        .Select(item => string.Equals(item.Id, FormItemId, StringComparison.Ordinal)
                            ? item with { GameId = gameId }
                            : item)
                        .ToArray(),
                })
                .ToArray(),
        };

    private static SurfaceItem FindItem(ModuleSurface surface, string itemId) =>
        surface.Sections
            .SelectMany(section => section.Items)
            .Single(item => string.Equals(item.Id, itemId, StringComparison.Ordinal));

    private static SurfacePackage ValidPackage() =>
        new(
            "1.0.0",
            "fixture",
            "stable",
            "linux-x64",
            1024,
            new string('a', 128),
            Compatible: true,
            Installed: false);

    private static SurfaceFormRequest Request(
        string itemId = FormItemId,
        string? revision = null,
        IReadOnlyDictionary<string, string>? values = null) =>
        new(SurfaceId, itemId, revision ?? Revision, values ?? Values());

    private static IReadOnlyDictionary<string, string> EmptyValues() =>
        new Dictionary<string, string>(StringComparer.Ordinal);

    private static Dictionary<string, string> Values() =>
        new(StringComparer.Ordinal)
        {
            ["mode"] = "fast",
            ["label"] = "My label",
            ["count"] = "7",
            ["enabled"] = "false",
        };

    private static Dictionary<string, string> Without(
        Dictionary<string, string> values,
        string key)
    {
        var copy = new Dictionary<string, string>(values, StringComparer.Ordinal);
        copy.Remove(key);
        return copy;
    }

    private static Dictionary<string, string> With(
        Dictionary<string, string> values,
        string key,
        string value)
    {
        var copy = new Dictionary<string, string>(values, StringComparer.Ordinal);
        copy[key] = value;
        return copy;
    }

    private static ConsentGrant Consent(EffectPlanView plan) =>
        new(plan.PlanId, plan.PlanHash, plan.RequiredGrants);

    private sealed class FakeFormProvider(ModuleSurface surface) : ISurfaceFormProvider
    {
        public ModuleSurface Surface { get; set; } = surface;

        public Queue<ModuleSurface>? ReadQueue { get; set; }

        public bool ReadCalled { get; private set; }

        public List<SurfaceFormRequest> Submissions { get; } = [];

        public int SubmitCalls => Submissions.Count;

        public Func<SurfaceFormRequest, CancellationToken, Task>? OnSubmit { get; set; }

        public Exception? SubmitFailure { get; set; }

        public Task<ModuleSurface> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalled = true;
            if (ReadQueue is { Count: > 0 })
                return Task.FromResult(ReadQueue.Dequeue());
            return Task.FromResult(Surface);
        }

        public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct) =>
            throw new NotSupportedException();

        public async Task SubmitAsync(SurfaceFormRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Submissions.Add(new SurfaceFormRequest(
                request.SurfaceId,
                request.ItemId,
                request.Revision,
                request.Values.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value,
                    StringComparer.Ordinal)));
            if (OnSubmit is not null)
                await OnSubmit(request, ct).ConfigureAwait(false);
            if (SubmitFailure is not null)
                throw SubmitFailure;
        }
    }

    private sealed class FakePlainProvider(ModuleSurface surface) : IModuleSurfaceProvider
    {
        public bool ReadCalled { get; private set; }

        public Task<ModuleSurface> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalled = true;
            return Task.FromResult(surface);
        }

        public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FakeModuleDispatcher : IApplicationModuleDispatcher
    {
        public Func<object, string?> ModuleOwner { get; init; } = _ => null;

        public Action<object, string>? OnAuthorize { get; init; }

        public void Authorize(object contribution, string operation) =>
            OnAuthorize?.Invoke(contribution, operation);

        public string? ModuleIdOf(object contribution) => ModuleOwner(contribution);

        public Task<T> DispatchAsync<T>(
            object contribution,
            string operation,
            Func<CancellationToken, Task<T>> inProcess,
            CancellationToken ct = default) =>
            inProcess(ct);
    }
}
