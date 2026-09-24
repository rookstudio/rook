using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The projection ledger is a pure fail-safe accelerator, so its records may be collected
/// freely: a record whose target is gone is reclaimed on the recovery sweep, while a record for a
/// live target survives to keep short-circuiting its satisfaction check. Collecting is idempotent
/// and never touches correctness — the worst a wrongly-dropped record could cost is one full
/// verification.</summary>
public sealed class ProjectionOrphanTests
{
    [Fact]
    public async Task PruneCollectsAGoneTargetAndSparesALiveOne()
    {
        await using var rig = Rig.Open();
        var promise = new Fingerprint("sha256:promise");

        // A live projection: its target exists on disk, so its record must survive the sweep and
        // keep answering the satisfaction check without a re-derivation.
        Directory.CreateDirectory(rig.Realm.Inspect("live/tree"));
        await rig.Realm.RecordProjectionAsync("live/tree", promise, "digest-live", default);

        // An orphaned projection: its target never existed on disk, so the record is dead weight.
        await rig.Realm.RecordProjectionAsync("gone/tree", promise, "digest-gone", default);

        var collected = await rig.Realm.PruneOrphanedProjectionsAsync(default);

        collected.Should().Be(1, "only the record whose target is gone is collected");
        (await rig.Realm.RecordedProjectionDigestAsync("live/tree", promise, default))
            .Should().Be("digest-live", "a live target keeps its accelerator record");
        (await rig.Realm.RecordedProjectionDigestAsync("gone/tree", promise, default))
            .Should().BeNull("the orphaned record was collected");
    }

    [Fact]
    public async Task PruneIsANoOpWhenNothingIsOrphaned()
    {
        await using var rig = Rig.Open();
        var promise = new Fingerprint("sha256:promise");
        Directory.CreateDirectory(rig.Realm.Inspect("live/tree"));
        await rig.Realm.RecordProjectionAsync("live/tree", promise, "digest-live", default);

        (await rig.Realm.PruneOrphanedProjectionsAsync(default)).Should().Be(0);
        (await rig.Realm.PruneOrphanedProjectionsAsync(default))
            .Should().Be(0, "a second sweep over live records changes nothing");
        (await rig.Realm.RecordedProjectionDigestAsync("live/tree", promise, default))
            .Should().Be("digest-live");
    }

    [Fact]
    public async Task PruneCollectsATargetThatWasDeletedAfterItsRecord()
    {
        await using var rig = Rig.Open();
        var promise = new Fingerprint("sha256:promise");
        var target = rig.Realm.Inspect("was/here");
        Directory.CreateDirectory(target);
        await rig.Realm.RecordProjectionAsync("was/here", promise, "digest", default);

        // The generation the projection belonged to is gone; the record now dangles and is reclaimed.
        Directory.Delete(target, recursive: true);

        (await rig.Realm.PruneOrphanedProjectionsAsync(default)).Should().Be(1);
        (await rig.Realm.RecordedProjectionDigestAsync("was/here", promise, default))
            .Should().BeNull();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(string root, LocalRealm realm)
        {
            _root = root;
            Realm = realm;
        }

        private readonly string _root;

        public LocalRealm Realm { get; }

        public static Rig Open()
        {
            var root = Path.Combine(Path.GetTempPath(), $"re-projection-orphan-{Guid.NewGuid():N}");
            var realm = new LocalRealm(
                Path.Combine(root, "world"), Path.Combine(root, "stage"),
                Path.Combine(root, "store"), projections: Path.Combine(root, "projections"));
            return new Rig(root, realm);
        }

        public ValueTask DisposeAsync()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp tree is test-runner noise, not a failure.
            }

            return ValueTask.CompletedTask;
        }
    }
}
