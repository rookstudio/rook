using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The third source family: bytes a person already holds in a local archive enter a realm
/// the same way any bytes do - bounded to an exact size, demanded through a handle, and refused when
/// the entry is missing or a different length than was declared. It is how a modpack's overrides,
/// which have no published address to fetch, still cross the boundary under the same rules.</summary>
public sealed class LocalArchiveFetchTests : IDisposable
{
    private const string File = "file";
    private const string Entry = "overrides/config/mod.cfg";

    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("a config a person already holds");

    private readonly string _archive = Path.Combine(
        Path.GetTempPath(), $"re-local-archive-{Guid.NewGuid():n}.zip");

    public LocalArchiveFetchTests() => WriteArchive((Entry, Bytes));

    public void Dispose()
    {
        if (System.IO.File.Exists(_archive))
            System.IO.File.Delete(_archive);
    }

    [Fact]
    public async Task AnEntryIsCopiedExactlyUnderAHandle()
    {
        var fetcher = new LocalArchiveFetcher(_archive);
        using var handle = await Broker().IssueAsync(Step(Entry), CancellationToken.None);
        var sink = new MemoryStream();

        await fetcher.FetchAsync(handle, Source(Entry), sink, CancellationToken.None);

        sink.ToArray().Should().Equal(Bytes);
    }

    [Fact]
    public async Task AMissingEntryIsRefused()
    {
        const string absent = "overrides/config/absent.cfg";
        var fetcher = new LocalArchiveFetcher(_archive);
        using var handle = await Broker().IssueAsync(Step(absent), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(absent), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<IOException>()).WithMessage("*no entry*");
    }

    [Fact]
    public async Task AnEntryOfADifferentSizeIsRefusedBeforeAByteIsCopied()
    {
        var fetcher = new LocalArchiveFetcher(_archive);
        // The handle authorizes the wrong length too, so the refusal is the fetcher's own check
        // against the entry header, not the capability's exact-bytes guard.
        using var handle = await Broker()
            .IssueAsync(Step(Entry, Bytes.LongLength - 1), CancellationToken.None);
        var sink = new MemoryStream();

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Entry, Bytes.LongLength - 1), sink, CancellationToken.None);

        (await fetch.Should().ThrowAsync<IOException>()).WithMessage("*more than*");
        sink.Length.Should().Be(0, "a length mismatch is proven from the header, not the body");
    }

    [Fact]
    public async Task AReadNobodyBoundedIsRefused()
    {
        var fetcher = new LocalArchiveFetcher(_archive);
        using var handle = await Broker().IssueAsync(Step(Entry), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle,
            new Effect(File, Entry, Write: false),
            new MemoryStream(),
            CancellationToken.None);

        (await fetch.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*fetch.unbounded*");
    }

    [Fact]
    public async Task AnAdmittedEntryLandsInTheWorldVerifiedAgainstItsDigest()
    {
        using var world = new ArchiveWorld();
        var fetcher = new LocalArchiveFetcher(_archive);
        var step = Step(Entry);
        using var handle = await Broker().IssueAsync(step, CancellationToken.None);

        await world.Realm.WriteAsync(
            handle, step.Id, Entry, fetcher, Source(Entry),
            new Fingerprint(Sha256(Bytes)), CancellationToken.None);

        System.IO.File.ReadAllBytes(world.At(Entry)).Should().Equal(Bytes,
            "a local archive entry is admitted through the same digest-verified write as any fetch");
    }

    private void WriteArchive(params (string Path, byte[] Content)[] entries)
    {
        using var stream = System.IO.File.Create(_archive);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (path, content) in entries)
        {
            var entry = zip.CreateEntry(path);
            using var writer = entry.Open();
            writer.Write(content);
        }
    }

    private static CapabilityBroker Broker() =>
        new(new Dictionary<string, IReadOnlyList<string>>
        {
            ["fs"] = ["overrides/"],
            [File] = ["overrides/"],
        });

    private static StepEnvelope Step(string entry, long? exactBytes = null) => new(
        new StepId(entry),
        [Source(entry, exactBytes), new Effect("fs", entry, Write: true)],
        Reversibility.Compensable,
        Interruptible: true,
        new Payload("test/admit@1", default));

    private static Effect Source(string entry, long? exactBytes = null) =>
        new(File, entry, Write: false, ExactBytes: exactBytes ?? Bytes.LongLength);

    private static string Sha256(byte[] bytes) =>
        "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    /// <summary>A throwaway realm for asserting an entry reaches the world.</summary>
    private sealed class ArchiveWorld : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), $"re-archive-world-{Guid.NewGuid():n}");

        public ArchiveWorld() => Realm = new LocalRealm(
            Path.Combine(_root, "world"), Path.Combine(_root, "stage"), Path.Combine(_root, "store"));

        public LocalRealm Realm { get; }

        public string At(string target) =>
            Path.Combine(_root, "world", target.Replace('/', Path.DirectorySeparatorChar));

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
