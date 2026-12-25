using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.Consent;

namespace Rook.Desktop.Core.Tests.Consent;

public sealed class SimpleConsentPolicyTests
{
    private static EffectPlanView Plan(
        IReadOnlyList<EffectKind> required,
        bool canApply = true,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            "plan-1",
            "hash-1",
            canApply,
            required.Select(kind => new Effect(kind, "test")).ToArray(),
            required,
            diagnostics ?? []);

    [Fact]
    public void Direct_requires_allowed_ordinary_kinds_and_never_broadens_grants()
    {
        var plan = Plan([EffectKind.Write, EffectKind.Network]);
        SimpleConsentPolicy.CanApplyDirectly(
            plan, [EffectKind.Write, EffectKind.Network, EffectKind.Delete], false).Should().BeTrue();
        SimpleConsentPolicy.CanApplyDirectly(plan, [EffectKind.Write], false).Should().BeFalse();
        SimpleConsentPolicy.CanApplyDirectly(plan, [], false).Should().BeFalse();

        var approval = SimpleConsentPolicy.DirectApproval(
            plan, [EffectKind.Write, EffectKind.Network], false);
        approval.Confirmed.Should().BeTrue();
        approval.ConfirmedGrants.Should().Equal(EffectKind.Write, EffectKind.Network);
        approval.AcknowledgedPlanHash.Should().Be("hash-1");
    }

    [Fact]
    public void Direct_never_accepts_destructive_trust_warning_or_unsandboxed_plans()
    {
        SimpleConsentPolicy.CanApplyDirectly(
                Plan([EffectKind.Delete]), [EffectKind.Delete], false)
            .Should().BeFalse("deletion stays explicitly confirmed");
        SimpleConsentPolicy.CanApplyDirectly(
                Plan([EffectKind.Secret]), [EffectKind.Secret], false)
            .Should().BeFalse("credentials stay explicitly confirmed");
        SimpleConsentPolicy.CanApplyDirectly(
                Plan([EffectKind.Prompt]), [EffectKind.Prompt], false)
            .Should().BeFalse("prompts stay explicitly confirmed");
        SimpleConsentPolicy.CanApplyDirectly(
                Plan([EffectKind.Execute]), [EffectKind.Execute], false)
            .Should().BeFalse("execute is only direct for an explicitly allowed signed module install");
        SimpleConsentPolicy.CanApplyDirectly(
                Plan([EffectKind.Write], canApply: false), [EffectKind.Write], false)
            .Should().BeFalse();
        SimpleConsentPolicy.CanApplyDirectly(
                Plan(
                    [EffectKind.Write],
                    diagnostics: [new ApiDiagnostic("warning", ApiSeverity.Warning, "Check this")]),
                [EffectKind.Write],
                false)
            .Should().BeFalse("warnings need explicit confirmation");
        SimpleConsentPolicy.CanApplyDirectly(
                Plan([EffectKind.Write]), [EffectKind.Write], requiresPlanHashAcknowledgement: true)
            .Should().BeFalse("trust promotion never auto-acknowledges its plan hash");

        var unsandboxed = new ModuleUnsandboxedPlanView(
            "unsandboxed-plan",
            "unsandboxed-hash",
            true,
            [new Effect(EffectKind.Write, "module"), new Effect(EffectKind.Execute, "module")],
            [EffectKind.Write, EffectKind.Execute],
            [],
            "grant",
            "sample-module",
            "1.0.0",
            new string('a', 64),
            new string('b', 64),
            new string('c', 64),
            "Sample.dll",
            "signed",
            "publisher",
            new string('d', 64),
            "linux-x64",
            "profile",
            "policy",
            "guest",
            "main",
            "none",
            null,
            null,
            null,
            null,
            ["It can run outside the sandbox."],
            []);
        SimpleConsentPolicy.CanApplyDirectly(
                unsandboxed,
                [EffectKind.Write, EffectKind.Execute],
                requiresPlanHashAcknowledgement: true)
            .Should().BeFalse();
    }

    [Fact]
    public void Unsandboxed_prompts_name_module_risks_and_actual_permissions()
    {
        var grant = new ModuleUnsandboxedPlanView(
            "unsandboxed-plan",
            "unsandboxed-hash",
            true,
            [new Effect(EffectKind.Write, "module"), new Effect(EffectKind.Execute, "module")],
            [EffectKind.Write, EffectKind.Execute],
            [],
            "grant",
            "sample-module",
            "1.0.0",
            new string('a', 64),
            new string('b', 64),
            new string('c', 64),
            "Sample.dll",
            "signed",
            "publisher",
            new string('d', 64),
            "linux-x64",
            "profile",
            "policy",
            "guest",
            "main",
            "none",
            null,
            null,
            null,
            null,
            ["It can run outside the sandbox."],
            []);
        var prompt = SimpleConsentPolicy.UnsandboxedPrompt(grant);
        prompt.ActionLabel.Should().Be("Allow full access");
        prompt.Message.Should().Contain("sample-module")
            .And.Contain("It can run outside the sandbox.")
            .And.Contain("change files and saved data")
            .And.Contain("run its code");

        var revoke = grant with { Action = "revoke" };
        var revokePrompt = SimpleConsentPolicy.UnsandboxedPrompt(revoke);
        revokePrompt.ActionLabel.Should().Be("Remove full access");
        revokePrompt.Message.Should().Contain("sample-module");
    }
}
