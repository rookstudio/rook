using System.Security.Cryptography;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The fingerprint ledger is an accelerator only: a repeated observation is answered from
/// metadata instead of re-reading every installed file, and every path that could let it answer for
/// bytes the realm did not hash is refused. These tests pin the boundary, not the speedup.</summary>
public sealed class FingerprintLedgerTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-fingerprint-{Guid.NewGuid():n}");
    private readonly string _world;
    private readonly string _stage;
    private readonly string _store;
    private readonly string _projections;

    public FingerprintLedgerTests()
    {
        _world = Path.Combine(_root, "world");
        _stage = Path.Combine(_root, "stage");
        _store = Path.Combine(_root, "store");
        _projections = Path.Combine(_root, "projections");
        Directory.CreateDirectory(Path.Combine(_world, "mods"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A background flush that lost its directory is already a no-op.
        }
    }

    [Fact]
    public async Task ARepeatedFingerprintIsAnsweredFromTheRecord()
    {
        var realm = Open();
        var bytes = Bytes("not a real jar, but it is stable");
        Write("mods/a.jar", bytes);

        var first = await realm.FingerprintAsync("mods/a.jar", "sha256", CancellationToken.None);
        var second = await realm.FingerprintAsync("mods/a.jar", "sha256", CancellationToken.None);

        first!.Value.Value.Should().Be("sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)));
        second.Should().Be(first);
        realm.Fingerprints.Count.Should().Be(1, "one observation records one row");
        realm.Fingerprints.Hits.Should().Be(1, "the second answer must not re-hash");

        // The same file asked for in another currency is a different row, never a reused digest.
        var sha1 = await realm.FingerprintAsync("mods/a.jar", "sha1", CancellationToken.None);
        sha1!.Value.Value.Should().Be("sha1:" + Convert.ToHexStringLower(SHA1.HashData(bytes)));
        realm.Fingerprints.Hits.Should().Be(1, "sha1 was never recorded for this file");
    }

    [Fact]
    public async Task ARewriteIsNeverAnsweredFromAStaleRecord()
    {
        var realm = Open();
        Write("mods/b.jar", Bytes("first"));
        var first = await realm.FingerprintAsync("mods/b.jar", "sha256", CancellationToken.None);

        // A longer file changes the length the record carries, so the guard rejects it.
        Write("mods/b.jar", Bytes("second, longer"));
        var afterLength = await realm.FingerprintAsync(
            "mods/b.jar", "sha256", CancellationToken.None);
        afterLength.Should().NotBe(first);
        realm.Fingerprints.Hits.Should().Be(0);

        // The same length with a moved timestamp must also miss: the metadata is the boundary, not
        // the length alone. The bytes are unchanged, so only the record guard can tell.
        File.SetLastWriteTimeUtc(
            Path.Combine(_world, "mods", "b.jar"),
            new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var afterStamp = await realm.FingerprintAsync(
            "mods/b.jar", "sha256", CancellationToken.None);
        afterStamp.Should().Be(afterLength);
        realm.Fingerprints.Hits.Should().Be(0, "a moved timestamp forces a re-hash");
    }

    [Fact]
    public async Task ACommitDropsTheRecord()
    {
        var realm = Open();
        Write("mods/c.jar", Bytes("old bytes"));
        await realm.FingerprintAsync("mods/c.jar", "sha256", CancellationToken.None);
        realm.Fingerprints.Count.Should().Be(1);

        var replacement = Bytes("the realm just wrote these bytes");
        var promise = new Fingerprint("sha256:" + Convert.ToHexStringLower(SHA256.HashData(replacement)));
        var step = new StepId("commit-c");
        await realm.StageAsync(step, replacement, CancellationToken.None);
        await realm.CommitAsync(step, "mods/c.jar", promise, CancellationToken.None);

        realm.Fingerprints.Count.Should().Be(0, "a commit owns the target and drops its record");
        var observed = await realm.FingerprintAsync("mods/c.jar", "sha256", CancellationToken.None);
        observed.Should().Be(promise);
        realm.Fingerprints.Hits.Should().Be(0, "the post-check hashes the bytes the realm wrote");
    }

    [Fact]
    public async Task ADeleteDropsTheRecord()
    {
        var realm = Open();
        Write("mods/d.jar", Bytes("delete me"));
        await realm.FingerprintAsync("mods/d.jar", "sha256", CancellationToken.None);
        realm.Fingerprints.Count.Should().Be(1);

        using var capability = await GrantAsync("mods/d.jar", "delete-d");
        await realm.DeleteAsync(
            capability, new StepId("delete-d"), "mods/d.jar", CancellationToken.None);

        realm.Fingerprints.Count.Should().Be(0);
        (await realm.FingerprintAsync("mods/d.jar", "sha256", CancellationToken.None))
            .Should().BeNull();
    }

    [Fact]
    public async Task ANewRealmOverTheSameDirectoriesReusesThePersistedRow()
    {
        var realm = Open();
        Write("mods/e.jar", Bytes("persisted across sessions"));
        var first = await realm.FingerprintAsync("mods/e.jar", "sha256", CancellationToken.None);
        await realm.Fingerprints.FlushAsync();

        var reopened = Open();
        var second = await reopened.FingerprintAsync(
            "mods/e.jar", "sha256", CancellationToken.None);

        second.Should().Be(first);
        reopened.Fingerprints.Hits.Should().Be(1, "the row survived the realm and was loaded");
    }

    [Fact]
    public async Task AMissingFileIsNullEvenWithAStaleRow()
    {
        var realm = Open();
        var path = Write("mods/f.jar", Bytes("about to vanish"));
        await realm.FingerprintAsync("mods/f.jar", "sha256", CancellationToken.None);
        realm.Fingerprints.Count.Should().Be(1, "the row outlives the file it describes");

        File.Delete(path);

        (await realm.FingerprintAsync("mods/f.jar", "sha256", CancellationToken.None))
            .Should().BeNull("an absent file is never answered from a record");
        realm.Fingerprints.Hits.Should().Be(0);
    }

    [Fact]
    public async Task ACorruptLedgerDegradesToAFullHash()
    {
        var probe = Open();
        File.WriteAllText(probe.Fingerprints.LedgerPath, "{ this is not a ledger");
        Write("mods/g.jar", Bytes("still hashable"));

        var realm = Open();
        var observed = await realm.FingerprintAsync("mods/g.jar", "sha256", CancellationToken.None);

        observed!.Value.Value.Should().Be(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Bytes("still hashable"))));
        realm.Fingerprints.Hits.Should().Be(0, "a corrupt ledger is a miss, never a refusal");
    }

    [Fact]
    public async Task TheLedgerIsBounded()
    {
        var directory = Path.Combine(_root, "bounded");
        var ledger = new FingerprintLedger(directory, "/somewhere/world", maxRows: 8);
        var digest = new string('a', 64);

        for (var index = 0; index < 40; index++)
        {
            ledger.Record(
                $"mods/file-{index}.jar", "sha256",
                new FileStamp(index, index + 1, index + 1), digest);
        }

        ledger.Count.Should().BeLessThanOrEqualTo(8, "a hostile tree cannot grow the ledger");

        await ledger.FlushAsync();
        var reloaded = new FingerprintLedger(directory, "/somewhere/world", maxRows: 8);
        reloaded.Count.Should().BeLessThanOrEqualTo(8, "the persisted snapshot is bounded too");
    }

    private LocalRealm Open() =>
        new(_world, _stage, _store, projections: _projections);

    private string Write(string target, byte[] bytes)
    {
        var path = Path.Combine(_world, target.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    private static Task<ICapability> GrantAsync(string target, string stepId) =>
        new CapabilityBroker(
                new Dictionary<string, IReadOnlyList<string>> { [EffectKinds.FileSystem] = [target] })
            .IssueAsync(
                new StepEnvelope(
                    new StepId(stepId),
                    [new Effect(EffectKinds.FileDelete, target, Write: true)],
                    Reversibility.Compensable, Interruptible: true,
                    new Payload("test/fingerprint@1", default)),
                CancellationToken.None);
}
