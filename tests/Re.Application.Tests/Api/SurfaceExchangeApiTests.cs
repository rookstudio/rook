using FluentAssertions;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class SurfaceExchangeApiTests
{
    private const string SurfaceId = "sharing.status";
    private const string ItemId = "item:note";
    private const string OtherItemId = "item:other";
    private const string ReadAction = "inspect";
    private const string WriteAction = "write-note";
    private const string Revision = "rev-exchange-1";
    private const string RevisionB = "rev-exchange-2";

    [Fact]
    public async Task Plan_binds_declared_effects_command_inputs_options_revision_and_snapshot()
    {
        var provider = new FakeExchangeProvider(DefaultSurface())
        {
            Declarations = Declarations(
                (ReadAction, []),
                (WriteAction, [SurfaceFormEffects.Write, SurfaceFormEffects.Network])),
        };
        var runtime = Runtime(provider);
        var api = (ISurfaceExchangeApi)runtime.Api;
        var request = WriteRequest();

        var plan = await api.PlanSurfaceExchangeAsync(request);

        plan.PlanId.Should().StartWith("surface.exchange:");
        plan.CanApply.Should().BeTrue();
        plan.Diagnostics.Should().BeEmpty();
        plan.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        plan.Effects.Should().HaveCount(2);
        plan.Effects.Select(effect => effect.Kind)
            .Should().BeEquivalentTo([EffectKind.Write, EffectKind.Network]);
        plan.Effects.Select(effect => effect.Scope).Should().OnlyContain(scope =>
            scope == $"surface:{SurfaceId}/item:{ItemId}");
        plan.Effects.Select(effect => effect.Detail).Should().OnlyContain(detail =>
            detail != null
            && detail.Contains("write-note", StringComparison.Ordinal)
            && detail.Contains("Note", StringComparison.Ordinal));
        plan.Effects.Select(effect => effect.Detail).Should().NotContain(detail =>
            detail != null
            && (detail.Contains("secret-input", StringComparison.Ordinal)
                || detail.Contains("option-secret", StringComparison.Ordinal)));
        provider.Requests.Should().BeEmpty();
        runtime.State.Snapshot().Revision.Should().Be(0);

        var reordered = await api.PlanSurfaceExchangeAsync(request with
        {
            Options = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = "option-secret",
                ["extra"] = "second",
            },
        });
        var canonicalOrder = await api.PlanSurfaceExchangeAsync(request with
        {
            Options = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["extra"] = "second",
                ["mode"] = "option-secret",
            },
        });
        reordered.PlanHash.Should().Be(canonicalOrder.PlanHash);

        var baseHash = reordered.PlanHash;
        (await api.PlanSurfaceExchangeAsync(ReorderedRequest with { Input = "other-input" }))
            .PlanHash.Should().NotBe(baseHash);
        (await api.PlanSurfaceExchangeAsync(ReorderedRequest with { Revision = RevisionB }))
            .PlanHash.Should().NotBe(baseHash);
        (await api.PlanSurfaceExchangeAsync(ReorderedRequest with { Action = ReadAction }))
            .PlanHash.Should().NotBe(baseHash);
        (await api.PlanSurfaceExchangeAsync(ReorderedRequest with { ItemId = OtherItemId }))
            .PlanHash.Should().NotBe(baseHash);
        (await api.PlanSurfaceExchangeAsync(ReorderedRequest with { ItemId = null }))
            .PlanHash.Should().NotBe(baseHash);
        (await api.PlanSurfaceExchangeAsync(ReorderedRequest with
            {
                Options = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["mode"] = "changed",
                    ["extra"] = "second",
                },
            })).PlanHash.Should().NotBe(baseHash);

        var otherOwnerRuntime = Runtime(provider, owner: null);
        (await ((ISurfaceExchangeApi)otherOwnerRuntime.Api)
            .PlanSurfaceExchangeAsync(ReorderedRequest)).PlanHash.Should().NotBe(baseHash);

        provider.Surface = WithItemTitle(provider.Surface, ItemId, "Note renamed");
        (await api.PlanSurfaceExchangeAsync(ReorderedRequest)).PlanHash.Should().NotBe(baseHash);

        provider.Surface = DefaultSurface();
        provider.Declarations = Declarations(
            (ReadAction, []),
            (WriteAction, [SurfaceFormEffects.Write, SurfaceFormEffects.Network, SurfaceFormEffects.Delete]));
        (await api.PlanSurfaceExchangeAsync(ReorderedRequest)).PlanHash.Should().NotBe(baseHash);

        provider.Declarations = Declarations(
            (ReadAction, []),
            (WriteAction, [SurfaceFormEffects.Write]));
        var singleEffect = await api.PlanSurfaceExchangeAsync(ReorderedRequest);
        singleEffect.RequiredGrants.Should().BeEquivalentTo([EffectKind.Write]);
        provider.Requests.Should().BeEmpty();
        runtime.State.Snapshot().Revision.Should().Be(0);

        var readRequest = new SurfaceExchangeRequest(SurfaceId, ReadAction, Input: "read-input");
        var readPlan = await api.PlanSurfaceExchangeAsync(readRequest);
        readPlan.RequiredGrants.Should().BeEmpty();
        readPlan.Effects.Should().BeEmpty();
        readPlan.CanApply.Should().BeTrue();
        provider.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Read_only_exchange_returns_direct_result_without_consent_or_persistence()
    {
        var provider = new FakeExchangeProvider(DefaultSurface())
        {
            Declarations = Declarations((ReadAction, [])),
            Result = new SurfaceExchangeResult(
                "ephemeral-output",
                [
                    new SurfaceSection(
                        "exchange.rows",
                        "Rows",
                        [new SurfaceItem("exchange.item", "Delivered", "Direct", "eco:test")]),
                ],
                RevisionB),
        };
        var runtime = Runtime(provider);
        var api = (ISurfaceExchangeApi)runtime.Api;
        var request = new SurfaceExchangeRequest(
            SurfaceId,
            ReadAction,
            ItemId,
            Input: "secret-input",
            Options: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = "option-secret",
            },
            Revision);

        var result = await api.ExchangeSurfaceAsync(request);

        result.Output.Should().Be("ephemeral-output");
        result.Revision.Should().Be(RevisionB);
        result.Sections.Should().ContainSingle()
            .Which.Items.Should().ContainSingle(item => item.Id == "exchange.item");
        provider.Requests.Should().ContainSingle();
        var sent = provider.Requests[0];
        sent.SurfaceId.Should().Be(SurfaceId);
        sent.Action.Should().Be(ReadAction);
        sent.ItemId.Should().Be(ItemId);
        sent.Input.Should().Be("secret-input");
        sent.Options.Should().BeEquivalentTo(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["mode"] = "option-secret" });
        sent.Revision.Should().Be(Revision);
        runtime.State.Snapshot().Revision.Should().Be(0);

        var operations = await runtime.Api.QueryOperationsAsync(new OperationsQuery());
        operations.Items.Should().BeEmpty();
        var overview = await runtime.Api.GetOverviewAsync(
            new OverviewQuery(IncludeAccounts: false, IncludeStats: false)
            {
                IncludeSurfaces = true,
            });
        overview.Surfaces.SelectMany(surface => surface.Sections)
            .SelectMany(section => section.Items)
            .Should().NotContain(item => item.Id == "exchange.item");
        overview.Surfaces.SelectMany(surface => surface.Sections)
            .SelectMany(section => section.Items)
            .SelectMany(item => new[] { item.Title, item.Subtitle ?? string.Empty })
            .Should().NotContain(text => text.Contains("ephemeral-output", StringComparison.Ordinal));

        var plan = await api.PlanSurfaceExchangeAsync(request);
        var submitted = await api.SubmitSurfaceExchangeAsync(request, Consent(plan));
        submitted.Output.Should().Be("ephemeral-output");
        provider.Requests.Should().HaveCount(2);
        runtime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Exchange_results_are_bounded_and_structurally_validated_without_echo()
    {
        var provider = new FakeExchangeProvider(DefaultSurface())
        {
            Declarations = Declarations((ReadAction, [])),
        };
        var runtime = Runtime(provider);
        var api = (ISurfaceExchangeApi)runtime.Api;
        var request = new SurfaceExchangeRequest(SurfaceId, ReadAction);

        provider.Result = null!;
        var nullResult = await CaptureAsync(() => api.ExchangeSurfaceAsync(request));
        nullResult.Error.Code.Should().Be("surface.exchange-invalid");
        nullResult.Error.Details!["reason"].Should().Be("result");

        provider.Result = new SurfaceExchangeResult(new string('o', SurfaceExchangeRequestGuard.MaxOutputLength + 1));
        var longOutput = await CaptureAsync(() => api.ExchangeSurfaceAsync(request));
        longOutput.Error.Code.Should().Be("surface.exchange-invalid");
        longOutput.Error.Details!["reason"].Should().Be("output");

        provider.Result = new SurfaceExchangeResult("secret-output", [
            new SurfaceSection(
                "exchange.rows",
                "Rows",
                [
                    new SurfaceItem("duplicate", "One"),
                    new SurfaceItem("duplicate", "Two"),
                ]),
        ]);
        var duplicates = await CaptureAsync(() => api.ExchangeSurfaceAsync(request));
        duplicates.Error.Code.Should().Be("surface.exchange-invalid");
        duplicates.Error.Details!["reason"].Should().Be("sections");
        duplicates.Message.Should().NotContain("secret-output");
        duplicates.Error.Details.Values.Should().NotContain(value =>
            value.Contains("secret-output", StringComparison.Ordinal));

        provider.Result = new SurfaceExchangeResult(Revision: "bad rev");
        var badRevision = await CaptureAsync(() => api.ExchangeSurfaceAsync(request));
        badRevision.Error.Code.Should().Be("surface.exchange-invalid");
        badRevision.Error.Details!["reason"].Should().Be("revision");

        provider.Result = new SurfaceExchangeResult(
            Sections:
            [
                new SurfaceSection(
                    "exchange.rows",
                    "Rows",
                    Enumerable.Range(0, 2048)
                        .Select(index => new SurfaceItem(
                            $"row:{index}",
                            new string('t', 256)))
                        .ToArray()),
            ]);
        var tooLarge = await CaptureAsync(() => api.ExchangeSurfaceAsync(request));
        tooLarge.Error.Code.Should().Be("surface.exchange-too-large");
        tooLarge.Message.Should().NotContain("tttt");
    }

    [Fact]
    public async Task Effectful_direct_exchange_is_refused_and_submit_requires_bound_consent()
    {
        var provider = new FakeExchangeProvider(DefaultSurface())
        {
            Declarations = Declarations((WriteAction, [SurfaceFormEffects.Write])),
            Result = new SurfaceExchangeResult("written", Revision: RevisionB),
        };
        var runtime = Runtime(provider);
        var api = (ISurfaceExchangeApi)runtime.Api;
        var request = WriteRequest();

        var direct = await CaptureAsync(() => api.ExchangeSurfaceAsync(request));
        direct.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        direct.Error.Details!["required"].Should().Be("write");
        direct.Error.Details!["action"].Should().Be(WriteAction);
        provider.Requests.Should().BeEmpty();

        var plan = await api.PlanSurfaceExchangeAsync(request);
        foreach (var (consent, code) in new (ConsentGrant Consent, string Code)[]
                 {
                     (new ConsentGrant(), ApiErrorCodes.ConsentRequired),
                     (new ConsentGrant("other", plan.PlanHash, plan.RequiredGrants),
                         ApiErrorCodes.ConsentPlanMismatch),
                     (new ConsentGrant(plan.PlanId, "wrong", plan.RequiredGrants),
                         ApiErrorCodes.ConsentPlanMismatch),
                     (new ConsentGrant(plan.PlanId, plan.PlanHash),
                         ApiErrorCodes.ConsentRequired),
                 })
        {
            var error = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(request, consent));
            error.Error.Code.Should().Be(code);
        }
        provider.Requests.Should().BeEmpty();
        (await runtime.Api.QueryOperationsAsync(new OperationsQuery())).Items.Should().BeEmpty();
        runtime.State.Snapshot().Revision.Should().Be(0);

        var changedInput = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(
            request with { Input = "changed-input" }, Consent(plan)));
        changedInput.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        var changedRevision = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(
            request with { Revision = RevisionB }, Consent(plan)));
        changedRevision.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);

        provider.Declarations = Declarations(
            (WriteAction, [SurfaceFormEffects.Write, SurfaceFormEffects.Network]));
        var changedEffects = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(
            request, Consent(plan)));
        changedEffects.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        provider.Requests.Should().BeEmpty();

        provider.Declarations = Declarations((WriteAction, [SurfaceFormEffects.Write]));
        var changedPlan = await api.PlanSurfaceExchangeAsync(request);
        provider.Surface = WithItemTitle(provider.Surface, ItemId, "Note renamed");
        var changedSnapshot = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(
            request, Consent(changedPlan)));
        changedSnapshot.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        provider.Requests.Should().BeEmpty();

        provider.Surface = DefaultSurface();
        var freshPlan = await api.PlanSurfaceExchangeAsync(request);
        var result = await api.SubmitSurfaceExchangeAsync(request, Consent(freshPlan));
        result.Output.Should().Be("written");
        result.Revision.Should().Be(RevisionB);
        provider.Requests.Should().ContainSingle();
        runtime.State.Snapshot().Revision.Should().BeGreaterThan(0);
        (await runtime.Api.QueryOperationsAsync(new OperationsQuery())).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Refusals_map_codes_redact_inputs_and_cancellation_propagates()
    {
        var provider = new FakeExchangeProvider(DefaultSurface())
        {
            Declarations = Declarations(
                (ReadAction, []),
                (WriteAction, [SurfaceFormEffects.Write])),
        };
        var runtime = Runtime(provider);
        var api = (ISurfaceExchangeApi)runtime.Api;
        var request = WriteRequest();
        var plan = await api.PlanSurfaceExchangeAsync(request);
        var consent = Consent(plan);

        provider.ExchangeFailure = new SurfaceEditException(
            "surface.exchange-stale", "rejected secret-input and option-secret token=hidden");
        var stale = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(request, consent));
        stale.Error.Code.Should().Be("surface.exchange-stale");
        stale.Message.Should().NotContain("secret-input")
            .And.NotContain("option-secret")
            .And.NotContain("hidden");
        stale.Error.Details!.Values.Should().OnlyContain(value =>
            !value.Contains("secret-input", StringComparison.Ordinal)
            && !value.Contains("option-secret", StringComparison.Ordinal));

        provider.ExchangeFailure = new InvalidOperationException(
            "password=hunter2 secret-input option-secret");
        var generic = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(request, consent));
        generic.Error.Code.Should().Be("surface.exchange-rejected");
        generic.Message.Should().NotContain("hunter2")
            .And.NotContain("secret-input")
            .And.NotContain("option-secret");
        generic.Error.Details!["reason"].Should().NotContain("hunter2")
            .And.NotContain("secret-input")
            .And.NotContain("option-secret");

        provider.ExchangeFailure = new SurfaceEditException("bad code!", "refused");
        var unsafeCode = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(request, consent));
        unsafeCode.Error.Code.Should().Be("surface.exchange-rejected");

        provider.ExchangeFailure = new NotSupportedException("unavailable");
        var unsupported = await CaptureAsync(() => api.SubmitSurfaceExchangeAsync(request, consent));
        unsupported.Error.Code.Should().Be("surface.exchange-unsupported");
        runtime.State.Snapshot().Revision.Should().Be(0);

        provider.ExchangeFailure = null;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.OnExchange = async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            return new SurfaceExchangeResult();
        };
        using var cts = new CancellationTokenSource();
        var pending = api.SubmitSurfaceExchangeAsync(request, consent, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await FluentActions.Awaiting(() => pending)
            .Should().ThrowAsync<OperationCanceledException>();
        runtime.State.Snapshot().Revision.Should().Be(0);
    }

    [Fact]
    public async Task Undeclared_invalid_and_missing_exchange_inputs_are_refused_before_invocation()
    {
        var provider = new FakeExchangeProvider(DefaultSurface())
        {
            Declarations = Declarations((ReadAction, [])),
        };
        var runtime = Runtime(provider);
        var api = (ISurfaceExchangeApi)runtime.Api;

        var unknown = await CaptureAsync(() => api.PlanSurfaceExchangeAsync(
            new SurfaceExchangeRequest(SurfaceId, "undeclared")));
        unknown.Error.Code.Should().Be("surface.exchange-unsupported");

        var missingItem = await CaptureAsync(() => api.PlanSurfaceExchangeAsync(
            new SurfaceExchangeRequest(SurfaceId, ReadAction, ItemId: "item:missing")));
        missingItem.Error.Code.Should().Be("surface.item-not-found");

        provider.Declarations = Declarations((ReadAction, ["execute"]));
        var unknownEffect = await CaptureAsync(() => api.PlanSurfaceExchangeAsync(
            new SurfaceExchangeRequest(SurfaceId, ReadAction)));
        unknownEffect.Error.Code.Should().Be("surface.exchange-invalid");

        provider.Declarations = Declarations(
            (ReadAction, ["write", "delete", "network", "process", "write"]));
        var tooManyEffects = await CaptureAsync(() => api.PlanSurfaceExchangeAsync(
            new SurfaceExchangeRequest(SurfaceId, ReadAction)));
        tooManyEffects.Error.Code.Should().Be("surface.exchange-invalid");

        provider.Declarations = null;
        var missingDeclarations = await CaptureAsync(() => api.PlanSurfaceExchangeAsync(
            new SurfaceExchangeRequest(SurfaceId, ReadAction)));
        missingDeclarations.Error.Code.Should().Be("surface.exchange-unsupported");

        provider.DeclarationFailure = new InvalidOperationException("password=leaked");
        var throwingDeclarations = await CaptureAsync(() => api.PlanSurfaceExchangeAsync(
            new SurfaceExchangeRequest(SurfaceId, ReadAction)));
        throwingDeclarations.Error.Code.Should().Be("surface.exchange-invalid");
        throwingDeclarations.Message.Should().NotContain("leaked");

        provider.DeclarationFailure = null;
        provider.Declarations = Declarations((ReadAction, []));
        provider.Result = new SurfaceExchangeResult("surface-scoped");
        var surfaceScoped = await api.ExchangeSurfaceAsync(
            new SurfaceExchangeRequest(SurfaceId, ReadAction));
        surfaceScoped.Output.Should().Be("surface-scoped");
        provider.Requests.Should().ContainSingle()
            .Which.ItemId.Should().BeNull();

        var plainProvider = new FakePlainProvider(DefaultSurface());
        var plainRuntime = Runtime(plainProvider);
        var notExchange = await CaptureAsync(() => ((ISurfaceExchangeApi)plainRuntime.Api)
            .PlanSurfaceExchangeAsync(new SurfaceExchangeRequest(SurfaceId, ReadAction)));
        notExchange.Error.Code.Should().Be("surface.exchange-unsupported");
        plainProvider.ReadCalled.Should().BeTrue();
        provider.Requests.Should().HaveCount(1);
    }

    [Fact]
    public async Task Authorized_module_placement_runs_exchange_and_refused_module_does_not()
    {
        var provider = new FakeExchangeProvider(DefaultSurface())
        {
            Declarations = Declarations((WriteAction, [SurfaceFormEffects.Write])),
            Result = new SurfaceExchangeResult("written"),
        };
        var operations = new List<string>();
        var runtime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry(provider, "sharing");
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "sharing",
                    OnAuthorize = (_, operation) => operations.Add(operation),
                };
            });
        var api = (ISurfaceExchangeApi)runtime.Api;
        var request = WriteRequest();
        var plan = await api.PlanSurfaceExchangeAsync(request);
        var result = await api.SubmitSurfaceExchangeAsync(request, Consent(plan));
        result.Output.Should().Be("written");
        operations.Should().Contain("surface.exchange");

        var refused = new FakeExchangeProvider(DefaultSurface())
        {
            Declarations = Declarations((ReadAction, [])),
        };
        var refusedRuntime = ApiFixtures.Runtime(
            [],
            configure: deps =>
            {
                deps.Surfaces = Registry(refused, "sharing");
                deps.ModuleDispatcher = new FakeModuleDispatcher
                {
                    ModuleOwner = _ => "sharing",
                    OnAuthorize = (_, _) => throw new ApiException(new ApiError(
                        "sandbox.unavailable",
                        "module is sandboxed")),
                };
            });
        var refusedAction = await CaptureAsync(() => ((ISurfaceExchangeApi)refusedRuntime.Api)
            .PlanSurfaceExchangeAsync(new SurfaceExchangeRequest(SurfaceId, ReadAction)));
        refusedAction.Error.Code.Should().Be("sandbox.unavailable");
        refused.ReadCalled.Should().BeFalse();
        refused.Requests.Should().BeEmpty();
    }

    private static SurfaceExchangeRequest WriteRequest() =>
        new(
            SurfaceId,
            WriteAction,
            ItemId: ItemId,
            Input: "secret-input",
            Options: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = "option-secret",
                ["extra"] = "second",
            },
            Revision: Revision);

    private static SurfaceExchangeRequest ReorderedRequest =>
        WriteRequest() with
        {
            Options = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["mode"] = "option-secret",
                ["extra"] = "second",
            },
        };

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Declarations(
        params (string Action, string[] Effects)[] entries)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (action, effects) in entries)
            map[action] = effects;
        return map;
    }

    private static ModuleSurface DefaultSurface() =>
        new(
            SurfaceId,
            "Sharing",
            [
                new SurfaceSection(
                    "sharing.overview",
                    "Sharing",
                    [
                        new SurfaceItem(ItemId, "Note", "Local note", "eco:test"),
                        new SurfaceItem(OtherItemId, "Other", "Second row", "eco:test"),
                    ]),
            ]);

    private static ModuleSurface WithItemTitle(
        ModuleSurface surface,
        string itemId,
        string title) =>
        surface with
        {
            Sections = surface.Sections
                .Select(section => section with
                {
                    Items = section.Items
                        .Select(item => string.Equals(item.Id, itemId, StringComparison.Ordinal)
                            ? item with { Title = title }
                            : item)
                        .ToArray(),
                })
                .ToArray(),
        };

    private static ApplicationRuntime Runtime(
        IModuleSurfaceProvider provider,
        string? owner = "sharing") =>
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

    private static ConsentGrant Consent(EffectPlanView plan) =>
        new(plan.PlanId, plan.PlanHash, plan.RequiredGrants);

    private static async Task<ApiException> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (ApiException exception)
        {
            return exception;
        }
        throw new InvalidOperationException("The surface exchange call was accepted.");
    }

    private sealed class FakeExchangeProvider(ModuleSurface surface) : ISurfaceExchangeProvider
    {
        public ModuleSurface Surface { get; set; } = surface;

        public IReadOnlyDictionary<string, IReadOnlyList<string>>? Declarations { get; set; }

        public Exception? DeclarationFailure { get; set; }

        public bool ReadCalled { get; private set; }

        public List<SurfaceExchangeRequest> Requests { get; } = [];

        public SurfaceExchangeResult? Result { get; set; }

        public Exception? ExchangeFailure { get; set; }

        public Func<SurfaceExchangeRequest, CancellationToken, Task<SurfaceExchangeResult>>? OnExchange
        {
            get;
            set;
        }

        public IReadOnlyDictionary<string, IReadOnlyList<string>> Exchanges
        {
            get
            {
                if (DeclarationFailure is not null)
                    throw DeclarationFailure;
                return Declarations!;
            }
        }

        public Task<ModuleSurface> ReadAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalled = true;
            return Task.FromResult(Surface);
        }

        public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct) =>
            throw new NotSupportedException();

        public async Task<SurfaceExchangeResult> ExchangeAsync(
            SurfaceExchangeRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add(request);
            if (OnExchange is not null)
                return await OnExchange(request, ct).ConfigureAwait(false);
            if (ExchangeFailure is not null)
                throw ExchangeFailure;
            return Result!;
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
