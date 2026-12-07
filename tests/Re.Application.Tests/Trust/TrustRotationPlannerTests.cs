using System.Security.Cryptography;
using FluentAssertions;
using Re.Application.Trust;

namespace Re.Application.Tests.Trust;

/// <summary>A rotation window is only well formed when both anchors are distinct P-256 public
/// keys and the role actually has a current-plus-previous verifier.</summary>
public sealed class TrustRotationPlannerTests
{
    [Fact]
    public void Update_plan_names_the_current_and_previous_variables()
    {
        using var current = P256();
        using var next = P256();

        var plan = TrustRotationPlanner.Plan(
            "UPDATE", current.ExportSubjectPublicKeyInfoPem(), next.ExportSubjectPublicKeyInfoPem());

        plan.Role.Should().Be("update");
        plan.CurrentVariable.Should().Be("RL_UPDATE_TRUST_KEY");
        plan.PreviousVariable.Should().Be("RL_UPDATE_PREVIOUS_TRUST_KEY");
        plan.CurrentFingerprint.Should().MatchRegex("^[0-9a-f]{64}$");
        plan.NextFingerprint.Should().NotBe(plan.CurrentFingerprint);
        plan.CurrentKeyPem.Should().StartWith("-----BEGIN PUBLIC KEY-----");
    }

    [Fact]
    public void Revocation_plan_names_the_revocation_variables()
    {
        using var current = P256();
        using var next = P256();

        var plan = TrustRotationPlanner.Plan(
            "revocation",
            current.ExportSubjectPublicKeyInfoPem(),
            next.ExportSubjectPublicKeyInfoPem());

        plan.CurrentVariable.Should().Be("RL_REVOCATION_TRUST_KEY");
        plan.PreviousVariable.Should().Be("RL_REVOCATION_PREVIOUS_TRUST_KEY");
    }

    [Fact]
    public void Module_plan_uses_the_ordered_key_set_variable()
    {
        using var current = P256();
        using var next = P256();

        var plan = TrustRotationPlanner.Plan(
            "module",
            current.ExportSubjectPublicKeyInfoPem(),
            next.ExportSubjectPublicKeyInfoPem());

        plan.CurrentVariable.Should().Be("RL_MODULE_TRUST_KEYS");
        plan.PreviousVariable.Should().BeNull();
    }

    [Fact]
    public void The_registry_anchor_is_refused()
    {
        using var current = P256();
        using var next = P256();

        var action = () => TrustRotationPlanner.Plan(
            "registry",
            current.ExportSubjectPublicKeyInfoPem(),
            next.ExportSubjectPublicKeyInfoPem());

        action.Should().Throw<ArgumentException>().WithMessage("*release-only anchor*");
    }

    [Fact]
    public void The_same_key_cannot_open_a_window()
    {
        using var key = P256();
        var pem = key.ExportSubjectPublicKeyInfoPem();

        var action = () => TrustRotationPlanner.Plan("update", pem, pem);

        action.Should().Throw<ArgumentException>().WithMessage("*same key*");
    }

    [Fact]
    public void Private_keys_and_other_curves_are_refused()
    {
        using var p256 = P256();
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var other = P256();

        var privateKey = () => TrustRotationPlanner.Plan(
            "update", p256.ExportPkcs8PrivateKeyPem(), other.ExportSubjectPublicKeyInfoPem());
        privateKey.Should().Throw<ArgumentException>().WithMessage("*public anchors only*");

        var wrongCurve = () => TrustRotationPlanner.Plan(
            "update", p256.ExportSubjectPublicKeyInfoPem(), p384.ExportSubjectPublicKeyInfoPem());
        wrongCurve.Should().Throw<ArgumentException>().WithMessage("*P-256*");
    }

    private static ECDsa P256() => ECDsa.Create(ECCurve.NamedCurves.nistP256);
}
