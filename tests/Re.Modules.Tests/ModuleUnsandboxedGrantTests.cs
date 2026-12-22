using FluentAssertions;
using Re.Abi;
using Re.Modules;
using Re.Testing;

namespace Re.Modules.Tests;

/// <summary>Durable unsandboxed grant store validation, exact identity matching and the pure
/// placement matrix that keeps force-guest and missing/mismatched grants fail-closed.</summary>
public sealed class ModuleUnsandboxedGrantTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Grant_store_roundtrips_revocation_tombstone_and_fails_closed_on_malformed_rows()
    {
        var store = new ModuleUnsandboxedGrantStore(new InMemoryStore());
        var identity = Identity("module-a");
        var grant = ModuleUnsandboxedGrant.Create(
            identity,
            "grant-1",
            Now,
            "cli:tester");
        var record = ModuleUnsandboxedGrantRecord.ForScope(identity.ProfileScope, [grant]);

        var written = await store.WriteAsync(record);
        written.Error.Should().BeNull();
        var read = await store.ReadAsync(identity.ProfileScope);
        read.Error.Should().BeNull();
        read.Record.Should().NotBeNull();
        read.Record!.FindActive(identity, Now.AddMinutes(1))!.GrantId.Should().Be("grant-1");

        // A different profile scope never sees the grant and fails closed on a mismatched row.
        var otherScope = await store.ReadAsync("profile:/other");
        otherScope.Exists.Should().BeFalse();
        otherScope.Record.Should().BeNull();

        // A revoked grant stays as an audited tombstone and never matches again.
        var revoked = grant.Revoke(Now.AddMinutes(2), "cli:tester", "revoked by user");
        var revokeRecord = record with { Grants = [revoked] };
        (await store.WriteAsync(revokeRecord)).Error.Should().BeNull();
        var afterRevoke = await store.ReadAsync(identity.ProfileScope);
        afterRevoke.Error.Should().BeNull();
        afterRevoke.Record!.FindActive(identity, Now.AddMinutes(3)).Should().BeNull();
        afterRevoke.Record.StateForModule("module-a", Now.AddMinutes(3))
            .Should().Be("revoked");

        // Expired active grants also never match.
        var expired = ModuleUnsandboxedGrant.Create(
            identity,
            "grant-expired",
            Now.AddHours(-2),
            "cli:tester",
            expiresAt: Now.AddHours(-1));
        var expiredRecord = ModuleUnsandboxedGrantRecord.ForScope(
            identity.ProfileScope,
            [expired]);
        (await store.WriteAsync(expiredRecord)).Error.Should().BeNull();
        var afterExpire = await store.ReadAsync(identity.ProfileScope);
        afterExpire.Record!.FindActive(identity, Now).Should().BeNull();
        afterExpire.Record.StateForModule("module-a", Now).Should().Be("expired");

        // Malformed stored rows are refused on write and reported on read.
        var malformed = record with
        {
            Grants = [grant with { CanonicalDescriptorDigest = "not-a-digest" }],
        };
        var rejected = await store.WriteAsync(malformed);
        rejected.Error.Should().Contain("invalid");

        var corruptStore = new InMemoryStore();
        var component = new ModuleUnsandboxedGrantStore(corruptStore);
        await corruptStore.SetAsync(
            new EntityRef(
                ModuleUnsandboxedGrantRecord.ComponentId,
                "scope-" + Convert.ToHexStringLower(
                    System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes(identity.ProfileScope)))[..32]),
            record with { DocumentKind = "wrong-kind" });
        var corruptRead = await component.ReadAsync(identity.ProfileScope);
        corruptRead.Error.Should().NotBeNull();
        corruptRead.Record.Should().BeNull();
    }

    [Fact]
    public void Grant_matching_binds_exact_identity_signer_platform_profile_and_expiry()
    {
        var identity = Identity("module-a");
        var record = ModuleUnsandboxedGrantRecord.ForScope(
            identity.ProfileScope,
            [ModuleUnsandboxedGrant.Create(identity, "grant-1", Now, "cli:tester")]);

        record.FindActive(identity, Now.AddMinutes(1))!.GrantId.Should().Be("grant-1");
        record.FindActive(identity with { Version = "2.0.0" }, Now.AddMinutes(1)).Should().BeNull();
        record.FindActive(
            identity with { CanonicalDescriptorDigest = new string('f', 64) },
            Now.AddMinutes(1)).Should().BeNull();
        record.FindActive(
            identity with { TreeDigest = new string('f', 64) },
            Now.AddMinutes(1)).Should().BeNull();
        record.FindActive(
            identity with { PackageSha256 = new string('f', 64) },
            Now.AddMinutes(1)).Should().BeNull();
        record.FindActive(
            identity with { SignerSha256 = new string('e', 64) },
            Now.AddMinutes(1)).Should().BeNull();
        record.FindActive(
            identity with { Verification = "unsigned", SignerId = null, SignerSha256 = null },
            Now.AddMinutes(1)).Should().BeNull();
        record.FindActive(
            identity with { PlatformRid = "win-x64" },
            Now.AddMinutes(1)).Should().BeNull();
        record.FindActive(
            identity with { ProfileScope = "profile:/other" },
            Now.AddMinutes(1)).Should().BeNull();

        var expired = record with
        {
            Grants =
            [
                record.Grants![0] with
                {
                    ExpiresAt = Now.AddMinutes(-1),
                },
            ],
        };
        expired.FindActive(identity, Now).Should().BeNull();

        var revoked = record with
        {
            Grants =
            [
                record.Grants![0].Revoke(Now, "cli:tester", "revoked"),
            ],
        };
        revoked.FindActive(identity, Now.AddMinutes(1)).Should().BeNull();
    }

    [Fact]
    public void Placement_matrix_grants_override_guest_only_without_force_guest()
    {
        var officialGuest = ModulePlacementPolicy.OfficialGuest;
        var officialInProcess = ModulePlacementPolicy.OfficialInProcess;
        var forceGuest = ModulePlacementPolicy.ForceGuest;

        // Valid grant overrides guest placement for official and publisher roles.
        var grantedOfficial = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: true,
            "official-a",
            hasValidUnsandboxedGrant: true,
            grantId: "grant-1");
        grantedOfficial.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        grantedOfficial.Reason.Should().Be(ModulePlacementReason.UnsandboxedGrant);
        grantedOfficial.IsGrantAuthorized.Should().BeTrue();

        var grantedPublisher = ModulePlacementRules.Decide(
            officialInProcess,
            ModulePlacementRole.PublisherRegistry,
            hasGrants: true,
            "third-party",
            hasValidUnsandboxedGrant: true,
            grantId: "grant-2");
        grantedPublisher.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        grantedPublisher.GrantId.Should().Be("grant-2");

        // Missing grant never falls back to in-process for a guest-placed package.
        var officialWithoutGrant = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: true,
            "official-a");
        officialWithoutGrant.Kind.Should().Be(ModulePlacementDecisionKind.Guest);

        var publisherWithoutGrant = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.PublisherRegistry,
            hasGrants: true,
            "third-party");
        publisherWithoutGrant.Kind.Should().Be(ModulePlacementDecisionKind.Guest);

        // A publisher package without grants uses the same in-process default as an ungranted
        // official add-on: the API surface is identical, only admission authority differs.
        var inProcessPublisher = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.PublisherRegistry,
            hasGrants: false,
            "third-party");
        inProcessPublisher.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        inProcessPublisher.Reason
            .Should().Be(ModulePlacementReason.PublisherInProcessWithoutGrants);

        // Explicit development authority-free admission remains in-process.
        var developerPublisher = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.PublisherRegistry,
            hasGrants: false,
            "third-party",
            developmentAuthorityFree: true);
        developerPublisher.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        developerPublisher.Reason.Should().Be(ModulePlacementReason.PublisherDevelopmentAdmission);

        // Force-guest ignores every grant: guest with signed grants, typed refusal without.
        var forceGuestWithGrants = ModulePlacementRules.Decide(
            forceGuest,
            ModulePlacementRole.PublisherRegistry,
            hasGrants: true,
            "third-party",
            hasValidUnsandboxedGrant: true,
            grantId: "grant-2");
        forceGuestWithGrants.Kind.Should().Be(ModulePlacementDecisionKind.Guest);
        forceGuestWithGrants.IsGrantAuthorized.Should().BeFalse();

        var forceGuestWithoutGrants = ModulePlacementRules.Decide(
            forceGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: false,
            "official-a",
            hasValidUnsandboxedGrant: true,
            grantId: "grant-1");
        forceGuestWithoutGrants.Kind.Should().Be(ModulePlacementDecisionKind.Refused);
        forceGuestWithoutGrants.RefusalCode
            .Should().Be(ModulePlacementRefusalCodes.ForceGuestNoGrants);

        var forceGuestPublisherWithoutGrants = ModulePlacementRules.Decide(
            forceGuest,
            ModulePlacementRole.PublisherRegistry,
            hasGrants: false,
            "third-party",
            hasValidUnsandboxedGrant: true,
            grantId: "grant-2");
        forceGuestPublisherWithoutGrants.Kind.Should().Be(ModulePlacementDecisionKind.Refused);
        forceGuestPublisherWithoutGrants.RefusalCode
            .Should().Be(ModulePlacementRefusalCodes.ForceGuestNoGrants);

        // Official default behavior without grants stays in-process.
        var officialNoGrants = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: false,
            "official-a");
        officialNoGrants.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        officialNoGrants.Reason.Should().Be(ModulePlacementReason.OfficialGuestWithoutGrants);

        // Host release and bundled modules are always in-process.
        ModulePlacementRules.Decide(
                forceGuest,
                ModulePlacementRole.HostRelease,
                hasGrants: true,
                "host-release")
            .Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        ModulePlacementRules.Decide(
                forceGuest,
                ModulePlacementRole.Bundled,
                hasGrants: true,
                "bundled")
            .Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
    }

    [Fact]
    public void Placement_matrix_resolves_platforms_without_a_guest_runtime_by_role()
    {
        var officialGuest = ModulePlacementPolicy.OfficialGuest;
        var officialInProcess = ModulePlacementPolicy.OfficialInProcess;
        var forceGuest = ModulePlacementPolicy.ForceGuest;

        // Official add-ons: grants run guest when available and fall back in-process only as a
        // trusted observation when the platform has no guest runtime.
        var officialAvailable = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: true,
            "official-a",
            guestAvailable: true);
        officialAvailable.Kind.Should().Be(ModulePlacementDecisionKind.Guest);
        officialAvailable.Reason.Should().Be(ModulePlacementReason.OfficialGuestWithGrants);

        var officialUnavailable = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: true,
            "official-a",
            guestAvailable: false);
        officialUnavailable.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        officialUnavailable.Reason.Should().Be(ModulePlacementReason.GuestUnavailableOfficial);

        var officialGrantedUnavailable = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: true,
            "official-a",
            hasValidUnsandboxedGrant: true,
            grantId: "grant-1",
            guestAvailable: false);
        officialGrantedUnavailable.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        officialGrantedUnavailable.Reason.Should().Be(ModulePlacementReason.UnsandboxedGrant);
        officialGrantedUnavailable.GrantId.Should().Be("grant-1");

        var officialNoGrantsUnavailable = ModulePlacementRules.Decide(
            officialGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: false,
            "official-a",
            guestAvailable: false);
        officialNoGrantsUnavailable.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        officialNoGrantsUnavailable.Reason
            .Should().Be(ModulePlacementReason.OfficialGuestWithoutGrants);

        var officialInProcessUnavailable = ModulePlacementRules.Decide(
            officialInProcess,
            ModulePlacementRole.OfficialAddon,
            hasGrants: true,
            "official-a",
            guestAvailable: false);
        officialInProcessUnavailable.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        officialInProcessUnavailable.Reason.Should().Be(ModulePlacementReason.OfficialInProcess);

        // Force-guest never falls back in-process for an official add-on when guest is missing.
        var officialForceGuestUnavailable = ModulePlacementRules.Decide(
            forceGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: true,
            "official-a",
            guestAvailable: false);
        officialForceGuestUnavailable.Kind.Should().Be(ModulePlacementDecisionKind.Refused);
        officialForceGuestUnavailable.RefusalCode
            .Should().Be(ModulePlacementRefusalCodes.GuestUnavailable);
        officialForceGuestUnavailable.Error.Should().Contain("guest runtime is unavailable");
        officialForceGuestUnavailable.Error.Should().Contain("force-guest");
        officialForceGuestUnavailable.Error.Should().Contain("in-process");

        var officialForceGuestNoGrantsUnavailable = ModulePlacementRules.Decide(
            forceGuest,
            ModulePlacementRole.OfficialAddon,
            hasGrants: false,
            "official-a",
            guestAvailable: false);
        officialForceGuestNoGrantsUnavailable.Kind
            .Should().Be(ModulePlacementDecisionKind.Refused);
        officialForceGuestNoGrantsUnavailable.RefusalCode
            .Should().Be(ModulePlacementRefusalCodes.ForceGuestNoGrants);

        foreach (var role in new[]
                 {
                     ModulePlacementRole.PublisherRegistry,
                     ModulePlacementRole.ExternalGuest,
                 })
        {
            var publisherAvailable = ModulePlacementRules.Decide(
                officialGuest,
                role,
                hasGrants: true,
                "third-party",
                guestAvailable: true);
            publisherAvailable.Kind.Should().Be(ModulePlacementDecisionKind.Guest);
            publisherAvailable.Reason.Should().Be(ModulePlacementReason.PublisherGuestWithGrants);

            var publisherUnavailable = ModulePlacementRules.Decide(
                officialGuest,
                role,
                hasGrants: true,
                "third-party",
                guestAvailable: false);
            publisherUnavailable.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
            publisherUnavailable.Reason
                .Should().Be(ModulePlacementReason.PublisherGuestUnavailableInProcess);

            var publisherGrantedUnavailable = ModulePlacementRules.Decide(
                officialInProcess,
                role,
                hasGrants: true,
                "third-party",
                hasValidUnsandboxedGrant: true,
                grantId: "grant-2",
                guestAvailable: false);
            publisherGrantedUnavailable.Kind
                .Should().Be(ModulePlacementDecisionKind.InProcess);
            publisherGrantedUnavailable.Reason
                .Should().Be(ModulePlacementReason.UnsandboxedGrant);
            publisherGrantedUnavailable.GrantId.Should().Be("grant-2");

            var publisherDevelopmentUnavailable = ModulePlacementRules.Decide(
                officialGuest,
                role,
                hasGrants: false,
                "third-party",
                developmentAuthorityFree: true,
                guestAvailable: false);
            publisherDevelopmentUnavailable.Kind
                .Should().Be(ModulePlacementDecisionKind.InProcess);
            publisherDevelopmentUnavailable.Reason
                .Should().Be(ModulePlacementReason.PublisherDevelopmentAdmission);

            var publisherNoGrantsUnavailable = ModulePlacementRules.Decide(
                officialGuest,
                role,
                hasGrants: false,
                "third-party",
                guestAvailable: false);
            publisherNoGrantsUnavailable.Kind
                .Should().Be(ModulePlacementDecisionKind.InProcess);
            publisherNoGrantsUnavailable.Reason
                .Should().Be(ModulePlacementReason.PublisherInProcessWithoutGrants);

            var publisherForceGuestAvailable = ModulePlacementRules.Decide(
                forceGuest,
                role,
                hasGrants: true,
                "third-party",
                hasValidUnsandboxedGrant: true,
                grantId: "grant-2",
                guestAvailable: true);
            publisherForceGuestAvailable.Kind.Should().Be(ModulePlacementDecisionKind.Guest);
            publisherForceGuestAvailable.Reason.Should().Be(ModulePlacementReason.ForceGuestGrants);

            var publisherForceGuestUnavailable = ModulePlacementRules.Decide(
                forceGuest,
                role,
                hasGrants: true,
                "third-party",
                hasValidUnsandboxedGrant: true,
                grantId: "grant-2",
                guestAvailable: false);
            publisherForceGuestUnavailable.Kind
                .Should().Be(ModulePlacementDecisionKind.Refused);
            publisherForceGuestUnavailable.RefusalCode
                .Should().Be(ModulePlacementRefusalCodes.GuestUnavailable);
            publisherForceGuestUnavailable.Error.Should().Contain("guest runtime is unavailable");
            publisherForceGuestUnavailable.Error.Should().Contain("force-guest");
            publisherForceGuestUnavailable.Error.Should().Contain("in-process");

            var publisherForceGuestNoGrantsUnavailable = ModulePlacementRules.Decide(
                forceGuest,
                role,
                hasGrants: false,
                "third-party",
                guestAvailable: false);
            publisherForceGuestNoGrantsUnavailable.Kind
                .Should().Be(ModulePlacementDecisionKind.Refused);
            publisherForceGuestNoGrantsUnavailable.RefusalCode
                .Should().Be(ModulePlacementRefusalCodes.ForceGuestNoGrants);
        }

        // Protected host release and bundled modules stay in-process without any guest runtime.
        ModulePlacementRules.Decide(
                forceGuest,
                ModulePlacementRole.HostRelease,
                hasGrants: true,
                "host-release",
                guestAvailable: false)
            .Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
        ModulePlacementRules.Decide(
                forceGuest,
                ModulePlacementRole.Bundled,
                hasGrants: true,
                "bundled",
                guestAvailable: false)
            .Kind.Should().Be(ModulePlacementDecisionKind.InProcess);

        // The explicit in-process policy disables the guest sandbox for every role, even when
        // packages carry grants or an unsandboxed grant exists.
        var inProcess = ModulePlacementPolicy.InProcess;
        foreach (var role in new[]
                 {
                     ModulePlacementRole.OfficialAddon,
                     ModulePlacementRole.PublisherRegistry,
                     ModulePlacementRole.ExternalGuest,
                 })
        {
            var disabled = ModulePlacementRules.Decide(
                inProcess,
                role,
                hasGrants: true,
                "module",
                hasValidUnsandboxedGrant: true,
                grantId: "grant-1",
                guestAvailable: true);
            disabled.Kind.Should().Be(ModulePlacementDecisionKind.InProcess);
            disabled.Reason.Should().Be(ModulePlacementReason.InProcessPolicy);
            disabled.IsGrantAuthorized.Should().BeFalse();
        }
    }

    private static ModuleUnsandboxedGrantIdentity Identity(string moduleId) =>
        new(
            moduleId,
            "1.0.0",
            new string('a', 64),
            new string('b', 64),
            new string('c', 64),
            "Module.dll",
            "signed",
            "release",
            new string('d', 64),
            "linux-x64",
            "profile:/tmp/rook-profile");
}
