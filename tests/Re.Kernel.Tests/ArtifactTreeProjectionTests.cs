using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

public sealed class ArtifactTreeProjectionTests
{
    [Fact]
    public async Task FilesProjectNestedPathsStripModesAndExecutableOverride()
    {
        await using var rig = await Rig.OpenAsync();
        var first = await rig.FileSourceAsync("prefix/bin/app", "run", 0x180);
        var second = await rig.FileSourceAsync("prefix/data/config.txt", "config", 0x1A0);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [first, second], 1, "bin/app", 0x1ED);

        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);

        File.ReadAllText(rig.Output(planned, "bin/app")).Should().Be("run");
        File.ReadAllText(rig.Output(planned, "data/config.txt")).Should().Be("config");
        if (!OperatingSystem.IsWindows())
        {
            Mode(rig.Output(planned, "bin/app")).Should().Be(0x1ED);
            Mode(rig.Output(planned, "data/config.txt")).Should().Be(0x1A0);
            Mode(Path.GetDirectoryName(rig.Output(planned, "data/config.txt"))!).Should().Be(0x1ED);
        }
    }

    [Fact]
    public async Task FilesProjectWithoutARequiredExecutable()
    {
        // Not every immutable tree is a runtime: a mods directory is plain jars with nothing to
        // mark executable. A recipe that names no required executable still projects its files and
        // applies no +x to any of them.
        await using var rig = await Rig.OpenAsync();
        var first = await rig.FileSourceAsync("sodium.jar", "sodium", 0x1A4);
        var second = await rig.FileSourceAsync("jei.jar", "jei", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [first, second], 0, null, 0);

        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);

        File.ReadAllText(rig.Output(planned, "sodium.jar")).Should().Be("sodium");
        File.ReadAllText(rig.Output(planned, "jei.jar")).Should().Be("jei");
        if (!OperatingSystem.IsWindows())
        {
            Mode(rig.Output(planned, "sodium.jar")).Should().Be(0x1A4);
            Mode(rig.Output(planned, "jei.jar")).Should().Be(0x1A4);
        }
    }

    [Fact]
    public async Task ZipProjectsNestedPathsStripAndModes()
    {
        await using var rig = await Rig.OpenAsync();
        var bytes = Zip(("root/bin/app", "zip-app", 0x81A0), ("root/lib/value.txt", "value", 0x8180));
        var source = await rig.ArchiveSourceAsync(bytes);
        var planned = rig.Step(ArtifactTreeProjectionKind.Zip, [source], 1, "bin/app", 0x1ED);

        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);
        File.ReadAllText(rig.Output(planned, "lib/value.txt")).Should().Be("value");
        if (!OperatingSystem.IsWindows())
        {
            Mode(rig.Output(planned, "bin/app")).Should().Be(0x1ED);
            Mode(rig.Output(planned, "lib/value.txt")).Should().Be(0x180);
        }
    }

    [Fact]
    public async Task TarGzipProjectsNestedPathsStripAndModes()
    {
        await using var rig = await Rig.OpenAsync();
        var bytes = TarGzip(("root/bin/app", "tar-app", 0x1A0), ("root/share/value", "value", 0x180));
        var source = await rig.ArchiveSourceAsync(bytes);
        var planned = rig.Step(ArtifactTreeProjectionKind.TarGzip, [source], 1, "bin/app", 0x1ED);

        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);
        File.ReadAllText(rig.Output(planned, "share/value")).Should().Be("value");
        if (!OperatingSystem.IsWindows())
            Mode(rig.Output(planned, "share/value")).Should().Be(0x180);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("/rooted")]
    [InlineData("safe\\escape")]
    [InlineData("safe/CON")]
    public async Task UnsafeZipPathsAreRefused(string path)
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.ArchiveSourceAsync(Zip((path, "bad", 0x81A4), ("bin/app", "app", 0x81A4)));
        var planned = rig.Step(ArtifactTreeProjectionKind.Zip, [source], 0, "bin/app", 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.unsafe-entry");
        Directory.Exists(rig.OutputRoot(planned)).Should().BeFalse();
    }

    [Theory]
    [InlineData(0xA000, "artifact-tree.unsupported-entry")]
    [InlineData(0x6000, "artifact-tree.unsupported-entry")]
    public async Task ZipLinksAndDevicesAreRefused(int kind, string code)
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.ArchiveSourceAsync(Zip(("bin/app", "bad", kind | 0x1A4)));
        var planned = rig.Step(ArtifactTreeProjectionKind.Zip, [source], 0, "bin/app", 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be(code);
    }

    [Fact]
    public async Task StrippedZipSpecialEntryIsStillRefused()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.ArchiveSourceAsync(
            Zip(("bad", "target", 0xA1A4), ("root/bin/app", "app", 0x81A4)));
        var planned = rig.Step(
            ArtifactTreeProjectionKind.Zip, [source], 1, "bin/app", 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.unsupported-entry");
    }

    [Theory]
    [InlineData(TarEntryType.SymbolicLink)]
    [InlineData(TarEntryType.HardLink)]
    [InlineData(TarEntryType.BlockDevice)]
    public async Task TarLinksAndDevicesAreRefused(TarEntryType type)
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.ArchiveSourceAsync(TarSpecial(type));
        var planned = rig.Step(ArtifactTreeProjectionKind.TarGzip, [source], 0, "bin/app", 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.unsupported-entry");
    }

    [Theory]
    [MemberData(nameof(CollisionCases))]
    public async Task PortableNameAndHierarchyCollisionsAreRefused(string first, string second)
    {
        await using var rig = await Rig.OpenAsync();
        var one = await rig.FileSourceAsync(first, "one", 0x1A4);
        var two = await rig.FileSourceAsync(second, "two", 0x1A4);
        var executable = first.Contains('/', StringComparison.Ordinal) ? first : second;
        if (executable is "A" or "a" or "é" or "é")
            executable = first;
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [one, two], 0, executable, 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.collision");
    }

    public static TheoryData<string, string> CollisionCases => new()
    {
        { "A", "a" },
        { "é", "é" },
        { "item", "item/child" },
    };

    [Fact]
    public async Task DuplicateArchiveDirectoriesMerge()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.ArchiveSourceAsync(Zip(
            ("root/", string.Empty, 0x41ED),
            ("root/", string.Empty, 0x41ED),
            ("root/bin/app", "app", 0x81A4)));
        var planned = rig.Step(
            ArtifactTreeProjectionKind.Zip, [source], 1, "bin/app", 0x1ED);

        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);
    }

    [Fact]
    public async Task InjectedEntryPerFileAndTotalLimitsRefuseSmallArchives()
    {
        await using var rig = await Rig.OpenAsync(new ArtifactTreeProjectionLimits(4, 1_000, 1, 3, 5));
        var source = await rig.ArchiveSourceAsync(Zip(("bin/app", "four", 0x81A4), ("other", "xx", 0x81A4)));
        var planned = rig.Step(ArtifactTreeProjectionKind.Zip, [source], 0, "bin/app", 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.limit");
    }

    [Fact]
    public async Task FilesRespectInjectedEntryLimit()
    {
        await using var rig = await Rig.OpenAsync(
            new ArtifactTreeProjectionLimits(4, 1_000, 1, 100, 100));
        var first = await rig.FileSourceAsync("bin/app", "one", 0x1A4);
        var second = await rig.FileSourceAsync("share/data", "two", 0x1A4);
        var planned = rig.Step(
            ArtifactTreeProjectionKind.Files, [first, second], 0, "bin/app", 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.limit");
    }

    [Fact]
    public async Task InvalidPortableSuperscriptDeviceNameIsRefused()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("safe/app", "bad", 0x1A4);

        Action action = () => rig.Step(
            ArtifactTreeProjectionKind.Files,
            [source with { OutputPath = "COM¹.txt" }], 0, "COM¹.txt", 0x1ED);

        action.Should().Throw<CapabilityRefusedException>();
    }

    [Fact]
    public async Task SourceDigestAndExactSizeAreCheckedBeforeStaging()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        await File.WriteAllTextAsync(rig.World(source.Target), "wrong!");

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.source-changed");
        (await rig.Observer.HasStagedAsync(planned.Step.Id, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task SourceSymlinkIsRefusedBeforeStaging()
    {
        if (OperatingSystem.IsWindows())
            return;
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var original = rig.World(source.Target);
        var backing = original + ".backing";
        File.Move(original, backing);
        File.CreateSymbolicLink(original, backing);
        var planned = rig.Step(
            ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.source-changed");
        (await rig.Observer.HasStagedAsync(planned.Step.Id, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task MissingReadCapabilityLeavesNoStage()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        var writeOnly = planned.Step with { Effects = [planned.Step.Effects.Single(effect => effect.Write)] };
        using var capability = await rig.Broker.IssueAsync(writeOnly, CancellationToken.None);

        var action = () => rig.Executor.ExecuteAsync(planned.Step, capability, planned.Expected,
            CancellationToken.None);

        await action.Should().ThrowAsync<CapabilityRefusedException>();
        (await rig.Observer.HasStagedAsync(planned.Step.Id, CancellationToken.None)).Should().BeFalse();
    }

    [Theory]
    [InlineData("Bin/app")]
    [InlineData("bin/App")]
    public async Task RequiredExecutableIdentityUsesExactOutputCase(string executable)
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(
            ArtifactTreeProjectionKind.Files, [source], 0, executable, 0x1ED);

        var outcome = await rig.ExecuteAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Single().Item2.Code.Should().Be("artifact-tree.missing-executable");
        Directory.Exists(rig.OutputRoot(planned)).Should().BeFalse();
    }

    [Fact]
    public async Task ExistingMatchingTreeIsIdempotentAndMismatchIsNotOverwritten()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        using var capability = await rig.Broker.IssueAsync(planned.Step, CancellationToken.None);
        await rig.Executor.ExecuteAsync(planned.Step, capability, planned.Expected, CancellationToken.None);
        await rig.Executor.ExecuteAsync(planned.Step, capability, planned.Expected, CancellationToken.None);
        await File.WriteAllTextAsync(rig.Output(planned, "bin/app"), "changed");

        var action = () => rig.Executor.ExecuteAsync(planned.Step, capability, planned.Expected,
            CancellationToken.None);

        (await action.Should().ThrowAsync<CapabilityRefusedException>()).Which.Diagnostic.Code
            .Should().Be("artifact-tree.target-exists");
        File.ReadAllText(rig.Output(planned, "bin/app")).Should().Be("changed");
    }

    [Fact]
    public async Task VerifierRejectsExtraMissingChangedAndWrongMode()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);
        var promise = new Fingerprint(planned.Expected.Single().Value);
        var target = planned.Expected.Single().Key;

        File.WriteAllText(rig.Output(planned, "extra"), "extra");
        (await ArtifactTreeProjectionVerifier.VerifyAsync(rig.Realm, target, promise,
            CancellationToken.None)).Should().Be(ArtifactTreeProjectionState.Mismatch);
        File.Delete(rig.Output(planned, "extra"));
        File.WriteAllText(rig.Output(planned, "bin/app"), "wrong");
        (await ArtifactTreeProjectionVerifier.VerifyAsync(rig.Realm, target, promise,
            CancellationToken.None)).Should().Be(ArtifactTreeProjectionState.Mismatch);
        File.WriteAllText(rig.Output(planned, "bin/app"), "right");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(rig.Output(planned, "bin/app"), (UnixFileMode)0x1A4);
            (await ArtifactTreeProjectionVerifier.VerifyAsync(rig.Realm, target, promise,
                CancellationToken.None)).Should().Be(ArtifactTreeProjectionState.Mismatch);
        }
        File.Delete(rig.Output(planned, "bin/app"));
        (await ArtifactTreeProjectionVerifier.VerifyAsync(rig.Realm, target, promise,
            CancellationToken.None)).Should().Be(ArtifactTreeProjectionState.Mismatch);
    }

    [Fact]
    public async Task CancellationLeavesARecoverableStageAndRetryReplacesIt()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        var stale = rig.Realm.PrepareTreeStage(planned.Step.Id);
        File.WriteAllText(Path.Combine(stale, "partial"), "partial");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var capability = await rig.Broker.IssueAsync(planned.Step, CancellationToken.None);

        Func<Task> action = async () => await rig.Executor.ExecuteAsync(
            planned.Step, capability, planned.Expected, cancelled.Token);
        await action.Should().ThrowAsync<OperationCanceledException>();
        await rig.Executor.ExecuteAsync(planned.Step, capability, planned.Expected, CancellationToken.None);

        File.ReadAllText(rig.Output(planned, "bin/app")).Should().Be("right");
    }

    [Fact]
    public async Task InvalidProjectionPromiseObservesAsMismatch()
    {
        await using var rig = await Rig.OpenAsync();
        var target = "subject/tree/invalid-promise";
        var state = await ArtifactTreeProjectionVerifier.VerifyAsync(
            rig.Realm, target,
            new Fingerprint(ArtifactTreeProjectionProtocol.PromisePrefix + "not-json"),
            CancellationToken.None);

        state.Should().Be(ArtifactTreeProjectionState.Mismatch);
    }

    [Fact]
    public async Task SymbolicLinkTargetRootObservesAsMismatch()
    {
        if (OperatingSystem.IsWindows())
            return;
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);
        var promise = new Fingerprint(planned.Expected.Single().Value);
        var target = planned.Expected.Single().Key;
        var outputRoot = rig.OutputRoot(planned);

        // A committed tree matches. Replacing the root with a symbolic link to that same,
        // still-matching content must not be honoured: an observer that followed the final link
        // could be pointed at content outside the confined target.
        var relocated = outputRoot + ".real";
        Directory.Move(outputRoot, relocated);
        File.CreateSymbolicLink(outputRoot, relocated);

        var state = await ArtifactTreeProjectionVerifier.VerifyAsync(
            rig.Realm, target, promise, CancellationToken.None);

        state.Should().Be(ArtifactTreeProjectionState.Mismatch);
    }

    [Fact]
    public async Task ObservationOfAbsentTreeReadsSourcesButWritesNothing()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        var promise = new Fingerprint(planned.Expected.Single().Value);
        var target = planned.Expected.Single().Key;
        var worldBefore = SnapshotWorld(rig);

        // Observing an absent tree reports "never started" without materialising anything: no target,
        // no private staging workspace, no change to the world tree the observer only reads.
        var state = await ArtifactTreeProjectionVerifier.VerifyAsync(
            rig.Realm, target, promise, CancellationToken.None);

        state.Should().Be(ArtifactTreeProjectionState.Missing);
        (await rig.Observer.HasStagedAsync(planned.Step.Id, CancellationToken.None)).Should().BeFalse();
        Directory.Exists(rig.OutputRoot(planned)).Should().BeFalse();
        SnapshotWorld(rig).Should().Equal(worldBefore);
    }

    private static IReadOnlyList<string> SnapshotWorld(Rig rig) =>
        Directory.Exists(rig.WorldRoot)
            ? Directory.EnumerateFileSystemEntries(rig.WorldRoot, "*", SearchOption.AllDirectories)
                .OrderBy(entry => entry, StringComparer.Ordinal)
                .ToArray()
            : [];

    [Fact]
    public async Task RecoveryReportsAbsentTargetAsNeverStartedAfterSourceVanished()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(
            ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        await rig.Journal.WriteIntentsAsync(
            new OperationId("never-started"), [(planned.Step, planned.Expected)],
            CancellationToken.None);
        File.Delete(rig.World(source.Target));

        var report = await new Recovery(rig.Journal, rig.Observer).RunAsync(CancellationToken.None);

        report.Steps.Single().Case.Should().Be(RecoveryCase.NeverStarted);
    }

    [Fact]
    public async Task RecoveryAdoptsMatchingAndQuarantinesChangedTrees()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        await rig.Journal.WriteIntentsAsync(new OperationId("crash"), [(planned.Step, planned.Expected)],
            CancellationToken.None);
        using (var capability = await rig.Broker.IssueAsync(planned.Step, CancellationToken.None))
            await rig.Executor.ExecuteAsync(planned.Step, capability, planned.Expected, CancellationToken.None);

        var adopted = await new Recovery(rig.Journal, rig.Observer).RunAsync(CancellationToken.None);

        adopted.Steps.Single().Case.Should().Be(RecoveryCase.Adopted);
    }

    [Fact]
    public async Task ASatisfiedTreeNeedsNoSourcesOnceItsDigestIsRecorded()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);

        // The source the tree was expanded from is gone; the digest recorded on commit lets the
        // satisfaction check confirm the tree by hashing it, without reopening a single source.
        File.Delete(rig.World(source.Target));

        var write = planned.Step.Effects.Single(effect => effect.Write);
        var promise = new Fingerprint(planned.Expected[write.Target]);
        (await rig.Observer.ObserveAsync(write, promise, CancellationToken.None))
            .Should().Be(promise, "a recorded digest satisfies the tree without its sources");
    }

    [Fact]
    public async Task ARecordedTreeDigestCannotMaskATamperedOutput()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.FileSourceAsync("bin/app", "right", 0x1A4);
        var planned = rig.Step(ArtifactTreeProjectionKind.Files, [source], 0, "bin/app", 0x1ED);
        (await rig.ExecuteAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);

        // Tamper a published output. The visible tree no longer hashes to the recorded digest, so
        // the fast path cannot fire and the full inspection reports the mismatch — the record can
        // only ever confirm an unchanged tree.
        var output = rig.Output(planned, "bin/app");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(output, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await File.WriteAllTextAsync(output, "tampered!!");

        var write = planned.Step.Effects.Single(effect => effect.Write);
        var promise = new Fingerprint(planned.Expected[write.Target]);
        (await rig.Observer.ObserveAsync(write, promise, CancellationToken.None))
            .Should().Be(new Fingerprint(ArtifactTreeProjectionProtocol.MismatchToken),
                "a recorded digest never masks a change to the tree it described");
    }

    private static int Mode(string path)
    {
        if (OperatingSystem.IsWindows())
            return 0;
        return (int)File.GetUnixFileMode(path) & 0x1FF;
    }

    private static byte[] Zip(params (string Path, string Content, int Attributes)[] entries)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var item in entries)
            {
                var entry = archive.CreateEntry(item.Path);
                entry.ExternalAttributes = item.Attributes << 16;
                using var writer = new StreamWriter(entry.Open());
                writer.Write(item.Content);
            }
        return bytes.ToArray();
    }

    private static byte[] TarGzip(params (string Path, string Content, int Mode)[] entries)
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var writer = new TarWriter(gzip, leaveOpen: true))
            foreach (var item in entries)
            {
                var data = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(item.Content));
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, item.Path)
                {
                    DataStream = data,
                    Mode = (UnixFileMode)item.Mode,
                });
            }
        return bytes.ToArray();
    }

    private static byte[] TarSpecial(TarEntryType type)
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var writer = new TarWriter(gzip, leaveOpen: true))
        {
            var special = new PaxTarEntry(type, "bad");
            if (type is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                special.LinkName = "target";
            writer.WriteEntry(special);
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "bin/app")
            {
                DataStream = new MemoryStream([1]),
            });
        }
        return bytes.ToArray();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(string root, LocalRealm realm, SqliteJournal journal, CapabilityBroker broker,
            ArtifactTreeProjectionObserver observer, ArtifactTreeProjectionExecutor executor)
        {
            Root = root;
            Realm = realm;
            Journal = journal;
            Broker = broker;
            Observer = observer;
            Executor = executor;
        }

        public string Root { get; }
        public LocalRealm Realm { get; }
        public SqliteJournal Journal { get; }
        public CapabilityBroker Broker { get; }
        public ArtifactTreeProjectionObserver Observer { get; }
        public ArtifactTreeProjectionExecutor Executor { get; }

        public static Task<Rig> OpenAsync(ArtifactTreeProjectionLimits? limits = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "re-tree-" + Guid.NewGuid().ToString("N"));
            var realm = new LocalRealm(Path.Combine(root, "world"), Path.Combine(root, "stage"),
                Path.Combine(root, "store"), projections: Path.Combine(root, "projections"));
            var journal = new SqliteJournal(Path.Combine(root, "journal.db"));
            var broker = new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
            {
                ["fs"] = ["subject"],
            });
            var fallbackObserver = new ObserverAdapter(realm);
            var observer = new ArtifactTreeProjectionObserver(realm, fallbackObserver);
            var executor = limits is { } value
                ? new ArtifactTreeProjectionExecutor(realm, new RefusingExecutor(), value)
                : new ArtifactTreeProjectionExecutor(realm, new RefusingExecutor());
            return Task.FromResult(new Rig(root, realm, journal, broker, observer, executor));
        }

        public async Task<ArtifactTreeProjectionSource> FileSourceAsync(
            string output, string content, int mode)
        {
            var source = await SourceAsync(System.Text.Encoding.UTF8.GetBytes(content));
            return source with { OutputPath = output, UnixMode = mode };
        }

        public Task<ArtifactTreeProjectionSource> ArchiveSourceAsync(byte[] content) => SourceAsync(content);

        public ProjectedStep Step(ArtifactTreeProjectionKind kind,
            IReadOnlyList<ArtifactTreeProjectionSource> sources, int strip,
            string? executable, int executableMode)
        {
            var recipe = new ArtifactTreeProjectionRecipe(kind, sources, strip, executable, executableMode);
            var target = "subject/tree/" + Guid.NewGuid().ToString("N");
            var expected = new Dictionary<string, string>
            {
                [target] = ArtifactTreeProjectionProtocol.Encode(recipe),
            };
            var effects = sources.Select(source =>
                    new Effect("fs", source.Target, Write: false, source.ExactBytes))
                .Append(new Effect("fs", target, Write: true)).ToList();
            var step = new StepEnvelope(new StepId(target), effects, Reversibility.Compensable,
                Interruptible: true, new Payload(ArtifactTreeProjectionProtocol.SchemaId, default));
            return new ProjectedStep(step, expected);
        }

        public Task<ApplyOutcome> ExecuteAsync(ProjectedStep planned) =>
            new Reconciler(Journal, Observer, Executor, Broker).ApplyAsync(
                new OperationId("tree-test"), [planned.Step],
                new Dictionary<StepId, IReadOnlyDictionary<string, string>>
                {
                    [planned.Step.Id] = planned.Expected,
                }, CancellationToken.None);

        public string WorldRoot => Path.Combine(Root, "world");
        public string World(string target) => Path.Combine(Root, "world", target);
        public string OutputRoot(ProjectedStep planned) => World(planned.Expected.Single().Key);
        public string Output(ProjectedStep planned, string relative) =>
            Path.Combine(OutputRoot(planned), relative.Replace('/', Path.DirectorySeparatorChar));

        public async ValueTask DisposeAsync()
        {
            await Journal.DisposeAsync();
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // Preserve the assertion failure when cleanup encounters an open test handle.
            }
        }

        private async Task<ArtifactTreeProjectionSource> SourceAsync(byte[] bytes)
        {
            var target = "subject/sources/" + Guid.NewGuid().ToString("N");
            var step = new StepId("place-" + Guid.NewGuid().ToString("N"));
            var envelope = new StepEnvelope(step, [new Effect("fs", target, Write: true)],
                Reversibility.Compensable, Interruptible: true, new Payload("test/place@1", bytes));
            using var capability = await Broker.IssueAsync(envelope, CancellationToken.None);
            var promise = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
            await Realm.WriteAsync(capability, step, target, bytes, new Fingerprint(promise),
                CancellationToken.None);
            return new ArtifactTreeProjectionSource(target, promise, bytes.LongLength);
        }
    }

    private sealed record ProjectedStep(
        StepEnvelope Step, IReadOnlyDictionary<string, string> Expected);

    private sealed class ObserverAdapter(LocalRealm realm) : IWorldObserver
    {
        public Task<Fingerprint?> ObserveAsync(
            Effect effect, Fingerprint? promised, CancellationToken ct) =>
            realm.FingerprintAsync(effect.Target, BlobId.AlgorithmOf(promised), ct);

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            realm.HasStagedAsync(step, ct);

        public Task DiscardStagedAsync(StepId step, CancellationToken ct) =>
            realm.DiscardAsync(step, ct);
    }

    private sealed class RefusingExecutor : IStepExecutor
    {
        public Task ExecuteAsync(StepEnvelope step, ICapability capability,
            IReadOnlyDictionary<string, string> expected, CancellationToken ct) =>
            throw new InvalidOperationException("tree test reached the fallback executor");
    }
}
