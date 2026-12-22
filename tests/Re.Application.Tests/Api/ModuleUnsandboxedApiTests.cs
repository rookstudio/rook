using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Application.Api;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class ModuleUnsandboxedApiTests
{
    [Fact]
    public async Task Plan_contract_requires_write_and_execute_and_matching_plan()
    {
        var source = new FakeUnsandboxedSource
        {
            GrantObservation = Observation(),
        };
        var runtime = UnsandboxedRuntime(source);
        var plan = await runtime.Api.PlanModuleUnsandboxedGrantAsync(" module-a ");

        source.LastPlanModuleId.Should().Be("module-a");
        plan.Action.Should().Be("grant");
        plan.ModuleId.Should().Be("module-a");
        plan.Version.Should().Be("1.0.0");
        plan.CanonicalDescriptorDigest.Should().Be(new string('a', 64));
        plan.TreeDigest.Should().Be(new string('b', 64));
        plan.PackageSha256.Should().Be(new string('c', 64));
        plan.SignerSha256.Should().Be(new string('d', 64));
        plan.PlatformRid.Should().Be("linux-x64");
        plan.ProfileScope.Should().Be("profile:/tmp/rook");
        plan.PlacementPolicy.Should().Be("official-guest");
        plan.Placement.Should().Be("guest");
        plan.PlanId.Should().StartWith("module.unsandboxed.grant:");
        plan.PlanHash.Should().NotBeNullOrWhiteSpace();
        plan.CanApply.Should().BeTrue();
        plan.Effects.Select(effect => effect.Kind).Should().BeEquivalentTo(
            [EffectKind.Write, EffectKind.Execute]);
        plan.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Execute);
        plan.Risks.Should().Contain(risk => risk.Contains("trusted", StringComparison.Ordinal));

        var missing = () => runtime.Api.GrantModuleUnsandboxedAsync(
            "module-a", new ConsentGrant());
        (await missing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var missingExecute = () => runtime.Api.GrantModuleUnsandboxedAsync(
            "module-a",
            new ConsentGrant(plan.PlanId, plan.PlanHash, [EffectKind.Write]));
        var missingError = (await missingExecute.Should().ThrowAsync<ApiException>()).Which;
        missingError.Error.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        missingError.Error.Details!["missing"].Should().Contain("execute");

        var wrongPlan = () => runtime.Api.GrantModuleUnsandboxedAsync(
            "module-a",
            new ConsentGrant("other-plan", plan.PlanHash, plan.RequiredGrants));
        (await wrongPlan.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        source.GrantCalls.Should().Be(0);

        var consent = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        var handle = await runtime.Api.GrantModuleUnsandboxedAsync(
            "module-a", consent, idempotencyKey: "grant-module-1");
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.IsSuccess.Should().BeTrue();
        outcome.Error.Should().BeNull();
        outcome.Value.Should().NotBeNull();
        var value = outcome.Value!;
        value.Action.Should().Be("grant");
        value.ModuleId.Should().Be("module-a");
        value.Granted.Should().BeTrue();
        value.Revoked.Should().BeFalse();
        value.GrantId.Should().Be("grant-1");
        value.State.Should().Be("active");
        value.Changed.Should().BeTrue();
        value.Activated.Should().BeTrue();
        source.GrantCalls.Should().Be(1);

        var json = JsonSerializer.SerializeToUtf8Bytes(
            value, ApplicationApiJsonContext.Default.ModuleUnsandboxedOutcome);
        var decoded = JsonSerializer.Deserialize(
            json, ApplicationApiJsonContext.Default.ModuleUnsandboxedOutcome);
        decoded.Should().BeEquivalentTo(value);
        OperationResultContracts.TryGet(typeof(ModuleUnsandboxedOutcome), out var contract)
            .Should().BeTrue();
        contract!.Id.Should().Be("re.application.result.module-unsandboxed-outcome");
        OperationResultContracts.TrySerialize(
                value, typeof(ModuleUnsandboxedOutcome), out var payload, out var serializeError)
            .Should().BeTrue(serializeError?.Message);
        OperationResultContracts.TryDeserialize<ModuleUnsandboxedOutcome>(
                payload, contract, out var roundTrip, out var deserializeError)
            .Should().BeTrue(deserializeError?.Message);
        roundTrip.Should().BeEquivalentTo(value);

        // Catalog state changes after the reviewed plan are refused by re-planning.
        runtime.NotifyCatalogChanged("gen-2", "digest-2", "permissive", "4");
        var stale = () => runtime.Api.GrantModuleUnsandboxedAsync(
            "module-a", consent, idempotencyKey: "stale-plan");
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        source.GrantCalls.Should().Be(1);

        // A changed host observation fingerprint is likewise refused before mutation.
        var freshPlan = await runtime.Api.PlanModuleUnsandboxedGrantAsync("module-a");
        source.GrantObservation = Observation(fingerprint: "fingerprint-2");
        var changed = () => runtime.Api.GrantModuleUnsandboxedAsync(
            "module-a",
            new ConsentGrant(freshPlan.PlanId, freshPlan.PlanHash, freshPlan.RequiredGrants),
            idempotencyKey: "changed-observation");
        (await changed.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        source.GrantCalls.Should().Be(1);
    }

    [Fact]
    public async Task Force_guest_plan_is_not_applicable_and_grant_refuses_with_typed_error()
    {
        var source = new FakeUnsandboxedSource
        {
            GrantObservation = Observation(
                canApply: false,
                refusalCode: ModuleErrorCodes.UnsandboxedForceGuest,
                refusalMessage: "force-guest ignores grants"),
        };
        var runtime = UnsandboxedRuntime(source);
        var plan = await runtime.Api.PlanModuleUnsandboxedGrantAsync("module-a");
        plan.CanApply.Should().BeFalse();
        plan.RefusalCode.Should().Be(ModuleErrorCodes.UnsandboxedForceGuest);
        plan.Diagnostics.Should().Contain(item =>
            item.Code == ModuleErrorCodes.UnsandboxedRefused
            && item.Message.Contains("force-guest", StringComparison.Ordinal));

        var attempt = () => runtime.Api.GrantModuleUnsandboxedAsync(
            "module-a",
            new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants));
        var error = (await attempt.Should().ThrowAsync<ApiException>()).Which;
        error.Error.Code.Should().Be(ModuleErrorCodes.UnsandboxedForceGuest);
        source.GrantCalls.Should().Be(0);
    }

    [Fact]
    public async Task Revoke_plans_write_execute_consent_reports_durable_outcome_and_missing_capability_fails_closed()
    {
        var source = new FakeUnsandboxedSource
        {
            GrantObservation = Observation(),
            RevokeObservation = Observation(action: "revoke", canApply: true),
        };
        var runtime = UnsandboxedRuntime(source);
        var plan = await runtime.Api.PlanModuleUnsandboxedRevokeAsync("module-a");
        plan.Action.Should().Be("revoke");
        plan.PlanId.Should().StartWith("module.unsandboxed.revoke:");
        plan.RequiredGrants.Should().Equal(EffectKind.Write, EffectKind.Execute);
        plan.Effects.Select(effect => effect.Kind).Should().BeEquivalentTo(
            [EffectKind.Write, EffectKind.Execute]);

        var consent = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        var outcome = await (await runtime.Api.RevokeModuleUnsandboxedAsync("module-a", consent))
            .WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value!.Revoked.Should().BeTrue();
        outcome.Value.State.Should().Be("revoked");
        source.RevokeCalls.Should().Be(1);

        // Missing capability fails closed with a typed capability error.
        var missing = ApiFixtures.Runtime(
            [],
            configure: dependencies => dependencies.Settings = new ApiFakeSettings());
        var planMissing = () => missing.Api.PlanModuleUnsandboxedGrantAsync("module-a");
        (await planMissing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        var grantMissing = () => missing.Api.GrantModuleUnsandboxedAsync(
            "module-a", new ConsentGrant("p", "h", [EffectKind.Write, EffectKind.Execute]));
        (await grantMissing.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
    }

    private static ApplicationRuntime UnsandboxedRuntime(FakeUnsandboxedSource source) =>
        ApiFixtures.Runtime(
            [],
            configure: dependencies =>
            {
                dependencies.UnsandboxedGrants = source;
                dependencies.Settings = new ApiFakeSettings();
            });

    private static ModuleUnsandboxedObservation Observation(
        string action = "grant",
        bool canApply = true,
        string? refusalCode = null,
        string? refusalMessage = null,
        string fingerprint = "fingerprint-1") =>
        new(
            action,
            "module-a",
            "1.0.0",
            new string('a', 64),
            new string('b', 64),
            new string('c', 64),
            "Module.dll",
            "signed",
            "release",
            new string('d', 64),
            "linux-x64",
            "profile:/tmp/rook",
            "official-guest",
            "publisher-registry",
            "guest",
            "none",
            null,
            null,
            canApply,
            refusalCode,
            refusalMessage,
            fingerprint,
            [
                new ApiDiagnostic(
                    canApply ? "module.unsandboxed.grant-ready" : ModuleErrorCodes.UnsandboxedRefused,
                    canApply ? ApiSeverity.Warning : ApiSeverity.Error,
                    canApply ? "ready" : refusalMessage ?? "refused"),
            ],
            ["warning"],
            ["trusted code"]);

    private sealed class FakeUnsandboxedSource : IModuleUnsandboxedGrantSource
    {
        public ModuleUnsandboxedObservation GrantObservation { get; set; } = Observation();
        public ModuleUnsandboxedObservation RevokeObservation { get; set; } =
            Observation(action: "revoke");
        public ModuleUnsandboxedExecution? GrantExecution { get; set; }
        public ModuleUnsandboxedExecution? RevokeExecution { get; set; }
        public string? LastPlanModuleId { get; private set; }
        public ModuleUnsandboxedObservation? LastGrantObservation { get; private set; }
        public int PlanCalls { get; private set; }
        public int GrantCalls { get; private set; }
        public int RevokeCalls { get; private set; }

        public Task<ModuleUnsandboxedObservation> PlanGrantAsync(
            string moduleId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            PlanCalls++;
            LastPlanModuleId = moduleId;
            return Task.FromResult(GrantObservation);
        }

        public Task<ModuleUnsandboxedExecution> GrantAsync(
            string moduleId,
            ModuleUnsandboxedObservation observation,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            GrantCalls++;
            LastGrantObservation = observation;
            return Task.FromResult(GrantExecution ?? new ModuleUnsandboxedExecution(
                new ModuleUnsandboxedOutcome(
                    "grant",
                    moduleId,
                    observation.Version,
                    Granted: true,
                    Revoked: false,
                    GrantId: "grant-1",
                    State: "active",
                    Changed: true,
                    Activated: true,
                    RestartRequired: false,
                    CatalogGeneration: "gen-2",
                    ReloadDiagnostics:
                    [
                        new ApiDiagnostic(
                            "module.unsandboxed.grant-activated",
                            ApiSeverity.Info,
                            "activated"),
                    ],
                    Warnings: ["warning"]),
                null));
        }

        public Task<ModuleUnsandboxedObservation> PlanRevokeAsync(
            string moduleId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            LastPlanModuleId = moduleId;
            return Task.FromResult(RevokeObservation);
        }

        public Task<ModuleUnsandboxedExecution> RevokeAsync(
            string moduleId,
            ModuleUnsandboxedObservation observation,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            RevokeCalls++;
            return Task.FromResult(RevokeExecution ?? new ModuleUnsandboxedExecution(
                new ModuleUnsandboxedOutcome(
                    "revoke",
                    moduleId,
                    observation.Version,
                    Granted: false,
                    Revoked: true,
                    GrantId: "grant-1",
                    State: "revoked",
                    Changed: true,
                    Activated: false,
                    RestartRequired: false,
                    CatalogGeneration: "gen-2",
                    ReloadDiagnostics:
                    [
                        new ApiDiagnostic(
                            "module.unsandboxed.revoked",
                            ApiSeverity.Info,
                            "revoked"),
                    ],
                    Warnings: ["warning"]),
                null));
        }
    }
}
