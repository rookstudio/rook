using System.Text.Json;
using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

public sealed class ContentDeploymentEngineTests
{
    private sealed class InlineProgress(Action<ContentApplyProgress> report)
        : IProgress<ContentApplyProgress>
    {
        public void Report(ContentApplyProgress value) => report(value);
    }

    [Fact]
    public async Task VerificationFailureRollsBackEveryExecutedStep()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "foreign");
        var first = fixture.WriteSource("a.bin", "ours");
        var second = fixture.WriteSource("b.bin", "beta");
        var good = fixture.Desired("a.bin", first);
        var bad = new ContentDeploymentFile(
            "second",
            new ContentFileTarget("game", "b.bin"),
            second,
            new string('0', 64),
            new FileInfo(second).Length);

        var apply = () => engine.ApplyAsync(
            "instance", [good, bad], DeploymentFixture.Confirmed());
        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.HashMismatch);

        fixture.ReadTarget("a.bin").Should().Be("foreign");
        File.Exists(fixture.Target("b.bin")).Should().BeFalse();
        File.Exists(Path.Combine(fixture.State, "lockfile.json")).Should().BeFalse();
        File.Exists(Path.Combine(fixture.State, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task CopyDeploymentPreservesTheSourceMode()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var fixture = new DeploymentFixture();
        var source = fixture.WriteSource("tool", "#!/bin/sh\nexit 0\n");
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(source, mode);

        await fixture.Engine(defaultMethod: ContentDeploymentMethods.Copy).ApplyAsync(
            "instance",
            [fixture.Desired("bin/tool", source)],
            DeploymentFixture.Confirmed());

        File.GetUnixFileMode(fixture.Target("bin/tool")).Should().Be(mode);
    }

    [Fact]
    public async Task CancellationDuringApplyRollsBack()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "foreign");
        var first = fixture.WriteSource("a.bin", "ours");
        var second = fixture.WriteSource("b.bin", "beta");
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(value =>
        {
            if (value.Done == 1)
                cancellation.Cancel();
        });

        var apply = () => engine.ApplyAsync(
            "instance",
            [fixture.Desired("a.bin", first), fixture.Desired("b.bin", second)],
            DeploymentFixture.Confirmed(),
            progress,
            cancellation.Token);

        await apply.Should().ThrowAsync<OperationCanceledException>();
        fixture.ReadTarget("a.bin").Should().Be("foreign");
        File.Exists(fixture.Target("b.bin")).Should().BeFalse();
        File.Exists(Path.Combine(fixture.State, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task TornLastJournalLineIsDroppedAndTheRunRollsBack()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "created");
        var state = fixture.State;
        Directory.CreateDirectory(state);
        var line = new ContentJournalLine(
            "header", Version: 1, OperationId: "op-test", PlanHash: new string('a', 64));
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Link,
                "game",
                "a.bin",
                "entry",
                AtomicFile.Sha256File(fixture.Target("a.bin")),
                null));
        var text = string.Join('\n', [
            JsonSerializer.Serialize(line, AtomicFile.JsonOptions),
            JsonSerializer.Serialize(new ContentJournalLine("phase", Phase: "applying"),
                AtomicFile.JsonOptions),
            JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
            JsonSerializer.Serialize(new ContentJournalLine("done", Index: 0),
                AtomicFile.JsonOptions),
            "{\"Type\":\"do",
        ]);
        File.WriteAllText(Path.Combine(state, "deployment.journal.jsonl"), text);

        await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task MalformedJournalInsideTheFileFailsClosed()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "created");
        var state = fixture.State;
        Directory.CreateDirectory(state);
        var header = new ContentJournalLine(
            "header", Version: 1, OperationId: "op-test", PlanHash: new string('a', 64));
        var text = string.Join('\n', [
            JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
            "{ not json",
            JsonSerializer.Serialize(new ContentJournalLine("phase", Phase: "applying"),
                AtomicFile.JsonOptions),
        ]);
        File.WriteAllText(Path.Combine(state, "deployment.journal.jsonl"), text + "\n");

        var purge = () => engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        (await purge.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.JournalInvalid);
        fixture.ReadTarget("a.bin").Should().Be("created");
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeTrue();
    }

    [Fact]
    public async Task ClosedJournalRollsForwardInsteadOfUndoingACommittedRun()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "committed");
        var state = fixture.State;
        Directory.CreateDirectory(state);
        var header = new ContentJournalLine(
            "header", Version: 1, OperationId: "op-test", PlanHash: new string('a', 64));
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Link,
                "game",
                "a.bin",
                "entry",
                AtomicFile.Sha256File(fixture.Target("a.bin")),
                null));
        var text = string.Join('\n', [
            JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
            JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
            JsonSerializer.Serialize(new ContentJournalLine("done", Index: 0),
                AtomicFile.JsonOptions),
            JsonSerializer.Serialize(new ContentJournalLine("close", Complete: true),
                AtomicFile.JsonOptions),
        ]);
        File.WriteAllText(Path.Combine(state, "deployment.journal.jsonl"), text + "\n");

        await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        fixture.ReadTarget("a.bin").Should().Be("committed");
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task RecoveryOnTheNextApplyRemovesAnInterruptedCreation()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "half");
        var state = fixture.State;
        Directory.CreateDirectory(state);
        var header = new ContentJournalLine(
            "header", Version: 1, OperationId: "op-test", PlanHash: new string('a', 64));
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Link,
                "game",
                "a.bin",
                "entry",
                AtomicFile.Sha256File(fixture.Target("a.bin")),
                null));
        File.WriteAllText(
            Path.Combine(state, "deployment.journal.jsonl"),
            string.Join('\n', [
                JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(new ContentJournalLine("done", Index: 0),
                    AtomicFile.JsonOptions),
            ]) + "\n");
        var source = fixture.WriteSource("a.bin", "complete");
        var desired = fixture.Desired("a.bin", source);

        var result = await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed());

        result.Linked.Should().Be(1);
        fixture.ReadTarget("a.bin").Should().Be("complete");
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task ASymlinkInsideARootIsNeverHashedOrFollowed()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var outside = fixture.WriteSource("outside.bin", "outside bytes");
        fixture.WriteTarget("a.bin", "placeholder");
        File.Delete(fixture.Target("a.bin"));
        File.CreateSymbolicLink(fixture.Target("a.bin"), outside);
        var source = fixture.WriteSource("ours.bin", "ours");

        var plan = await engine.PlanAsync("instance", [fixture.Desired("a.bin", source)]);
        plan.Operations.Select(operation => operation.Kind).Should().Equal("backup", "link");
        plan.Operations[0].Reason.Should().Be("B/x/A");

        var result = await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());

        result.BackedUp.Should().Be(1);
        File.ReadAllText(outside).Should().Be("outside bytes");
        new FileInfo(fixture.Target("a.bin")).LinkTarget.Should().BeNull();
        var backup = fixture.BackupFiles().Single(path => path.EndsWith(
            Path.DirectorySeparatorChar + "0", StringComparison.Ordinal));
        new FileInfo(backup).LinkTarget.Should().Be(outside);
    }

    [Fact]
    public async Task PurgeRemovesTheLinkAndNeverItsTarget()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var outside = fixture.WriteSource("outside.bin", "outside bytes");
        Directory.CreateDirectory(fixture.Root);
        File.CreateSymbolicLink(fixture.Target("a.bin"), outside);
        var info = new FileInfo(outside);
        ContentDeploymentStore.Write(
            fixture.State,
            new ContentDeploymentLockfile(
                1,
                "instance",
                ContentDeploymentMethods.Copy,
                [new ContentLockedFile(
                    "entry", "game", "a.bin", AtomicFile.Sha256File(outside),
                    info.Length, info.LastWriteTimeUtc, "content")],
                []));

        var result = await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        (result.Removed + result.BackedUp).Should().Be(1);
        File.Exists(outside).Should().BeTrue();
        File.ReadAllText(outside).Should().Be("outside bytes");
        ContentDeploymentExecutor.PathExists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task TwoEnginesOnOneStateDirectoryRefuseWithBusy()
    {
        using var fixture = new DeploymentFixture();
        Directory.CreateDirectory(fixture.State);
        var lockPath = Path.Combine(fixture.State, "deployment.lock");
        using var held = new FileStream(
            lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var engine = fixture.Engine(new ContentDeploymentLimits
        {
            LockTimeout = TimeSpan.FromMilliseconds(200),
        });
        var source = fixture.WriteSource("a.bin", "alpha");

        var apply = () => engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());

        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.Busy);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task MalformedLockfileFailsClosedAndIsNotOverwritten()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        Directory.CreateDirectory(fixture.State);
        var path = Path.Combine(fixture.State, "lockfile.json");
        File.WriteAllText(path, "{ this is not a lockfile");

        var inspect = () => engine.InspectAsync("instance");
        (await inspect.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.LockfileInvalid);

        var source = fixture.WriteSource("a.bin", "alpha");
        var apply = () => engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.LockfileInvalid);
        File.ReadAllText(path).Should().Be("{ this is not a lockfile");
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task RevisionIsStableForAnUnchangedSetAndChangesWithContent()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var first = fixture.WriteSource("a.bin", "v1");
        var desired = fixture.Desired("a.bin", first);

        var one = await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed());
        var two = await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed());
        var updated = fixture.WriteSource("b.bin", "v2");
        var three = await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", updated)], DeploymentFixture.Confirmed());

        two.Revision.Should().Be(one.Revision);
        File.SetLastWriteTimeUtc(fixture.Target("a.bin"), new DateTime(
            2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var touched = await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed());
        touched.Revision.Should().Be(one.Revision);
        three.Revision.Should().NotBe(one.Revision);
        one.Revision.Should().HaveLength(64);
    }

    [Fact]
    public async Task ShallowInspectionReusesTheRecordedProofOverTheReadBudget()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(
            new ContentDeploymentLimits { MaxHashedFileBytes = 1, MaxHashedBytes = 1 },
            defaultMethod: ContentDeploymentMethods.Copy);
        var source = fixture.WriteSource("a.bin", "0123456789");
        var desired = fixture.Desired("a.bin", source);
        await engine.ApplyAsync("instance", [desired], DeploymentFixture.Confirmed());

        var state = await engine.InspectAsync("instance");
        state.Files.Should().ContainSingle()
            .Which.State.Should().Be(ContentDeploymentStates.Deployed);
        state.Files.Single().Sha256.Should().Be(AtomicFile.Sha256File(source));

        var shallow = await engine.PlanAsync("instance", [desired]);
        shallow.Operations.Should().BeEmpty();

        var plan = await engine.PlanAsync("instance", [desired]);
        plan.Operations.Should().BeEmpty(
            "planning hashes the recorded target even when inspection's budget skipped it");

        var applied = await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed());
        applied.BackedUp.Should().Be(0);
        File.Exists(fixture.Target("a.bin")).Should().BeTrue();
    }

    [Fact]
    public async Task ShallowInspectionDoesNotReuseAProofAfterTheTargetTimestampChanges()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(
            new ContentDeploymentLimits { MaxHashedFileBytes = 1, MaxHashedBytes = 1 },
            defaultMethod: ContentDeploymentMethods.Copy);
        var source = fixture.WriteSource("a.bin", "0123456789");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());

        (await engine.InspectAsync("instance")).Files.Single().State
            .Should().Be(ContentDeploymentStates.Deployed);

        File.SetLastWriteTimeUtc(
            fixture.Target("a.bin"),
            new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var changed = await engine.InspectAsync("instance");

        changed.Files.Single().State.Should().Be(ContentDeploymentStates.Unhashed);
        changed.Files.Single().Sha256.Should().BeNull(
            "a stale size/timestamp proof cannot stand in for the new bytes");
    }

    [Fact]
    public async Task DeepInspectionRehashesAFileOverTheBudget()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(
            new ContentDeploymentLimits { MaxHashedFileBytes = 1, MaxHashedBytes = 1 },
            defaultMethod: ContentDeploymentMethods.Copy);
        var source = fixture.WriteSource("a.bin", "0123456789");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());

        var shallow = await engine.InspectAsync("instance");
        var deep = await engine.InspectAsync("instance", deep: true);

        shallow.Files.Single().State.Should().Be(ContentDeploymentStates.Deployed);
        shallow.Files.Single().Sha256.Should().Be(AtomicFile.Sha256File(source));
        deep.Files.Single().State.Should().Be(ContentDeploymentStates.Deployed);
        deep.Files.Single().Sha256.Should().Be(AtomicFile.Sha256File(source));
    }

    [Fact]
    public async Task PurgeRestoresTheBackupOfAnEditedFile()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var first = fixture.WriteSource("a.bin", "v1");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", first)], DeploymentFixture.Confirmed());
        fixture.WriteTarget("a.bin", "user edit");
        var second = fixture.WriteSource("b.bin", "v2");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", second)], DeploymentFixture.Confirmed());

        var purge = await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        purge.Removed.Should().Be(1);
        fixture.ReadTarget("a.bin").Should().Be("user edit");
        File.Exists(Path.Combine(fixture.State, "lockfile.json")).Should().BeFalse();
    }

    [Fact]
    public async Task PurgeLeavesTheTreeAsItFoundIt()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());

        var purge = await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        purge.Removed.Should().Be(1);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        fixture.BackupFiles().Should().BeEmpty();
        File.Exists(Path.Combine(fixture.State, "lockfile.json")).Should().BeFalse();
    }

    [Fact]
    public async Task ForcedPurgeNeverTouchesAnUntrackedFile()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        fixture.WriteTarget("extra.bin", "user file");
        fixture.WriteTarget("saves/world.dat", "user data");

        var purge = await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true, Force: true));

        purge.Removed.Should().Be(1);
        fixture.ReadTarget("extra.bin").Should().Be("user file");
        fixture.ReadTarget("saves/world.dat").Should().Be("user data");
        fixture.BackupFiles().Should().BeEmpty();
        Directory
            .GetFiles(Path.Combine(fixture.State, "backups"), "manifest.json",
                SearchOption.AllDirectories)
            .Should().BeEmpty();
        File.Exists(Path.Combine(fixture.State, "lockfile.json")).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedOwnedFileIsBackedUpNotDeletedInPlace(bool force)
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "v1");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        fixture.WriteTarget("a.bin", "user edit");

        var purge = await engine.PurgeAsync(
            "instance",
            new ContentDeploymentPurgeRequest("instance", Confirmed: true, Force: force));

        purge.BackedUp.Should().BeGreaterThanOrEqualTo(1);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        fixture.BackupFiles().Should().Contain(path => File.ReadAllText(path) == "user edit");
    }

    [Fact]
    public async Task ExistingBackupSlotRefusesTheOperation()
    {
        using var fixture = new DeploymentFixture();
        Directory.CreateDirectory(fixture.State);
        fixture.WriteTarget("a.bin", "foreign");
        var roots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["game"] = fixture.Root,
        };
        const string operationId = "op-test";
        var backupFull = ContentDeploymentStore.BackupFull(
            fixture.State, ContentDeploymentStore.BackupRelative(operationId, 0));
        Directory.CreateDirectory(Path.GetDirectoryName(backupFull)!);
        File.WriteAllText(backupFull, "occupied");
        var journal = ContentDeploymentJournal.Create(
            fixture.State, operationId, new string('a', 64), 1);
        var executor = new ContentDeploymentExecutor(
            roots, fixture.State, journal, operationId,
            ContentDeploymentMethods.Copy, true, []);

        var execute = () => executor.ExecuteAsync(
            [
                new ContentOperation(
                    ContentDeploymentOperationKinds.Backup,
                    new ContentFileTarget("game", "a.bin"),
                    "entry",
                    "A/x/A"),
            ],
            null);

        (await execute.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.BackupExists);
        fixture.ReadTarget("a.bin").Should().Be("foreign");
        File.ReadAllText(backupFull).Should().Be("occupied");
    }

    [Fact]
    public async Task ExplicitHardlinkSharesTheSourceBytes()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);
        var plan = await engine.PlanAsync(
            "instance", [desired], ContentDeploymentMethods.Hardlink);

        await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed(plan.PlanHash));

        fixture.ReadTarget("a.bin").Should().Be("alpha");
        File.GetLastWriteTimeUtc(fixture.Target("a.bin"))
            .Should().Be(File.GetLastWriteTimeUtc(source));
    }

    [Fact]
    public async Task ExplicitSymlinkCreatesALinkOrSaysThePlatformRefused()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);
        var plan = await engine.PlanAsync(
            "instance", [desired], ContentDeploymentMethods.Symlink);
        plan.Method.Should().Be(ContentDeploymentMethods.Symlink);

        try
        {
            await engine.ApplyAsync(
                "instance",
                [desired],
                new ContentDeploymentRequest(
                    "instance",
                    Confirmed: true,
                    Method: ContentDeploymentMethods.Symlink,
                    ExpectedPlanHash: plan.PlanHash));
            new FileInfo(fixture.Target("a.bin")).LinkTarget.Should().NotBeNull();
        }
        catch (ContentCapabilityException exception)
        {
            // A platform without symlink privilege must refuse; a silent copy is the one outcome
            // this contract forbids.
            exception.Code.Should().Be(ContentDeploymentErrorCodes.UnsupportedMethod);
            File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        }
    }

    [Fact]
    public async Task GeneratedFilesAreWrittenAsOwnedCopies()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("generated.json", "{\"a\":1}");
        var desired = fixture.Desired("config.json", source, origin: "generated");

        var plan = await engine.PlanAsync("instance", [desired]);
        plan.Operations.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentDeploymentOperationKinds.Write);

        await engine.ApplyAsync("instance", [desired], DeploymentFixture.Confirmed(plan.PlanHash));
        fixture.ReadTarget("config.json").Should().Be("{\"a\":1}");
        new FileInfo(fixture.Target("config.json")).LinkTarget.Should().BeNull();
    }

    [Fact]
    public async Task RecoveryNeverDeletesAFileThatChangedAfterTheCrash()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "ours");
        var createdDigest = AtomicFile.Sha256File(fixture.Target("a.bin"));
        fixture.WriteTarget("a.bin", "user file");
        var state = fixture.State;
        Directory.CreateDirectory(state);
        var header = new ContentJournalLine(
            "header", Version: 1, OperationId: "op-test", PlanHash: new string('a', 64));
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Link,
                "game",
                "a.bin",
                "entry",
                createdDigest,
                null));
        File.WriteAllText(
            Path.Combine(state, "deployment.journal.jsonl"),
            string.Join('\n', [
                JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(new ContentJournalLine("done", Index: 0),
                    AtomicFile.JsonOptions),
            ]) + "\n");

        var purge = () => engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        (await purge.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.JournalInvalid);
        fixture.ReadTarget("a.bin").Should().Be("user file");
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeTrue();
    }

    [Fact]
    public async Task InspectionReportsMissingAndUntracked()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        File.Delete(fixture.Target("a.bin"));
        fixture.WriteTarget("extra.bin", "user file");

        var state = await engine.InspectAsync("instance");

        state.Files.Should().Contain(file =>
            file.Target.RelativePath == "a.bin"
            && file.State == ContentDeploymentStates.Missing);
        state.Files.Should().Contain(file =>
            file.Target.RelativePath == "extra.bin"
            && file.State == ContentDeploymentStates.Untracked);
    }

    [Fact]
    public async Task RecordedFileIsUnlinkedByPurgeAfterDeepProofDespiteTheInspectionBudget()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(
            new ContentDeploymentLimits { MaxHashedFileBytes = 1, MaxHashedBytes = 1 },
            defaultMethod: ContentDeploymentMethods.Copy);
        var source = fixture.WriteSource("a.bin", "0123456789");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());

        var purge = await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        purge.BackedUp.Should().Be(0);
        purge.Removed.Should().Be(1);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task PreviouslyOwnedPathThatIsNowIgnoredIsLeftAlone()
    {
        using var fixture = new DeploymentFixture();
        var source = fixture.WriteSource("a.bin", "alpha");
        await fixture.Engine().ApplyAsync(
            "instance", [fixture.Desired("mods/a.bin", source)], DeploymentFixture.Confirmed());
        var engine = new ContentDeploymentEngine(
            fixture.State,
            new ContentDeploymentLayout(
                [new ContentRoot("game", fixture.Root)],
                [new ContentFileTarget("game", "mods")]));

        var plan = await engine.PlanAsync("instance", []);
        var result = await engine.ApplyAsync("instance", [], DeploymentFixture.Confirmed());

        plan.Operations.Should().BeEmpty();
        result.Removed.Should().Be(0);
        fixture.ReadTarget("mods/a.bin").Should().Be("alpha");
    }

    [Fact]
    public async Task AnEffectWithoutADoneMarkerIsStillRolledBack()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "moved");
        var state = fixture.State;
        Directory.CreateDirectory(state);
        var undoFull = ContentDeploymentStore.BackupFull(
            state, ContentDeploymentStore.BackupRelative("op-test", 0));
        Directory.CreateDirectory(Path.GetDirectoryName(undoFull)!);
        File.Move(fixture.Target("a.bin"), undoFull);
        var header = new ContentJournalLine(
            "header", Version: 1, OperationId: "op-test", PlanHash: new string('a', 64));
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Unlink,
                "game",
                "a.bin",
                "entry",
                AtomicFile.Sha256File(undoFull),
                ContentDeploymentStore.BackupRelative("op-test", 0)));
        File.WriteAllText(
            Path.Combine(state, "deployment.journal.jsonl"),
            string.Join('\n', [
                JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
            ]) + "\n");

        await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        fixture.ReadTarget("a.bin").Should().Be("moved");
        File.Exists(undoFull).Should().BeFalse();
    }

    [Fact]
    public async Task AJournalWhoseRecordWasAlreadyWrittenRollsForward()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "v1");
        var desired = fixture.Desired("a.bin", source);
        await engine.ApplyAsync("instance", [desired], DeploymentFixture.Confirmed());
        var state = fixture.State;
        var lockfile = ContentDeploymentStore.Read(state, "instance");
        var revision = ContentDeploymentStore.Revision(lockfile.Files);
        // The record must name the attempt that wrote it; revision equality alone is also true
        // for a retry that replaces a missing file with the same bytes.
        ContentDeploymentStore.Write(state, lockfile with { OperationId = "op-test" });
        var movedFull = Path.Combine(state, "backups", "op-test", "undo-0");
        Directory.CreateDirectory(Path.GetDirectoryName(movedFull)!);
        File.Move(fixture.Target("a.bin"), movedFull);
        var header = new ContentJournalLine(
            "header",
            Version: 1,
            OperationId: "op-test",
            PlanHash: new string('a', 64),
            Revision: revision);
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Unlink,
                "game",
                "a.bin",
                desired.EntryId,
                desired.Sha256,
                "backups/op-test/undo-0"));
        File.WriteAllText(
            Path.Combine(state, "deployment.journal.jsonl"),
            string.Join('\n', [
                JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
            ]) + "\n");

        var result = await engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed());

        result.Linked.Should().Be(1);
        fixture.ReadTarget("a.bin").Should().Be("v1");
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task AJournalForAnotherAttemptWithTheSameRevisionRollsBack()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "v1");
        var desired = fixture.Desired("a.bin", source);
        await engine.ApplyAsync("instance", [desired], DeploymentFixture.Confirmed());
        var state = fixture.State;
        var lockfile = ContentDeploymentStore.Read(state, "instance");
        ContentDeploymentStore.Write(state, lockfile with { OperationId = "old-attempt" });
        var revision = ContentDeploymentStore.Revision(lockfile.Files);
        var movedFull = Path.Combine(state, "backups", "op-test", "undo-0");
        Directory.CreateDirectory(Path.GetDirectoryName(movedFull)!);
        File.Move(fixture.Target("a.bin"), movedFull);
        var header = new ContentJournalLine(
            "header",
            Version: 1,
            OperationId: "op-test",
            PlanHash: new string('a', 64),
            Revision: revision);
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Unlink,
                "game",
                "a.bin",
                desired.EntryId,
                desired.Sha256,
                "backups/op-test/undo-0"));
        File.WriteAllText(
            Path.Combine(state, "deployment.journal.jsonl"),
            string.Join('\n', [
                JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
            ]) + "\n");

        var recovery = await engine.RecoverAsync("instance");

        recovery.Outcome.Should().Be(ContentDeploymentRecoveryOutcomes.RolledBack);
        fixture.ReadTarget("a.bin").Should().Be("v1");
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeFalse();
        File.Exists(movedFull).Should().BeFalse();
    }

    [Fact]
    public async Task PurgeEffectsBeforeTheRecordDeleteRollBack()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "v1");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        var state = fixture.State;
        var lockfile = ContentDeploymentStore.Read(state, "instance");
        var undo = Path.Combine(state, "backups", "purge-op", "undo-0");
        Directory.CreateDirectory(Path.GetDirectoryName(undo)!);
        File.Move(fixture.Target("a.bin"), undo);
        WritePurgeJournal(state, "purge-op");

        var recovery = await engine.RecoverAsync("instance");

        recovery.Outcome.Should().Be(ContentDeploymentRecoveryOutcomes.RolledBack);
        fixture.ReadTarget("a.bin").Should().Be("v1");
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task PurgeAfterTheRecordDeleteCommitsAndDropsScratch()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "v1");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        var state = fixture.State;
        var lockfile = ContentDeploymentStore.Read(state, "instance");
        var undo = Path.Combine(state, "backups", "purge-op", "undo-0");
        Directory.CreateDirectory(Path.GetDirectoryName(undo)!);
        File.Move(fixture.Target("a.bin"), undo);
        WritePurgeJournal(state, "purge-op");
        ContentDeploymentStore.Write(state, lockfile, delete: true);

        var recovery = await engine.RecoverAsync("instance");

        recovery.Outcome.Should().Be(ContentDeploymentRecoveryOutcomes.Committed);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        File.Exists(undo).Should().BeFalse();
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeFalse();
    }

    private static void WritePurgeJournal(string state, string operationId)
    {
        var header = new ContentJournalLine(
            "header",
            Version: 1,
            OperationId: operationId,
            PlanHash: new string('b', 64),
            Revision: ContentDeploymentStore.Revision(Array.Empty<ContentLockedFile>()));
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Unlink,
                "game",
                "a.bin",
                "entry",
                null,
                $"backups/{operationId}/undo-0"));
        var done = new ContentJournalLine("done", Index: 0);
        File.WriteAllText(
            Path.Combine(state, "deployment.journal.jsonl"),
            string.Join('\n', [
                JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(done, AtomicFile.JsonOptions),
            ]) + "\n");
    }

    [Fact]
    public async Task PurgePrunesEmptyFoldersCreatedByApply()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("deep/nested/a.bin", source)],
            DeploymentFixture.Confirmed());
        Directory.Exists(Path.Combine(fixture.Root, "deep", "nested")).Should().BeTrue();

        await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        Directory.Exists(Path.Combine(fixture.Root, "deep")).Should().BeFalse();
    }

    [Fact]
    public async Task PurgeOfAnExactPathIsNotACaseCollision()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(caseInsensitive: true);
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)],
            DeploymentFixture.Confirmed());

        await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task ASymbolicLinkSourceIsRefused()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var real = fixture.WriteSource("real.bin", "bytes");
        var link = Path.Combine(fixture.Cache, "link.bin");
        File.CreateSymbolicLink(link, real);
        var desired = fixture.Desired("a.bin", link);

        var apply = () => engine.ApplyAsync(
            "instance", [desired], DeploymentFixture.Confirmed());

        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.SourceMissing);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task RedeclaringTheSamePathWithANewEntryIdIsNotACaseCollision()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(caseInsensitive: true);
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyAsync(
            "instance",
            [fixture.Desired("A.bin", source, "one")],
            DeploymentFixture.Confirmed());

        var plan = await engine.PlanAsync(
            "instance",
            [fixture.Desired("A.bin", source, "two")]);

        plan.Conflicts.Should().BeEmpty();
        plan.Operations.Should().BeEmpty();
    }

    [Fact]
    public async Task InspectionReportsIgnoredAndGameOwnedRecordsInsteadOfMissing()
    {
        using var fixture = new DeploymentFixture();
        var source = fixture.WriteSource("a.bin", "alpha");
        await fixture.Engine().ApplyAsync(
            "instance", [fixture.Desired("mods/a.bin", source)], DeploymentFixture.Confirmed());
        var ignoredEngine = new ContentDeploymentEngine(
            fixture.State,
            new ContentDeploymentLayout(
                [new ContentRoot("game", fixture.Root)],
                [new ContentFileTarget("game", "mods")]));
        var ignored = await ignoredEngine.InspectAsync("instance");
        ignored.Files.Should().ContainSingle()
            .Which.State.Should().Be(ContentDeploymentStates.Ignored);

        var lockfile = ContentDeploymentStore.Read(fixture.State, "instance");
        ContentDeploymentStore.Write(
            fixture.State,
            lockfile with
            {
                Files = lockfile.Files
                    .Select(file => file with { Origin = "game" })
                    .ToArray(),
            });
        var game = await ignoredEngine.InspectAsync("instance");
        game.Files.Should().ContainSingle()
            .Which.State.Should().Be(ContentDeploymentStates.GameFile);
    }

    [Fact]
    public async Task PurgeDoesNotRestoreThroughASymbolicLinkParent()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var outside = Path.Combine(fixture.Cache, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(fixture.Root);
        File.CreateSymbolicLink(Path.Combine(fixture.Root, "linked"), outside);
        var backupFull = Path.Combine(fixture.State, "backups", "old", "0");
        Directory.CreateDirectory(Path.GetDirectoryName(backupFull)!);
        File.WriteAllText(backupFull, "preserved");
        ContentDeploymentStore.Write(
            fixture.State,
            new ContentDeploymentLockfile(
                1,
                "instance",
                ContentDeploymentMethods.Copy,
                [],
                [new ContentLockedBackup(
                    "game",
                    "linked/restored.bin",
                    "backups/old/0",
                    DateTimeOffset.UtcNow)]));

        var result = await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        File.Exists(Path.Combine(outside, "restored.bin")).Should().BeFalse();
        result.Warnings.Should().Contain(warning =>
            warning.Contains("linked", StringComparison.Ordinal));
        File.Exists(backupFull).Should().BeTrue();
    }

    [Fact]
    public async Task UnverifiedRefusalNamesTheCountTheCapAndTheFirstPath()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine(
            new ContentDeploymentLimits { MaxHashedFiles = 1 },
            defaultMethod: ContentDeploymentMethods.Copy);
        var first = fixture.WriteSource("a.bin", "alpha");
        var second = fixture.WriteSource("b.bin", "beta");
        var desired = new[]
        {
            fixture.Desired("a.bin", first, "one"),
            fixture.Desired("b.bin", second, "two"),
        };
        await engine.ApplyAsync("instance", desired, DeploymentFixture.Confirmed());

        var plan = await engine.PlanAsync("instance", desired);

        plan.CanApply.Should().BeFalse();
        var conflict = plan.Conflicts.Should().ContainSingle().Subject;
        conflict.Kind.Should().Be(ContentDeploymentErrorCodes.Unverified);
        conflict.Message.Should().Contain("1 recorded file");
        conflict.Message.Should().Contain("hash cap of 1");
        conflict.Message.Should().Contain("'b.bin'");
    }

    [Fact]
    public async Task InstanceMismatchRefusesBeforeAnyEffect()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        var desired = fixture.Desired("a.bin", source);
        var request = new ContentDeploymentRequest(
            "other", Confirmed: true, Method: ContentDeploymentMethods.Auto);

        var apply = () => engine.ApplyAsync("instance", [desired], request);

        (await apply.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.PlanMismatch);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
    }

    [Fact]
    public async Task DanglingTargetLinkIsBackedUpAndNeverWrittenThrough()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        Directory.CreateDirectory(fixture.Root);
        var missing = Path.Combine(fixture.Cache, "missing.bin");
        Directory.CreateDirectory(fixture.Cache);
        File.CreateSymbolicLink(fixture.Target("a.bin"), missing);
        var source = fixture.WriteSource("ours.bin", "ours");

        var plan = await engine.PlanAsync(
            "instance", [fixture.Desired("a.bin", source)]);

        plan.Operations.Select(operation => operation.Kind).Should().Equal("backup", "link");
        var result = await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());

        result.BackedUp.Should().Be(1);
        File.Exists(missing).Should().BeFalse();
        new FileInfo(fixture.Target("a.bin")).LinkTarget.Should().BeNull();
        fixture.ReadTarget("a.bin").Should().Be("ours");
    }

    [Fact]
    public async Task ForgetRemovesTheOwnershipRecordAndBackupsAfterRecovery()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "foreign");
        var source = fixture.WriteSource("a.bin", "ours");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        Directory.Exists(Path.Combine(fixture.State, "backups")).Should().BeTrue();

        var forgot = await engine.ForgetAsync("instance");

        forgot.Should().BeTrue();
        File.Exists(Path.Combine(fixture.State, "lockfile.json")).Should().BeFalse();
        File.Exists(Path.Combine(fixture.State, "deployment.journal.jsonl")).Should().BeFalse();
        Directory.Exists(Path.Combine(fixture.State, "backups")).Should().BeFalse();
        File.Exists(fixture.Target("a.bin")).Should().BeTrue();
    }

    [Fact]
    public async Task RecoveryEntryRollsBackAnInterruptedCreationWithoutApplyingDesiredFiles()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "half");
        var state = fixture.State;
        Directory.CreateDirectory(state);
        var header = new ContentJournalLine(
            "header", Version: 1, OperationId: "op-test", PlanHash: new string('a', 64));
        var entry = new ContentJournalLine(
            "entry",
            Index: 0,
            Operation: new ContentJournalOperation(
                ContentDeploymentOperationKinds.Link,
                "game",
                "a.bin",
                "entry",
                AtomicFile.Sha256File(fixture.Target("a.bin")),
                null));
        File.WriteAllText(
            Path.Combine(state, "deployment.journal.jsonl"),
            string.Join('\n', [
                JsonSerializer.Serialize(header, AtomicFile.JsonOptions),
                JsonSerializer.Serialize(entry, AtomicFile.JsonOptions),
            ]) + "\n");

        var recovery = await engine.RecoverAsync("instance");

        recovery.Recovered.Should().BeTrue();
        recovery.Outcome.Should().Be(ContentDeploymentRecoveryOutcomes.RolledBack);
        recovery.OperationId.Should().Be("op-test");
        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        File.Exists(Path.Combine(state, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task RecoveryEntryWithoutAJournalIsANoop()
    {
        using var fixture = new DeploymentFixture();
        var recovery = await fixture.Engine().RecoverAsync("instance");

        recovery.Recovered.Should().BeFalse();
        recovery.Outcome.Should().Be(ContentDeploymentRecoveryOutcomes.None);
        File.Exists(Path.Combine(fixture.State, "lockfile.json")).Should().BeFalse();
        File.Exists(Path.Combine(fixture.State, "deployment.journal.jsonl")).Should().BeFalse();
    }

    [Fact]
    public async Task ShallowInspectionReusesTheMetadataProofAndDeepInspectionHashes()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        var target = fixture.Target("a.bin");
        var modified = File.GetLastWriteTimeUtc(target);
        File.WriteAllText(target, "bravo");
        File.SetLastWriteTimeUtc(target, modified);

        var shallow = await engine.InspectAsync("instance");
        shallow.Files.Single(file => file.Target.RelativePath == "a.bin")
            .State.Should().Be(ContentDeploymentStates.Deployed,
                "size and mtime match the ownership record, so the fast path may reuse its digest");

        var deep = await engine.InspectAsync("instance", deep: true);
        deep.Files.Single(file => file.Target.RelativePath == "a.bin")
            .State.Should().Be(ContentDeploymentStates.Modified,
                "a deep inspection re-hashes the bytes and exposes the same-size edit");
    }

    [Fact]
    public async Task IngestAdoptsAnEditedTargetAndTheNextPlanPreservesIt()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "ours");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        fixture.WriteTarget("a.bin", "user edit");

        var ingest = await engine.IngestAsync(
            "instance",
            new ContentDeploymentIngestRequest(
                "instance",
                Confirmed: true,
                [new ContentDeploymentIngestTarget(new ContentFileTarget("game", "a.bin"))]));

        ingest.Applied.Should().BeTrue();
        ingest.Adopted.Should().Be(1);
        ingest.Missing.Should().Be(0);
        ingest.OperationId.Should().StartWith("ingest-");
        var state = await engine.InspectAsync("instance");
        var adopted = state.Files.Single(file => file.Target.RelativePath == "a.bin");
        adopted.State.Should().Be(ContentDeploymentStates.External);
        adopted.EntryId.Should().Be("external:game:a.bin");
        adopted.PreviousSha256.Should().Be(AtomicFile.Sha256File(fixture.Target("a.bin")));

        var plan = await engine.PlanAsync("instance", []);
        plan.CanApply.Should().BeTrue();
        plan.Operations.Should().BeEmpty(
            "adopted bytes are not a game-owned file and are never removed by a plan");
        fixture.ReadTarget("a.bin").Should().Be("user edit");

        await engine.ApplyAsync("instance", [], DeploymentFixture.Confirmed(plan.PlanHash));
        fixture.ReadTarget("a.bin").Should().Be("user edit");
        (await engine.InspectAsync("instance")).Files
            .Single(file => file.Target.RelativePath == "a.bin")
            .State.Should().Be(ContentDeploymentStates.External);
    }

    [Fact]
    public async Task IngestRequiresConsentAndLeavesMissingOrForeignTargetsAlone()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("untracked.bin", "person's file");

        var refused = () => engine.IngestAsync(
            "instance",
            new ContentDeploymentIngestRequest(
                "instance",
                Confirmed: false,
                [new ContentDeploymentIngestTarget(
                    new ContentFileTarget("game", "untracked.bin"))]));
        (await refused.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.ConsentRequired);
        fixture.ReadTarget("untracked.bin").Should().Be("person's file");

        var result = await engine.IngestAsync(
            "instance",
            new ContentDeploymentIngestRequest(
                "instance",
                Confirmed: true,
                [
                    new ContentDeploymentIngestTarget(
                        new ContentFileTarget("game", "untracked.bin")),
                    new ContentDeploymentIngestTarget(
                        new ContentFileTarget("game", "missing.bin")),
                ]));

        result.Adopted.Should().Be(1);
        result.Missing.Should().Be(1);
        result.Warnings.Should().Contain(warning => warning.Contains("missing.bin"));
        fixture.ReadTarget("untracked.bin").Should().Be("person's file");
    }

    [Fact]
    public async Task PurgeRefusesWhenTheRecordedPathIsNowAFolder()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        var source = fixture.WriteSource("a.bin", "alpha");
        await engine.ApplyAsync(
            "instance", [fixture.Desired("a.bin", source)], DeploymentFixture.Confirmed());
        File.Delete(fixture.Target("a.bin"));
        Directory.CreateDirectory(fixture.Target("a.bin"));
        File.WriteAllText(fixture.Target("a.bin/keep.txt"), "user data");

        var purge = () => engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        (await purge.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.FileVsFolder);
        File.ReadAllText(fixture.Target("a.bin/keep.txt")).Should().Be("user data");
    }

    [Fact]
    public async Task WinnerPolicyRecordsOnlyTheWinningEntry()
    {
        using var fixture = new DeploymentFixture();
        var engine = PolicyEngine(fixture);
        var low = fixture.Desired("a.bin", fixture.WriteSource("low.bin", "low"), "low");
        var high = fixture.Desired("a.bin", fixture.WriteSource("high.bin", "high"), "high")
            with { Priority = 10 };

        var result = await engine.ApplyAsync(
            "instance", [low, high], DeploymentFixture.Confirmed());

        result.Applied.Should().BeTrue();
        result.Linked.Should().Be(1);
        fixture.ReadTarget("a.bin").Should().Be("high");
        var state = await engine.InspectAsync("instance");
        state.Files.Should().ContainSingle()
            .Which.EntryId.Should().Be("high");
    }

    [Fact]
    public async Task WinnerChangeBacksUpThePreviousBytes()
    {
        using var fixture = new DeploymentFixture();
        var engine = PolicyEngine(fixture);
        var previous = fixture.Desired("a.bin", fixture.WriteSource("old.bin", "old winner"), "old");
        await engine.ApplyAsync("instance", [previous], DeploymentFixture.Confirmed());

        var replacement = fixture.Desired(
            "a.bin", fixture.WriteSource("new.bin", "new winner"), "new") with { Priority = 10 };
        var plan = await engine.PlanAsync("instance", [previous, replacement]);

        plan.CanApply.Should().BeTrue();
        plan.Operations.Select(operation => operation.Kind).Should().Equal("backup", "link");
        var result = await engine.ApplyAsync(
            "instance", [previous, replacement], DeploymentFixture.Confirmed());

        result.BackedUp.Should().Be(1);
        File.ReadAllText(fixture.BackupFiles().Single()).Should().Be("old winner");
        fixture.ReadTarget("a.bin").Should().Be("new winner");
        var state = await engine.InspectAsync("instance");
        state.Files.Should().ContainSingle()
            .Which.EntryId.Should().Be("new");
    }

    private static ContentDeploymentEngine PolicyEngine(DeploymentFixture fixture) =>
        new(
            fixture.State,
            new ContentDeploymentLayout([new ContentRoot("game", fixture.Root)], [])
            {
                FileConflictPolicy = ContentDeploymentConflictPolicies.HighestPriorityWins,
            });
}
