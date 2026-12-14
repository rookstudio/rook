using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

public sealed class ContentDeploymentPlannerTests
{
    /// <summary>Pins the exact three-way decision table. Every row is one fixture; the letter
    /// triple is both the key and the reason token the operations carry.</summary>
    [Theory]
    [InlineData(0, 0, 1, false, "x/x/A", "link")]
    [InlineData(1, 0, 1, true, "A/x/A", "backup;link")]
    [InlineData(2, 0, 1, false, "B/x/A", "backup;link")]
    [InlineData(0, 1, 1, false, "x/A/A", "link")]
    [InlineData(1, 1, 1, true, "A/A/A", "")]
    [InlineData(2, 1, 1, true, "B/A/A", "backup;link")]
    [InlineData(0, 0, 0, false, "x/x/x", "")]
    [InlineData(1, 0, 0, false, "A/x/x", "")]
    [InlineData(0, 1, 0, false, "x/A/x", "")]
    [InlineData(1, 1, 0, true, "A/A/x", "unlink")]
    [InlineData(2, 1, 0, true, "B/A/x", "backup")]
    [InlineData(0, 2, 1, false, "x/B/A", "link")]
    [InlineData(1, 2, 1, false, "A/B/A", "backup;link")]
    [InlineData(2, 2, 1, true, "B/B/A", "unlink;link")]
    [InlineData(2, 2, 1, false, "B/B/A", "backup;link")]
    [InlineData(2, 2, 0, true, "B/B/x", "unlink")]
    [InlineData(2, 2, 0, false, "B/B/x", "backup")]
    [InlineData(1, 2, 0, false, "A/B/x", "backup")]
    public void DecisionTableIsTheContract(
        int disk,
        int previous,
        int current,
        bool diskMatchesPrevious,
        string reason,
        string kinds)
    {
        var decision = ContentDeploymentPlanner.Decide(
            (DeploymentPresence)disk,
            (DeploymentPresence)previous,
            (DeploymentPresence)current,
            diskMatchesPrevious);

        decision.Reason.Should().Be(reason);
        string.Join(';', decision.Kinds).Should().Be(kinds);
    }

    [Fact]
    public async Task NewFilePlansOneLinkAndApplyProducesACleanState()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("mods/a.bin", source);

        var plan = await engine.PlanAsync("instance", [desired]);

