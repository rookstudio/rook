using System.IO.Compression;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The archive protocol is an ordinary journalled filesystem step: its opaque recipe
/// selects bytes, the realm stages one whole tree, and recovery reasons from the same
/// promise.</summary>
public sealed class ArchiveProjectionTests
{
    [Fact]
    public async Task AProjectionPublishesOnlySelectedEntriesAsOneTree()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(
            ("META-INF/MANIFEST.MF", "ignored"),
            ("linux/libfirst.so", "first"),
            ("windows/first.dll", "second"),
            ("docs/readme.txt", "ignored"));
        var planned = rig.Step([source]);

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Complete);
        Directory.GetFiles(rig.World(planned.Step.Id.Value)).Select(Path.GetFileName)
            .Should().BeEquivalentTo("libfirst.so", "first.dll");
        File.ReadAllText(Path.Combine(rig.World(planned.Step.Id.Value), "libfirst.so"))
            .Should().Be("first");
        (await rig.Journal.ReadAllAsync(CancellationToken.None)).Select(row => row.Kind)
            .Should().Equal(JournalKind.Intent, JournalKind.Outcome);
    }

    [Fact]
    public async Task ALargeCompressedNativeTreePassesItsOwnPostCheck()
    {
        // Regression (found by a live modern-LWJGL launch): a real natives jar stores the .so
        // Deflate-compressed and large, at a nested path, beside META-INF decoys ending .so.git /
        // .so.sha1. The verifier's byte comparison must hash each stream to its end rather than
        // compare per-read chunk counts — a decompression stream returns content in smaller pieces
        // than a file stream, so the naive comparison rejected a correct tree and failed the
        // post-check. Small test payloads never tripped it; this one is larger than the read buffer.
        await using var rig = await Rig.OpenAsync();
        var payload = string.Concat(Enumerable.Range(0, 40_000).Select(i => i.ToString("x8")));
        var source = await rig.SourceAsync(
            ("META-INF/MANIFEST.MF", "ignored"),
            ("META-INF/linux/x64/org/lwjgl/liblwjgl.so.git", "decoy"),
            ("META-INF/linux/x64/org/lwjgl/liblwjgl.so.sha1", "decoy"),
            ("linux/x64/org/lwjgl/liblwjgl.so", payload));
        var planned = rig.Step([source]);

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Complete);
        Directory.GetFiles(rig.World(planned.Step.Id.Value)).Select(Path.GetFileName)
            .Should().BeEquivalentTo("liblwjgl.so");
        File.ReadAllText(Path.Combine(rig.World(planned.Step.Id.Value), "liblwjgl.so"))
            .Should().Be(payload);
    }

    [Theory]
    [InlineData("../escape.so")]
    [InlineData("/rooted.so")]
    [InlineData("safe\\escape.so")]
    [InlineData("CON.dll")]
    public async Task UnsafeEntryNamesAreRefusedBeforeTheTreeIsVisible(string entry)
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync((entry, "hostile"));
        var planned = rig.Step([source]);

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Should().ContainSingle().Which.Item2.Code
            .Should().Be("archive.unsafe-entry");
        Directory.Exists(rig.World(planned.Step.Id.Value)).Should().BeFalse();
        File.Exists(Path.Combine(rig.Root, "escape.so")).Should().BeFalse();
    }

    [Fact]
    public async Task ExcludedPrefixRemovesItsWholeSubtree()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(
            ("META-INF/hidden.so", "metadata"),
            ("linux/native.so", "native"));
        source = source with { ExcludePrefixes = ["META-INF/"] };
        var planned = rig.Step([source]);

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Complete);
        Directory.GetFiles(rig.World(planned.Step.Id.Value)).Select(Path.GetFileName)
            .Should().Equal("native.so");
    }

    [Fact]
    public async Task UnicodeEquivalentNamesCollideAfterCanonicalNormalization()
    {
        await using var rig = await Rig.OpenAsync();
        var composed = await rig.SourceAsync(("one/lib\u00e9.so", "first"));
        var decomposed = await rig.SourceAsync(("two/libe\u0301.so", "second"));
        var planned = rig.Step([composed, decomposed]);

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Should().ContainSingle().Which.Item2.Code
            .Should().Be("archive.collision");
        Directory.Exists(rig.World(planned.Step.Id.Value)).Should().BeFalse();
    }

    [Fact]
    public async Task SymbolicLinkEntryIsRefusedRatherThanMaterialized()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(("native.so", "target"));
        source = rig.SetEntryAttributes(source, "native.so", 0xA000 << 16);
        var planned = rig.Step([source]);

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Should().ContainSingle().Which.Item2.Code
            .Should().Be("archive.unsupported-entry");
        Directory.Exists(rig.World(planned.Step.Id.Value)).Should().BeFalse();
    }

    [Fact]
    public async Task ChangedSourceIsRefusedBeforeAStagedTreeIsCreated()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(("native.so", "published"));
        var planned = rig.Step([source]);
        var sourcePath = rig.World(source.Target);
        File.SetAttributes(sourcePath, FileAttributes.Normal);
        await File.WriteAllTextAsync(sourcePath, "changed");

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Should().ContainSingle().Which.Item2.Code
            .Should().Be("archive.source-changed");
        Directory.Exists(rig.World(planned.Step.Id.Value)).Should().BeFalse();
        (await rig.Observer.HasStagedAsync(planned.Step.Id, CancellationToken.None))
            .Should().BeFalse();
    }

    [Fact]
    public async Task DuplicateFlattenedNamesAreRefusedRatherThanOverwritten()
    {
        await using var rig = await Rig.OpenAsync();
        var first = await rig.SourceAsync(("one/shared.so", "first"));
        var second = await rig.SourceAsync(("two/shared.so", "second"));
        var planned = rig.Step([first, second]);

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Should().ContainSingle().Which.Item2.Code.Should().Be("archive.collision");
        Directory.Exists(rig.World(planned.Step.Id.Value)).Should().BeFalse();
    }

    [Fact]
    public async Task CorruptContainerIsRefusedInsteadOfSilentlySkipped()
    {
        await using var rig = await Rig.OpenAsync();
        var target = "subject/libraries/corrupt.jar";
        var bytes = new byte[] { 1, 2, 3, 4 };
        await rig.PlaceAsync(target, bytes);
        var source = new ArchiveProjectionSource(target, Promise(bytes), []);
        var planned = rig.Step([source]);

        var outcome = await rig.ApplyAsync(planned);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Should().ContainSingle().Which.Item2.Code
            .Should().Be("archive.invalid-container");
        Directory.Exists(rig.World(planned.Step.Id.Value)).Should().BeFalse();
    }

    [Fact]
    public async Task RecoveryDiscardsAnUnpublishedStagedTree()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(("native.so", "bytes"));
        var planned = rig.Step([source]);
        await rig.Journal.WriteIntentsAsync(
            new OperationId("archive-crash"), [(planned.Step, planned.Expected)],
            CancellationToken.None);
        var stage = rig.Realm.PrepareTreeStage(planned.Step.Id);
        File.WriteAllText(Path.Combine(stage, "native.so"), "partial");

        var report = await new Recovery(rig.Journal, rig.Observer).RunAsync(CancellationToken.None);

        report.Steps.Should().ContainSingle().Which.Case.Should().Be(RecoveryCase.StagedOrphan);
        Directory.Exists(stage).Should().BeFalse();
        Directory.Exists(rig.World(planned.Step.Id.Value)).Should().BeFalse();
    }

    [Fact]
    public async Task RecoveryAdoptsACompletePublishedTree()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(("native.so", "bytes"));
        var planned = rig.Step([source]);
        await rig.Journal.WriteIntentsAsync(
            new OperationId("archive-crash"), [(planned.Step, planned.Expected)],
            CancellationToken.None);
        using (var capability = await rig.Broker.IssueAsync(planned.Step, CancellationToken.None))
            await rig.Executor.ExecuteAsync(
                planned.Step, capability, planned.Expected, CancellationToken.None);

        var report = await new Recovery(rig.Journal, rig.Observer).RunAsync(CancellationToken.None);

        report.Steps.Should().ContainSingle().Which.Case.Should().Be(RecoveryCase.Adopted);
        (await rig.Journal.ReadAllAsync(CancellationToken.None)).Select(row => row.Kind)
            .Should().Equal(JournalKind.Intent, JournalKind.Outcome);
    }

    [Fact]
    public async Task RecoveryQuarantinesAChangedPublishedTree()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(("native.so", "bytes"));
        var planned = rig.Step([source]);
        await rig.Journal.WriteIntentsAsync(
            new OperationId("archive-crash"), [(planned.Step, planned.Expected)],
            CancellationToken.None);
        using (var capability = await rig.Broker.IssueAsync(planned.Step, CancellationToken.None))
            await rig.Executor.ExecuteAsync(
                planned.Step, capability, planned.Expected, CancellationToken.None);
        File.WriteAllText(Path.Combine(rig.World(planned.Step.Id.Value), "native.so"), "changed");

        var report = await new Recovery(rig.Journal, rig.Observer).RunAsync(CancellationToken.None);

        report.Steps.Should().ContainSingle().Which.Case.Should().Be(RecoveryCase.Quarantined);
        (await rig.Journal.ReadAllAsync(CancellationToken.None)).Should().ContainSingle();
    }

    [Fact]
    public async Task ASatisfiedProjectionNeedsNoSourcesOnceItsDigestIsRecorded()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(("linux/native.so", "bytes"));
        var planned = rig.Step([source]);
        (await rig.ApplyAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);

        // The source jar the tree was derived from is gone; the digest recorded on commit lets the
        // satisfaction check confirm the tree by hashing it, without reopening a single source.
        var sourcePath = rig.World(source.Target);
        File.SetAttributes(sourcePath, FileAttributes.Normal);
        File.Delete(sourcePath);

        var write = planned.Step.Effects.Single(e => e.Write);
        var promise = new Fingerprint(planned.Expected[write.Target]);
        (await rig.Observer.ObserveAsync(write, promise, CancellationToken.None))
            .Should().Be(promise, "a recorded digest satisfies the projection without its sources");
    }

    [Fact]
    public async Task ARecordedDigestCannotMaskATamperedOutput()
    {
        await using var rig = await Rig.OpenAsync();
        var source = await rig.SourceAsync(("linux/native.so", "bytes"));
        var planned = rig.Step([source]);
        (await rig.ApplyAsync(planned)).Kind.Should().Be(OutcomeKind.Complete);

        // Tamper a published output. The visible tree no longer hashes to the recorded digest, so
        // the fast path cannot fire and the full verification reports the mismatch — the record can
        // only ever confirm an unchanged tree.
        var output = Path.Combine(rig.World(planned.Step.Id.Value), "native.so");
        await File.WriteAllTextAsync(output, "tampered");

        var write = planned.Step.Effects.Single(e => e.Write);
        var promise = new Fingerprint(planned.Expected[write.Target]);
        (await rig.Observer.ObserveAsync(write, promise, CancellationToken.None))
            .Should().Be(new Fingerprint("archive-projection-v1:mismatch"),
                "a recorded digest never masks a change to the tree it described");
    }

    private static string Promise(byte[] bytes) =>
        $"sha256:{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))}";

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(
            string root, LocalRealm realm, SqliteJournal journal, CapabilityBroker broker,
            ArchiveProjectionObserver observer, ArchiveProjectionExecutor executor)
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
        public ArchiveProjectionObserver Observer { get; }
        public ArchiveProjectionExecutor Executor { get; }

        public static Task<Rig> OpenAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), $"re-archive-{Guid.NewGuid():N}");
            var realm = new LocalRealm(
                Path.Combine(root, "world"), Path.Combine(root, "stage"),
                Path.Combine(root, "store"), projections: Path.Combine(root, "projections"));
            var journal = new SqliteJournal(Path.Combine(root, "journal.db"));
            var broker = new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
            {
                ["fs"] = ["subject"],
            });
            var ordinary = new ObserverAdapter(realm);
            var observer = new ArchiveProjectionObserver(realm, ordinary);
            var executor = new ArchiveProjectionExecutor(realm, new RefusingExecutor());
            return Task.FromResult(new Rig(root, realm, journal, broker, observer, executor));
        }

        public async Task<ArchiveProjectionSource> SourceAsync(
            params (string Name, string Content)[] entries)
        {
            var target = $"subject/libraries/{Guid.NewGuid():N}.jar";
            var bytes = Archive(entries);
            await PlaceAsync(target, bytes);
            return new ArchiveProjectionSource(target, Promise(bytes), []);
        }

        public ArchiveProjectionSource SetEntryAttributes(
            ArchiveProjectionSource source, string entryName, int attributes)
        {
            var path = World(source.Target);
            File.SetAttributes(path, FileAttributes.Normal);
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
                archive.GetEntry(entryName)!.ExternalAttributes = attributes;
            return source with { Promise = Promise(File.ReadAllBytes(path)) };
        }

        public async Task PlaceAsync(string target, byte[] bytes)
        {
            var step = new StepId("place-" + Guid.NewGuid().ToString("N"));
            var envelope = new StepEnvelope(
                step, [new Effect("fs", target, Write: true)], Reversibility.Compensable,
                Interruptible: true, new Payload("test/place@1", bytes));
            using var capability = await Broker.IssueAsync(envelope, CancellationToken.None);
            await Realm.WriteAsync(
                capability, step, target, bytes, new Fingerprint(Promise(bytes)),
                CancellationToken.None);
        }

        public ProjectedStep Step(IReadOnlyList<ArchiveProjectionSource> sources)
        {
            var recipe = new ArchiveProjectionRecipe(
                sources, [".so", ".dll", ".dylib"], Flatten: true, UnixExecutable: true);
            var promise = ArchiveProjectionProtocol.Encode(recipe);
            var target = "subject/natives/generation";
            return new ProjectedStep(
                new StepEnvelope(
                    new StepId(target),
                    sources.Select(source => new Effect("fs", source.Target, Write: false))
                        .Append(new Effect("fs", target, Write: true)).ToList(),
                    Reversibility.Compensable,
                    Interruptible: true,
                    new Payload(ArchiveProjectionProtocol.SchemaId, default)),
                new Dictionary<string, string> { [target] = promise });
        }

        public Task<ApplyOutcome> ApplyAsync(ProjectedStep planned) =>
            new Reconciler(Journal, Observer, Executor, Broker).ApplyAsync(
                new OperationId("archive-test"), [planned.Step],
                new Dictionary<StepId, IReadOnlyDictionary<string, string>>
                {
                    [planned.Step.Id] = planned.Expected,
                }, CancellationToken.None);

        public string World(string target) => Path.Combine(Root, "world", target);

        public async ValueTask DisposeAsync()
        {
            await Journal.DisposeAsync();
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // A failed assertion still gets its original failure; cleanup is best effort.
            }
        }

        private static byte[] Archive((string Name, string Content)[] entries)
        {
            using var bytes = new MemoryStream();
            using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, content) in entries)
                {
                    var entry = archive.CreateEntry(name);
                    using var writer = new StreamWriter(entry.Open());
                    writer.Write(content);
                }
            return bytes.ToArray();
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
        public Task ExecuteAsync(
            StepEnvelope step, ICapability capability,
            IReadOnlyDictionary<string, string> expected, CancellationToken ct) =>
            throw new InvalidOperationException("archive test reached the ordinary executor");
    }
}
