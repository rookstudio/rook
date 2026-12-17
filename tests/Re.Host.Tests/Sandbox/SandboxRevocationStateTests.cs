using System.Globalization;
using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxRevocationStateTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const string Domain = "acme.community";
    private const string Official = "rook.official";
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "rook-sandbox-revocation-tests",
        Guid.NewGuid().ToString("N"));

    public SandboxRevocationStateTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void AcceptAdvancesIdempotentlyAndKeepsDomainsIndependent()
    {
        var root = Path.Combine(_directory, "accept");
        var state = new SandboxRevocationState(root);
        var first = Metadata(Domain, 1, 'a', revoked: ["acme/game"]);

        var accepted = state.Accept(first, Now);
        Assert.True(accepted.Succeeded, accepted.Refusal?.Code);
        Assert.Equal(SandboxRevocationAcceptOutcome.Accepted, accepted.Outcome!.Value);
        var firstWatermark = accepted.Watermark!;
        Assert.Equal(1, firstWatermark.Sequence);
        Assert.Equal(Digest('a'), firstWatermark.Digest);
        Assert.Equal(new[] { "acme/game" }, firstWatermark.Revoked.ToArray());

        var path = SandboxRevocationPaths.StatePath(root, Domain);
        var durable = File.ReadAllBytes(path);
        var existing = state.Accept(first, Now.AddMinutes(1));
        Assert.True(existing.Succeeded, existing.Refusal?.Code);
        Assert.Equal(SandboxRevocationAcceptOutcome.Existing, existing.Outcome!.Value);
        Assert.Equal(1, existing.Watermark!.Sequence);
        Assert.Equal(durable, File.ReadAllBytes(path));

        var second = Metadata(
            Domain,
            2,
            'b',
            issuedAt: Now.AddMinutes(2),
            expiresAt: Now.AddHours(2),
            revoked: ["acme/other", "acme/game"]);
        var advanced = state.Accept(second, Now.AddMinutes(3));
        Assert.True(advanced.Succeeded, advanced.Refusal?.Code);
        Assert.Equal(SandboxRevocationAcceptOutcome.Accepted, advanced.Outcome!.Value);
        var advancedWatermark = advanced.Watermark!;
        Assert.Equal(2, advancedWatermark.Sequence);
        Assert.Equal(Digest('b'), advancedWatermark.Digest);
        Assert.Equal(new[] { "acme/game", "acme/other" }, advancedWatermark.Revoked.ToArray());

        var reloaded = new SandboxRevocationState(root);
        var stored = reloaded.Read(Domain);
        Assert.True(stored.Succeeded, stored.Refusal?.Code);
        var storedWatermark = stored.Watermark!;
        Assert.Equal(2, storedWatermark.Sequence);
        Assert.Equal(Digest('b'), storedWatermark.Digest);
        Assert.Equal(new[] { "acme/game", "acme/other" }, storedWatermark.Revoked.ToArray());

        var official = state.Accept(Metadata(Official, 1, 'c'), Now);
        Assert.True(official.Succeeded, official.Refusal?.Code);
        Assert.Equal(1, official.Watermark!.Sequence);
        Assert.Equal(2, reloaded.Read(Domain).Watermark!.Sequence);
        Assert.Equal(1, reloaded.Read(Official).Watermark!.Sequence);
    }

    [Fact]
    public void RejectsRollbackChangedDigestContradictoryContentAndClockRegression()
    {
        var root = Path.Combine(_directory, "monotonic");
        var state = new SandboxRevocationState(root);
        Assert.True(state.Accept(
            Metadata(Domain, 1, 'a', issuedAt: Now, revoked: ["acme/game"]),
            Now).Succeeded);
        var second = Metadata(
            Domain,
            2,
            'b',
            issuedAt: Now.AddMinutes(1),
            expiresAt: Now.AddHours(2),
            revoked: ["acme/game", "acme/other"]);
        Assert.True(state.Accept(second, Now.AddMinutes(2)).Succeeded);

        var rolledBack = state.Accept(
            Metadata(Domain, 1, 'a', issuedAt: Now, revoked: ["acme/game"]),
            Now.AddMinutes(3));
        AssertDenied(rolledBack, SandboxRefusalCodes.RevocationRolledBack);

        var changedDigest = state.Accept(
            Metadata(
                Domain,
                2,
                'c',
                issuedAt: Now.AddMinutes(1),
                expiresAt: Now.AddHours(2),
                revoked: ["acme/game", "acme/other"]),
            Now.AddMinutes(3));
        AssertDenied(changedDigest, SandboxRefusalCodes.RevocationChanged);

        var contradictory = state.Accept(
            Metadata(
                Domain,
                2,
                'b',
                issuedAt: Now.AddMinutes(1),
                expiresAt: Now.AddHours(2),
                revoked: ["acme/game"]),
            Now.AddMinutes(3));
        AssertDenied(contradictory, SandboxRefusalCodes.RevocationChanged);

        var contradictoryTime = state.Accept(
            Metadata(
                Domain,
                2,
                'b',
                issuedAt: Now.AddMinutes(2),
                expiresAt: Now.AddHours(2),
                revoked: ["acme/game", "acme/other"]),
            Now.AddMinutes(3));
        AssertDenied(contradictoryTime, SandboxRefusalCodes.RevocationChanged);

        var idempotent = state.Accept(second, Now.AddMinutes(4));
        Assert.True(idempotent.Succeeded, idempotent.Refusal?.Code);
        Assert.Equal(SandboxRevocationAcceptOutcome.Existing, idempotent.Outcome!.Value);

        var clockRegression = state.Accept(
            Metadata(
                Domain,
                3,
                'd',
                issuedAt: Now,
                expiresAt: Now.AddHours(3),
                revoked: ["acme/game"]),
            Now.AddMinutes(4));
        AssertDenied(clockRegression, SandboxRefusalCodes.RevocationClock);

        var stored = state.Read(Domain);
        Assert.True(stored.Succeeded, stored.Refusal?.Code);
        var storedWatermark = stored.Watermark!;
        Assert.Equal(2, storedWatermark.Sequence);
        Assert.Equal(Digest('b'), storedWatermark.Digest);
        Assert.Equal(new[] { "acme/game", "acme/other" }, storedWatermark.Revoked.ToArray());
    }

    [Fact]
    public void EnforcesClockSkewExpiryDeploymentDeadlineAndNoOfflineGrace()
    {
        var root = Path.Combine(_directory, "time");
        var state = new SandboxRevocationState(root);
        var expired = Metadata(Domain, 1, 'a', issuedAt: Now, expiresAt: Now.AddSeconds(30));
        AssertDenied(state.Accept(expired, Now.AddSeconds(30)), SandboxRefusalCodes.RevocationExpired);
        Assert.Equal(
            SandboxRefusalCodes.RevocationMissing,
            state.Read(Domain).Refusal!.Code);
        Assert.True(state.Accept(expired, Now.AddSeconds(29)).Succeeded);

        var fresh = state.Check(Domain, "acme/other", Now.AddSeconds(29));
        Assert.True(fresh.Succeeded, fresh.Refusal?.Code);
        AssertDenied(state.Check(Domain, "acme/other", Now.AddSeconds(30)), SandboxRefusalCodes.RevocationExpired);
        AssertDenied(
            state.Check(Domain, "acme/other", Now.AddDays(7)),
            SandboxRefusalCodes.RevocationExpired);

        var officialBoundary = state.Accept(
            Metadata(Official, 1, 'd', issuedAt: Now.AddSeconds(60)),
            Now);
        Assert.True(officialBoundary.Succeeded, officialBoundary.Refusal?.Code);
        var future = state.Accept(
            Metadata(Official, 2, 'e', issuedAt: Now.AddSeconds(61), expiresAt: Now.AddHours(2)),
            Now);
        AssertDenied(future, SandboxRefusalCodes.RevocationClock);
        Assert.Equal(1, state.Read(Official).Watermark!.Sequence);

        var deployDomain = "example.deploy";
        var deploy = state.Accept(
            Metadata(deployDomain, 1, 'f', issuedAt: Now, expiresAt: Now.AddHours(2)),
            Now.AddSeconds(10),
            deploymentDeadline: Now.AddSeconds(30));
        Assert.True(deploy.Succeeded, deploy.Refusal?.Code);
        var deployWatermark = deploy.Watermark!;
        Assert.True(deployWatermark.DeploymentDeadline.HasValue);
        Assert.Equal(Now.AddSeconds(30), deployWatermark.DeploymentDeadline.Value);
        Assert.True(state.Check(deployDomain, null, Now.AddSeconds(29)).Succeeded);
        AssertDenied(
            state.Check(deployDomain, null, Now.AddSeconds(30)),
            SandboxRefusalCodes.RevocationExpired);
        var reloadedDeploy = new SandboxRevocationState(root).Read(deployDomain);
        Assert.True(reloadedDeploy.Succeeded, reloadedDeploy.Refusal?.Code);
        var reloadedDeployWatermark = reloadedDeploy.Watermark!;
        Assert.True(reloadedDeployWatermark.DeploymentDeadline.HasValue);
        Assert.Equal(
            Now.AddSeconds(30),
            reloadedDeployWatermark.DeploymentDeadline.Value);

        AssertDenied(
            state.Accept(
                Metadata(deployDomain, 2, 'b', issuedAt: Now.AddSeconds(10), expiresAt: Now.AddHours(3)),
                Now.AddSeconds(10),
                deploymentDeadline: Now.AddSeconds(10)),
            SandboxRefusalCodes.RevocationExpired);

        AssertDenied(
            state.Check(deployDomain, null, Now.AddSeconds(29), deploymentDeadline: Now.AddSeconds(20)),
            SandboxRefusalCodes.RevocationExpired);

        Assert.True(state.Accept(
            Metadata(Domain, 2, 'b', issuedAt: Now.AddSeconds(20), expiresAt: Now.AddHours(2)),
            Now.AddSeconds(31)).Succeeded);
        var refreshed = state.Check(Domain, "acme/other", Now.AddSeconds(31));
        Assert.True(refreshed.Succeeded, refreshed.Refusal?.Code);
        Assert.Equal(0, refreshed.Watermark!.Revoked.Count);
    }

    [Fact]
    public void CheckFailsClosedForMissingRevokedExpiredClockAndUnknownDomain()
    {
        var root = Path.Combine(_directory, "check");
        var state = new SandboxRevocationState(root, new[] { Domain, Official });
        AssertDenied(
            state.Check(Domain, null, Now),
            SandboxRefusalCodes.RevocationMissing);

        var accepted = state.Accept(
            Metadata(Domain, 1, 'a', revoked: ["acme/game"]),
            Now);
        Assert.True(accepted.Succeeded, accepted.Refusal?.Code);

        var allowed = state.Check(Domain, "acme/other", Now.AddMinutes(1));
        Assert.True(allowed.Succeeded, allowed.Refusal?.Code);
        Assert.Equal(1, allowed.Watermark!.Sequence);
        AssertDenied(
            state.Check(Domain, "acme/game", Now.AddMinutes(1)),
            SandboxRefusalCodes.RevocationRevoked);
        AssertDenied(
            state.Check(Domain, "acme/other", Now.AddHours(1)),
            SandboxRefusalCodes.RevocationExpired);
        AssertDenied(
            state.Check(Domain, "acme/other", Now.AddSeconds(-61)),
            SandboxRefusalCodes.RevocationClock);
        AssertDenied(
            state.Check("other.domain", null, Now),
            SandboxRefusalCodes.RevocationUnknownDomain);
        AssertDenied(
            state.Check("Bad/Domain", null, Now),
            SandboxRefusalCodes.RevocationUnknownDomain);
        AssertDenied(
            state.Check(Domain, "", Now),
            SandboxRefusalCodes.RevocationInvalid);
    }

    [Fact]
    public void MalformedOversizedDuplicateAndInconsistentStateFailsClosed()
    {
        var root = Path.Combine(_directory, "malformed");
        var state = new SandboxRevocationState(root);
        var path = SandboxRevocationPaths.StatePath(root, Domain);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var tooManyRevoked = "[" + string.Join(
            ",",
            Enumerable.Range(0, SandboxRevocationPolicy.MaxRevokedEntries + 1)
                .Select(index => $"\"id-{index}\"")) + "]";
        var cases = new (string Name, string Content)[]
        {
            ("invalid json", "{not json"),
            ("array root", "[]"),
            ("domain mismatch", ValidStateJson(domain: Official)),
            ("duplicate property", ValidStateJson().Replace(
                "\"sequence\":1,",
                "\"sequence\":1,\"sequence\":2,",
                StringComparison.Ordinal)),
            ("unknown property", ValidStateJson()[..^1] + ",\"extra\":1}"),
            ("unsupported schema", ValidStateJson().Replace(
                "\"schemaVersion\":1",
                "\"schemaVersion\":2",
                StringComparison.Ordinal)),
            ("bad digest", ValidStateJson(digest: new string('A', 64))),
            ("short digest", ValidStateJson(digest: "abc")),
            ("zero sequence", ValidStateJson(sequence: 0)),
            ("unordered times", ValidStateJson(expiresAt: Now)),
            ("bad timestamp", ValidStateJson().Replace(
                FormatTimestamp(Now),
                "not-a-date",
                StringComparison.Ordinal)),
            ("duplicate revoked", ValidStateJson(revokedJson: "[\"acme/game\",\"acme/game\"]")),
            ("unsorted revoked", ValidStateJson(revokedJson: "[\"z/id\",\"a/id\"]")),
            ("non-string revoked", ValidStateJson(revokedJson: "[1]")),
            ("too many revoked", ValidStateJson(revokedJson: tooManyRevoked)),
            ("oversized", new string('x', SandboxRevocationPolicy.MaxDocumentBytes + 1)),
        };

        foreach (var (name, content) in cases)
        {
            File.WriteAllText(path, content);
            var read = state.Read(Domain);
            Assert.False(read.Succeeded, name);
            Assert.Equal(SandboxRefusalCodes.RevocationInvalid, read.Refusal!.Code);
            var accept = state.Accept(Metadata(Domain, 2, 'b', expiresAt: Now.AddHours(2)), Now);
            Assert.False(accept.Succeeded, name);
            Assert.Equal(SandboxRefusalCodes.RevocationInvalid, accept.Refusal!.Code);
            Assert.Equal(content, File.ReadAllText(path));
        }

        File.WriteAllText(path, ValidStateJson(sequence: 5, revokedJson: "[\"acme/game\"]"));
        var recovered = state.Read(Domain);
        Assert.True(recovered.Succeeded, recovered.Refusal?.Code);
        Assert.Equal(5, recovered.Watermark!.Sequence);
    }

    [Fact]
    public void RejectsMalformedMetadataWithoutCreatingState()
    {
        var root = Path.Combine(_directory, "metadata");
        var state = new SandboxRevocationState(root);
        AssertDenied(state.Accept(null, Now), SandboxRefusalCodes.RevocationInvalid);
        AssertDenied(
            state.Accept(Metadata("Bad/Domain", 1, 'a'), Now),
            SandboxRefusalCodes.RevocationUnknownDomain);
        AssertDenied(
            state.Accept(Metadata(Domain, 0, 'a'), Now),
            SandboxRefusalCodes.RevocationInvalid);
        AssertDenied(
            state.Accept(
                new SandboxRevocationMetadata(
                    Domain,
                    1,
                    new string('A', 64),
                    Now,
                    Now.AddHours(1),
                    Array.Empty<string>()),
                Now),
            SandboxRefusalCodes.RevocationDigest);
        AssertDenied(
            state.Accept(Metadata(Domain, 1, 'a', expiresAt: Now), Now),
            SandboxRefusalCodes.RevocationInvalid);
        AssertDenied(
            state.Accept(Metadata(Domain, 1, 'a', revoked: ["dup", "dup"]), Now),
            SandboxRefusalCodes.RevocationInvalid);
        AssertDenied(
            state.Accept(
                Metadata(Domain, 1, 'a', revoked: [new string('x', 513)]),
                Now),
            SandboxRefusalCodes.RevocationInvalid);
        var tooMany = Enumerable.Range(0, SandboxRevocationPolicy.MaxRevokedEntries + 1)
            .Select(index => $"id-{index}")
            .ToArray();
        AssertDenied(
            state.Accept(Metadata(Domain, 1, 'a', revoked: tooMany), Now),
            SandboxRefusalCodes.RevocationInvalid);
        Assert.Equal(
            SandboxRefusalCodes.RevocationMissing,
            state.Read(Domain).Refusal!.Code);
        Assert.False(File.Exists(SandboxRevocationPaths.StatePath(root, Domain)));
    }

    [Fact]
    public void ValidatesDomainIdentifiersAndKnownDomainAllowList()
    {
        var root = Path.Combine(_directory, "domains");
        var state = new SandboxRevocationState(root);
        foreach (var domain in new[]
                 {
                     "rook.launcher",
                     "org.example/mod-a",
                     "a-b.c/d",
                     "acme.community",
                 })
        {
            var accepted = state.Accept(Metadata(domain, 1, 'a'), Now);
            Assert.True(accepted.Succeeded, $"{domain}: {accepted.Refusal?.Code}");
        }

        var safePath = SandboxRevocationPaths.StatePath(root, "org.example/mod-a");
        Assert.Equal("org.example!mod-a.json", Path.GetFileName(safePath));
        Assert.StartsWith(Path.Combine(Path.GetFullPath(root), "domains"), safePath);

        foreach (var domain in new[]
                 {
                     string.Empty,
                     "Upper",
                     "1abc",
                     "a..b",
                     "a/-b",
                     "/a",
                     "a/",
                     "a//b",
                     "acme.community!",
                     "a b",
                     new string('a', SandboxRevocationDomain.MaxBytes + 1),
                 })
        {
            AssertDenied(
                state.Accept(Metadata(domain, 1, 'a'), Now),
                SandboxRefusalCodes.RevocationUnknownDomain);
            var lockResult = state.AcquireDomains([domain]);
            Assert.False(lockResult.Succeeded);
            Assert.Equal(SandboxRefusalCodes.RevocationUnknownDomain, lockResult.Refusal!.Code);
        }

        var knownRoot = Path.Combine(_directory, "known");
        var known = new SandboxRevocationState(knownRoot, new[] { Domain, Official });
        Assert.True(known.Accept(Metadata(Domain, 1, 'a'), Now).Succeeded);
        AssertDenied(
            known.Accept(Metadata("other.domain", 1, 'a'), Now),
            SandboxRefusalCodes.RevocationUnknownDomain);
        AssertDenied(
            known.Read("other.domain"),
            SandboxRefusalCodes.RevocationUnknownDomain);
        var deniedLocks = known.AcquireDomains([Domain, "other.domain"]);
        Assert.False(deniedLocks.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationUnknownDomain, deniedLocks.Refusal!.Code);
        var allowedLocks = known.AcquireDomains([Domain]);
        Assert.True(allowedLocks.Succeeded, allowedLocks.Refusal?.Code);
        allowedLocks.Scope!.Dispose();

        Assert.Throws<ArgumentException>(() =>
            new SandboxRevocationState(Path.Combine(_directory, "bad-known"), new[] { "Bad" }));
    }

    [Fact]
    public void CanonicalLockCoordinatorAcquiresAscendingAndReleasesReverse()
    {
        var root = Path.Combine(_directory, "lock-order");
        var acquired = new List<string>();
        var released = new List<string>();
        var coordinator = new SandboxDomainLockCoordinator(
            root,
            TimeSpan.FromMilliseconds(200),
            acquired.Add,
            released.Add);

        var result = coordinator.Acquire(
            new[] { "z.domain", "a.domain", "m.domain", "a.domain" });
        Assert.True(result.Succeeded, result.Refusal?.Code);
        var scope = result.Scope!;
        Assert.Equal(
            new[] { "a.domain", "m.domain", "z.domain" },
            scope.Domains.ToArray());
        Assert.Equal(new[] { "a.domain", "m.domain", "z.domain" }, acquired);
        Assert.True(scope.Contains("m.domain"));
        Assert.False(scope.Contains("missing.domain"));

        scope.Dispose();
        Assert.Equal(new[] { "z.domain", "m.domain", "a.domain" }, released);
        scope.Dispose();
        Assert.Equal(3, released.Count);
        Assert.False(scope.Contains("a.domain"));

        acquired.Clear();
        released.Clear();
        var holder = new SandboxDomainLockCoordinator(root, TimeSpan.FromMilliseconds(500));
        var held = holder.Acquire(["b.domain"]).Scope!;
        var blocked = coordinator.Acquire(["c.domain", "b.domain", "a.domain"]);
        Assert.False(blocked.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationBusy, blocked.Refusal!.Code);
        Assert.Equal(new[] { "a.domain" }, acquired);
        Assert.Equal(new[] { "a.domain" }, released);

        using (var a = coordinator.Acquire(["a.domain"]).Scope)
            Assert.NotNull(a);
        using (var c = coordinator.Acquire(["c.domain"]).Scope)
            Assert.NotNull(c);

        held.Dispose();
        using var afterRelease = coordinator.Acquire(["b.domain"]).Scope;
        Assert.NotNull(afterRelease);
    }

    [Fact]
    public void StateLockScopeSerializesInstancesAndFailsClosedWhenBusy()
    {
        var root = Path.Combine(_directory, "state-lock");
        var timeout = TimeSpan.FromMilliseconds(150);
        var first = new SandboxRevocationState(root, lockTimeout: timeout);
        var second = new SandboxRevocationState(root, lockTimeout: timeout);

        var acquired = first.AcquireDomains(["z.domain", "a.domain", "z.domain"]);
        Assert.True(acquired.Succeeded, acquired.Refusal?.Code);
        var scope = acquired.Scope!;
        Assert.Equal(new[] { "a.domain", "z.domain" }, scope.Domains.ToArray());

        var lockedAccept = first.AcceptLocked(scope, Metadata("a.domain", 1, 'a', revoked: ["acme/game"]), Now);
        Assert.True(lockedAccept.Succeeded, lockedAccept.Refusal?.Code);
        var lockedCheck = first.CheckLocked(scope, "a.domain", "acme/game", Now);
        Assert.False(lockedCheck.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationRevoked, lockedCheck.Refusal!.Code);
        var missingLocked = first.CheckLocked(scope, "z.domain", null, Now);
        Assert.Equal(SandboxRefusalCodes.RevocationMissing, missingLocked.Refusal!.Code);
        var notHeld = first.CheckLocked(scope, Domain, null, Now);
        Assert.Equal(SandboxRefusalCodes.RevocationInvalid, notHeld.Refusal!.Code);
        AssertDenied(
            first.AcceptLocked(scope, Metadata(Domain, 1, 'a'), Now),
            SandboxRefusalCodes.RevocationInvalid);

        var busyAccept = second.Accept(
            Metadata("a.domain", 2, 'b', issuedAt: Now.AddMinutes(1), expiresAt: Now.AddHours(2)),
            Now.AddMinutes(2));
        Assert.False(busyAccept.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationBusy, busyAccept.Refusal!.Code);
        var busyRead = second.Read("a.domain");
        Assert.Equal(SandboxRefusalCodes.RevocationBusy, busyRead.Refusal!.Code);

        scope.Dispose();
        Assert.Equal(SandboxRefusalCodes.RevocationInvalid, first.ReadLocked(scope, "a.domain").Refusal!.Code);
        var unlocked = second.Check("a.domain", "acme/game", Now);
        Assert.Equal(SandboxRefusalCodes.RevocationRevoked, unlocked.Refusal!.Code);

        var hold = first.AcquireDomains(["a.domain"]).Scope!;
        var busy = second.Accept(
            Metadata("a.domain", 2, 'b', issuedAt: Now.AddMinutes(1), expiresAt: Now.AddHours(2)),
            Now.AddMinutes(2));
        Assert.Equal(SandboxRefusalCodes.RevocationBusy, busy.Refusal!.Code);
        hold.Dispose();

        var advanced = second.Accept(
            Metadata("a.domain", 2, 'b', issuedAt: Now.AddMinutes(1), expiresAt: Now.AddHours(2)),
            Now.AddMinutes(2));
        Assert.True(advanced.Succeeded, advanced.Refusal?.Code);
        Assert.Equal(2, first.Read("a.domain").Watermark!.Sequence);
    }

    [Fact]
    public async Task LockScopeIsDisposedBeforeAsyncGuestWork()
    {
        var root = Path.Combine(_directory, "async-scope");
        var state = new SandboxRevocationState(root, lockTimeout: TimeSpan.FromMilliseconds(150));
        using (var scope = state.AcquireDomains([Domain]).Scope!)
            Assert.NotNull(scope);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var guest = Task.Run(async () => await gate.Task);
        using (var other = state.AcquireDomains([Domain]).Scope!)
        {
            Assert.False(other.IsDisposed);
            gate.SetResult();
            await guest;
        }
    }

    [Fact]
    public void WatermarkIsSharedAcrossProfilesAndContainersWithinTheHostRoot()
    {
        var root = Path.Combine(_directory, "shared");
        var profileA = new SandboxRevocationState(root, new[] { Domain }, TimeSpan.FromMilliseconds(150));
        var profileB = new SandboxRevocationState(root, new[] { Domain }, TimeSpan.FromMilliseconds(150));

        Assert.True(profileA.Accept(Metadata(Domain, 1, 'a', revoked: ["acme/game"]), Now).Succeeded);
        var visible = profileB.Read(Domain);
        Assert.True(visible.Succeeded, visible.Refusal?.Code);
        Assert.Equal(1, visible.Watermark!.Sequence);

        var advanced = profileB.Accept(
            Metadata(
                Domain,
                2,
                'b',
                issuedAt: Now.AddSeconds(10),
                expiresAt: Now.AddHours(2),
                revoked: ["acme/game", "acme/other"]),
            Now.AddSeconds(20));
        Assert.True(advanced.Succeeded, advanced.Refusal?.Code);

        AssertDenied(
            profileA.Accept(Metadata(Domain, 1, 'a', revoked: ["acme/game"]), Now.AddSeconds(30)),
            SandboxRefusalCodes.RevocationRolledBack);
        AssertDenied(
            profileA.Accept(
                Metadata(Domain, 2, 'c', issuedAt: Now.AddSeconds(10), expiresAt: Now.AddHours(2)),
                Now.AddSeconds(30)),
            SandboxRefusalCodes.RevocationChanged);
        var existing = profileA.Accept(
            Metadata(
                Domain,
                2,
                'b',
                issuedAt: Now.AddSeconds(10),
                expiresAt: Now.AddHours(2),
                revoked: ["acme/other", "acme/game"]),
            Now.AddSeconds(30));
        Assert.Equal(SandboxRevocationAcceptOutcome.Existing, existing.Outcome!.Value);

        var held = profileA.AcquireDomains([Domain]).Scope!;
        var busy = profileB.AcquireDomains([Domain]);
        Assert.False(busy.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationBusy, busy.Refusal!.Code);
        held.Dispose();

        var otherRoot = Path.Combine(_directory, "isolated");
        var isolated = new SandboxRevocationState(otherRoot, new[] { Domain });
        var isolatedAccept = isolated.Accept(Metadata(Domain, 1, 'a'), Now);
        Assert.True(isolatedAccept.Succeeded, isolatedAccept.Refusal?.Code);
        Assert.Equal(1, isolatedAccept.Watermark!.Sequence);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    private static SandboxRevocationMetadata Metadata(
        string domain = Domain,
        long sequence = 1,
        char digest = 'a',
        DateTimeOffset? issuedAt = null,
        DateTimeOffset? expiresAt = null,
        params string[] revoked) => new(
            domain,
            sequence,
            Digest(digest),
            issuedAt ?? Now,
            expiresAt ?? Now.AddHours(1),
            revoked);

    private static string Digest(char value) => new(value, 64);

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string ValidStateJson(
        string domain = Domain,
        long sequence = 1,
        string? digest = null,
        DateTimeOffset? issuedAt = null,
        DateTimeOffset? expiresAt = null,
        string revokedJson = "[\"acme/game\"]")
    {
        var issued = issuedAt ?? Now;
        var expires = expiresAt ?? Now.AddHours(1);
        return "{"
            + "\"schemaVersion\":1,"
            + $"\"domain\":\"{domain}\","
            + $"\"sequence\":{sequence.ToString(CultureInfo.InvariantCulture)},"
            + $"\"digest\":\"{digest ?? Digest('a')}\","
            + $"\"issuedAt\":\"{FormatTimestamp(issued)}\","
            + $"\"expiresAt\":\"{FormatTimestamp(expires)}\","
            + $"\"revoked\":{revokedJson}"
            + "}";
    }

    private static void AssertDenied(SandboxRevocationAcceptResult result, string code)
    {
        Assert.False(result.Succeeded);
        Assert.Null(result.Watermark);
        Assert.NotNull(result.Refusal);
        Assert.Equal(code, result.Refusal!.Code);
    }

    private static void AssertDenied(SandboxRevocationReadResult result, string code)
    {
        Assert.False(result.Succeeded);
        Assert.Null(result.Watermark);
        Assert.NotNull(result.Refusal);
        Assert.Equal(code, result.Refusal!.Code);
    }

    private static void AssertDenied(SandboxRevocationCheckResult result, string code)
    {
        Assert.False(result.Succeeded);
        Assert.Null(result.Watermark);
        Assert.NotNull(result.Refusal);
        Assert.Equal(code, result.Refusal!.Code);
    }
}