        plan.CanApply.Should().BeTrue();
        plan.Method.Should().Be(ContentDeploymentMethods.Hardlink);
        plan.Operations.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentDeploymentOperationKinds.Link);
        plan.Operations[0].Reason.Should().Be("x/x/A");
        plan.Operations[0].ExpectedSha256.Should().Be(desired.Sha256);

        var result = await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed(plan.PlanHash));

        result.Applied.Should().BeTrue();
        result.Linked.Should().Be(1);
        fixture.ReadTarget("mods/a.bin").Should().Be("alpha");
        fixture.BackupFiles().Should().BeEmpty();

        var state = await engine.InspectAsync("instance");
        state.Files.Should().ContainSingle().Which.State.Should().Be(ContentDeploymentStates.Deployed);
        state.Files[0].Sha256.Should().Be(desired.Sha256);
        state.Revision.Should().Be(result.Revision);
    }

    [Fact]
    public async Task ApplyingTheSameSetTwicePlansNothing()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);
        await engine.ApplyConfirmedAsync("instance", [desired]);

        var second = await engine.ApplyConfirmedAsync("instance", [desired]);
        var plan = await engine.PlanAsync("instance", [desired]);

        second.Linked.Should().Be(0);
        second.BackedUp.Should().Be(0);
        plan.Operations.Should().BeEmpty();
        plan.CanApply.Should().BeTrue();
    }

    [Fact]
    public async Task ForeignFileIsBackedUpBeforeItIsReplaced()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "not ours");
        var source = fixture.WriteSource("a.bin", "ours");
        var desired = fixture.Desired("a.bin", source);

        var plan = await engine.PlanAsync("instance", [desired]);
        plan.Operations.Select(operation => operation.Kind).Should().Equal("backup", "link");
        plan.Operations[0].Reason.Should().Be("B/x/A");

        var result = await engine.ApplyConfirmedAsync("instance", [desired]);

        result.BackedUp.Should().Be(1);
        fixture.ReadTarget("a.bin").Should().Be("ours");
        fixture.BackupFiles().Should().ContainSingle()
            .Which.Should().EndWith(Path.Combine("0"));
        File.ReadAllText(fixture.BackupFiles()[0]).Should().Be("not ours");
    }

    [Fact]
    public async Task EditedTrackedFileIsBackedUpNotDeleted()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "v1");
        var first = fixture.Desired("a.bin", source);
        await engine.ApplyConfirmedAsync("instance", [first]);

        fixture.WriteTarget("a.bin", "user edit");
        var updatedSource = fixture.WriteSource("b.bin", "v2");
        var updated = fixture.Desired("a.bin", updatedSource);

        var plan = await engine.PlanAsync("instance", [updated]);
        plan.Operations.Select(operation => operation.Kind).Should().Equal("backup", "link");
        plan.Operations[0].Reason.Should().Be("B/B/A");

        var result = await engine.ApplyConfirmedAsync("instance", [updated]);
        result.BackedUp.Should().Be(1);
        File.ReadAllText(fixture.BackupFiles()[0]).Should().Be("user edit");
        fixture.ReadTarget("a.bin").Should().Be("v2");
    }

    [Fact]
    public async Task UserEditWithAnUnchangedDesiredSetBacksUpAndRelinks()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);
        await engine.ApplyConfirmedAsync("instance", [desired]);
        fixture.WriteTarget("a.bin", "user edit");

        var plan = await engine.PlanAsync("instance", [desired]);

        plan.Operations.Select(operation => operation.Kind).Should().Equal("backup", "link");
        plan.Operations[0].Reason.Should().Be("B/A/A");
    }

    [Fact]
    public async Task SameSizeEditWithAPreservedTimestampIsBackedUpNotUnlinked()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(defaultMethod: ContentDeploymentMethods.Copy);
        var source = fixture.WriteSource("a.bin", "v1");
        await engine.ApplyConfirmedAsync("instance", [fixture.Desired("a.bin", source)]);
        var before = new FileInfo(fixture.Target("a.bin"));
        var timestamp = before.LastWriteTimeUtc;

        File.WriteAllText(fixture.Target("a.bin"), "v2");
        File.SetLastWriteTimeUtc(fixture.Target("a.bin"), timestamp);

        var plan = await engine.PlanAsync("instance", []);

        plan.Operations.Select(operation => operation.Kind).Should().Equal("backup");
        var result = await engine.ApplyConfirmedAsync("instance", []);
        result.BackedUp.Should().Be(1);
        File.ReadAllText(fixture.BackupFiles().Single()).Should().Be("v2");
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task RemovingTrackedFileUnlinksItButACleanedUpRemovalIsNotPlanned()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);
        await engine.ApplyConfirmedAsync("instance", [desired]);

        var plan = await engine.PlanAsync("instance", []);
        plan.Operations.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentDeploymentOperationKinds.Unlink);
        plan.Operations[0].Reason.Should().Be("A/A/x");

        var result = await engine.ApplyConfirmedAsync("instance", []);
        result.Removed.Should().Be(1);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task RemovingAnEditedFileBacksItUpInsteadOfDeletingIt()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyConfirmedAsync("instance", [fixture.Desired("a.bin", source)]);
        fixture.WriteTarget("a.bin", "user edit");

        var plan = await engine.PlanAsync("instance", []);
        plan.Operations.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentDeploymentOperationKinds.Backup);
        plan.Operations[0].Reason.Should().Be("B/A/x");

        var result = await engine.ApplyConfirmedAsync("instance", []);
        result.BackedUp.Should().Be(1);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        File.ReadAllText(fixture.BackupFiles()[0]).Should().Be("user edit");
    }

    [Fact]
    public async Task UntrackedFileIsLeftAlone()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("saves/world.dat", "user data");

        var plan = await engine.PlanAsync("instance", []);

        plan.Operations.Should().BeEmpty();
        fixture.ReadTarget("saves/world.dat").Should().Be("user data");
    }

    [Fact]
    public async Task IgnoredPrefixIsNeitherTrackedNorRemoved()
    {
        using var fixture = new DeploymentFixture();
        var engine = new ContentDeploymentEngine(
            fixture.State,
            new ContentDeploymentLayout(
                [new ContentRoot("game", fixture.Root)],
                [new ContentFileTarget("game", "saves")]));
        fixture.WriteTarget("saves/world.dat", "user data");
        var source = fixture.WriteSource("a.bin", "alpha");
        var plan = await engine.PlanAsync(
            "instance", [fixture.Desired("saves/a.bin", source)]);

        plan.Operations.Should().BeEmpty();
        plan.Warnings.Should().Contain(warning => warning.Contains("ignored prefix"));
    }

    [Fact]
    public async Task DuplicateTargetIsAConflict()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var first = fixture.WriteSource("a.bin", "one");
        var second = fixture.WriteSource("b.bin", "two");

        var plan = await engine.PlanAsync(
            "instance",
            [fixture.Desired("a.bin", first, "one"), fixture.Desired("a.bin", second, "two")]);

        plan.CanApply.Should().BeFalse();
        var conflict = plan.Conflicts.Should().ContainSingle().Subject;
        conflict.Kind.Should().Be(ContentDeploymentErrorCodes.DuplicateTarget);
        conflict.Blocking.Should().BeTrue();
        conflict.WinnerEntryId.Should().BeNull();
    }

    [Fact]
    public void LayoutDefaultsToStrictConflictPolicy()
    {
        new ContentDeploymentLayout([], []).FileConflictPolicy
            .Should().Be(ContentDeploymentConflictPolicies.Strict);
    }

    [Fact]
    public async Task HighestPriorityWinnerIsKeptAndTheRestAreNonBlocking()
    {
        using var fixture = new DeploymentFixture();
        var engine = PriorityEngine(fixture);
        var low = fixture.Desired("a.bin", fixture.WriteSource("low.bin", "low"), "low");
        var high = fixture.Desired("a.bin", fixture.WriteSource("high.bin", "high"), "high")
            with { Priority = 10 };

        var plan = await engine.PlanAsync("instance", [low, high]);

        plan.CanApply.Should().BeTrue();
        plan.Operations.Should().ContainSingle()
            .Which.EntryId.Should().Be("high");
        var conflict = plan.Conflicts.Should().ContainSingle().Subject;
        conflict.Kind.Should().Be(ContentDeploymentErrorCodes.DuplicateTarget);
        conflict.Blocking.Should().BeFalse();
        conflict.WinnerEntryId.Should().Be("high");
        conflict.EntryIds.Should().Equal("high", "low");
    }

    [Fact]
    public async Task WinnerSelectionIsIndependentOfInputOrder()
    {
        using var fixture = new DeploymentFixture();
        var engine = PriorityEngine(fixture);
        var low = fixture.Desired("a.bin", fixture.WriteSource("low.bin", "low"), "low");
        var high = fixture.Desired("a.bin", fixture.WriteSource("high.bin", "high"), "high")
            with { Priority = 10 };

        var forward = await engine.PlanAsync("instance", [low, high]);
        var reverse = await engine.PlanAsync("instance", [high, low]);

        reverse.PlanHash.Should().Be(forward.PlanHash);
        reverse.Conflicts.Should().ContainSingle()
            .Which.WinnerEntryId.Should().Be("high");
        reverse.Operations.Should().ContainSingle()
            .Which.EntryId.Should().Be("high");
    }

    [Fact]
    public async Task WinnerTieBreakUsesOwnerEntryIdAndSourcePath()
    {
        using var fixture = new DeploymentFixture();
        var engine = PriorityEngine(fixture);
        var ownerZ = fixture.Desired("a.bin", fixture.WriteSource("y-source.bin", "owner-z"), "z")
            with { Owner = "owner" };
        var ownerB = fixture.Desired("a.bin", fixture.WriteSource("b-source.bin", "owner-b"), "b")
            with { Owner = "owner" };
        var ownerC = fixture.Desired("a.bin", fixture.WriteSource("c-source.bin", "owner-c"), "b")
            with { Owner = "a" };
        var ownerA = fixture.Desired("a.bin", fixture.WriteSource("a-source.bin", "owner-a"), "b")
            with { Owner = "a" };

        var plan = await engine.PlanAsync(
            "instance", [ownerZ, ownerB, ownerC, ownerA]);

        plan.CanApply.Should().BeTrue();
        var conflict = plan.Conflicts.Should().ContainSingle().Subject;
        conflict.WinnerEntryId.Should().Be("b");
        plan.Operations.Should().ContainSingle()
            .Which.ExpectedSha256.Should().Be(ownerA.Sha256);
    }

    [Fact]
    public async Task EqualFullConflictKeysAreBlocking()
    {
        using var fixture = new DeploymentFixture();
        var engine = PriorityEngine(fixture);
        var source = fixture.WriteSource("a.bin", "same");
        var first = fixture.Desired("a.bin", source, "same") with { Priority = 3, Owner = "owner" };

        var plan = await engine.PlanAsync("instance", [first, first]);

        plan.CanApply.Should().BeFalse();
        var conflict = plan.Conflicts.Should().ContainSingle().Subject;
        conflict.Kind.Should().Be(ContentDeploymentErrorCodes.DuplicateTarget);
        conflict.Blocking.Should().BeTrue();
        conflict.WinnerEntryId.Should().BeNull();
    }

    [Fact]
    public async Task FileVsFolderStaysBlockingUnderWinnerPolicy()
    {
        using var fixture = new DeploymentFixture();
        var engine = PriorityEngine(fixture);
        var first = fixture.WriteSource("a.bin", "one");
        var second = fixture.WriteSource("b.bin", "two");

        var plan = await engine.PlanAsync(
            "instance",
            [
                fixture.Desired("data", first, "one"),
                fixture.Desired("data/x.bin", second, "two"),
            ]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.FileVsFolder && conflict.Blocking);
    }

    [Fact]
    public async Task CaseCollisionStaysBlockingUnderWinnerPolicy()
    {
        using var fixture = new DeploymentFixture();
        var engine = new ContentDeploymentEngine(
            fixture.State,
            new ContentDeploymentLayout(
                [new ContentRoot("game", fixture.Root)],
                [],
                CaseInsensitive: true)
            {
                FileConflictPolicy = ContentDeploymentConflictPolicies.HighestPriorityWins,
            });
        var first = fixture.WriteSource("a.bin", "one");
        var second = fixture.WriteSource("b.bin", "two");

        var plan = await engine.PlanAsync(
            "instance",
            [
                fixture.Desired("A.bin", first, "one"),
                fixture.Desired("a.bin", second, "two"),
            ]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.CaseCollision && conflict.Blocking);
    }

    [Fact]
    public async Task MissingWinnerSourceStaysBlockingUnderWinnerPolicy()
    {
        using var fixture = new DeploymentFixture();
        var engine = PriorityEngine(fixture);
        var low = fixture.Desired("a.bin", fixture.WriteSource("low.bin", "low"), "low");
        var winnerSource = fixture.WriteSource("high.bin", "high");
        var high = fixture.Desired("a.bin", winnerSource, "high") with { Priority = 10 };
        File.Delete(winnerSource);

        var plan = await engine.PlanAsync("instance", [low, high]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.SourceMissing && conflict.Blocking);
        var apply = () => engine.ApplyConfirmedAsync("instance", [low, high]);
        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.SourceMissing);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    private static ContentDeploymentEngine PriorityEngine(
        DeploymentFixture fixture,
        string policy = ContentDeploymentConflictPolicies.HighestPriorityWins) =>
        new(
            fixture.State,
            new ContentDeploymentLayout([new ContentRoot("game", fixture.Root)], [])
            {
                FileConflictPolicy = policy,
            });

    [Fact]
    public async Task CaseCollisionIsAConflictOnlyWhenTheLayoutIsCaseInsensitive()
    {
        using var fixture = new DeploymentFixture();
        var first = fixture.WriteSource("a.bin", "one");
        var second = fixture.WriteSource("b.bin", "two");
        var desired = new[]
        {
            fixture.Desired("A.bin", first, "one"),
            fixture.Desired("a.bin", second, "two"),
        };

        var sensitive = await fixture.Engine().PlanAsync("instance", desired);
        var insensitive = await fixture.Engine(caseInsensitive: true)
            .PlanAsync("instance", desired);

        sensitive.Conflicts.Should().BeEmpty();
        insensitive.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.CaseCollision);
    }

    [Fact]
    public async Task CaseCollisionOnDiskIsReportedByInspection()
    {
        // NTFS and APFS cannot materialize two names that differ only by case, so the on-disk
        // collision this case proves cannot exist on those hosts.
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return;

        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(caseInsensitive: true);
        fixture.WriteTarget("A.bin", "one");
        fixture.WriteTarget("a.bin", "two");

        var state = await engine.InspectAsync("instance");

        state.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.CaseCollision);
    }

    [Fact]
    public async Task FileVsFolderIsAConflict()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var first = fixture.WriteSource("a.bin", "one");
        var second = fixture.WriteSource("b.bin", "two");

        var plan = await engine.PlanAsync(
            "instance",
            [fixture.Desired("data", first), fixture.Desired("data/x.bin", second, "two")]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.FileVsFolder);
    }

    [Fact]
    public async Task FolderOnDiskWhereAFileIsNeededIsAConflict()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        Directory.CreateDirectory(fixture.Target("data"));
        var source = fixture.WriteSource("a.bin", "one");

        var plan = await engine.PlanAsync("instance", [fixture.Desired("data", source)]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.FileVsFolder);
    }

    [Fact]
    public async Task PathEscapeAndUnknownRootAreConflicts()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "one");

        var plan = await engine.PlanAsync(
            "instance",
            [
                fixture.Desired("../escape.bin", source),
                fixture.Desired("a.bin", source, rootId: "other"),
            ]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().OnlyContain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.PathEscape);
    }

    [Fact]
    public async Task MissingSourceIsAConflictAndApplyTouchesNothing()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "one");
        var desired = fixture.Desired("a.bin", source);
        File.Delete(source);

        var plan = await engine.PlanAsync("instance", [desired]);
        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentDeploymentErrorCodes.SourceMissing);

        var apply = () => engine.ApplyConfirmedAsync("instance", [desired]);
        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.SourceMissing);
        File.Exists(Path.Combine(fixture.State, "lockfile.json")).Should().BeFalse();
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task PlanHashIsStableAndPinsApply()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);

        var first = await engine.PlanAsync("instance", [desired]);
        var second = await engine.PlanAsync("instance", [desired]);

        first.PlanHash.Should().Be(second.PlanHash);
        first.OperationId.Should().Be(second.OperationId);

        var wrong = new string('0', first.PlanHash.Length);
        var refused = () => engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed(wrong));
        (await refused.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.PlanMismatch);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();

        var applied = await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed(first.PlanHash));
        applied.Applied.Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ApplyWithoutApprovedPlanHashRefusesBeforeAnyEffect(string? planHash)
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);
        var request = new ContentDeploymentRequest(
            "instance",
            Confirmed: true,
            Method: ContentDeploymentMethods.Copy,
            ExpectedPlanHash: planHash);

        var apply = () => engine.ApplyAsync("instance", [desired], request);

        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.PlanMismatch);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        Directory.Exists(fixture.State).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyWithoutConsentRefusesBeforeAnyEffect()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);

        var apply = () => engine.ApplyAsync(
            "instance", [desired], new ContentDeploymentRequest("instance"));
        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.ConsentRequired);

        var purge = () => engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance"));
        (await purge.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.ConsentRequired);
        Directory.Exists(fixture.State).Should().BeFalse();
    }

    [Fact]
    public async Task UnsupportedMethodIsRefusedByTheResolver()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");

        var plan = () => engine.PlanAsync(
            "instance", [fixture.Desired("a.bin", source)], "reflink");

        (await plan.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.UnsupportedMethod);
    }

    [Fact]
    public async Task DesiredPathThatDiffersOnlyByCaseFromDiskIsAConflict()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(caseInsensitive: true);
        fixture.WriteTarget("data/x.bin", "game bytes");
        var source = fixture.WriteSource("a.bin", "ours");

        var plan = await engine.PlanAsync(
            "instance", [fixture.Desired("Data/X.bin", source)]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.CaseCollision);
    }

    [Fact]
    public async Task FileWhereAParentFolderIsNeededIsAConflict()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("data", "not a folder");
        var source = fixture.WriteSource("a.bin", "ours");

        var plan = await engine.PlanAsync(
            "instance", [fixture.Desired("data/x.bin", source)]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.FileVsFolder);
        File.ReadAllText(fixture.Target("data")).Should().Be("not a folder");
    }

    [Fact]
    public async Task RemovedSourceDoesNotBlockAnUnchangedDeployment()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(defaultMethod: ContentDeploymentMethods.Copy);
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);
        await engine.ApplyConfirmedAsync("instance", [desired]);
        File.Delete(source);

        var plan = await engine.PlanAsync("instance", [desired]);

        plan.CanApply.Should().BeTrue();
        plan.Operations.Should().BeEmpty();
        var second = await engine.ApplyConfirmedAsync("instance", [desired]);
        second.Applied.Should().BeTrue();
        fixture.ReadTarget("a.bin").Should().Be("alpha");
    }

    [Fact]
    public async Task DeclaredSizeThatDoesNotMatchTheSourceIsAConflict()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source, size: 1);

        var plan = await engine.PlanAsync("instance", [desired]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.HashMismatch);
    }

    [Fact]
    public async Task SymlinkParentIsAPathEscapeConflict()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        Directory.CreateDirectory(fixture.Root);
        var outside = Path.Combine(fixture.Root, "..", "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(fixture.Target("data"));
        Directory.CreateSymbolicLink(fixture.Target("data/link"), outside);
        var source = fixture.WriteSource("a.bin", "ours");

        var plan = await engine.PlanAsync(
            "instance", [fixture.Desired("data/link/a.bin", source)]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.PathEscape);
        File.Exists(Path.Combine(outside, "a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task RelativeSourceIsRefused()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired(
            "a.bin", Path.GetFileName(source), sha256: new string('a', 64), size: 5);

        var plan = await engine.PlanAsync("instance", [desired]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentDeploymentErrorCodes.SourceMissing);
    }
}
