using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The store is where "two instances of a game cost one copy of a library" stops being a
/// benchmark and becomes behaviour: content is admitted once, put in place by the best share the
/// filesystem actually offers, and reported as what it got rather than what was hoped for.</summary>
public class ContentStoreTests : IAsyncLifetime
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-store-{Guid.NewGuid():N}");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        Unseal(_root);
        TestDirectory.Delete(_root);
        return Task.CompletedTask;
    }

    private LocalRealm Realm(MaterializationPolicy? policy = null) => new(
        Path.Combine(_root, "world"), Path.Combine(_root, "stage"), Path.Combine(_root, "store"),
        materialization: policy);

    private static ICapability Grant(params string[] targets) =>
        new CapabilityBroker(
                new Dictionary<string, IReadOnlyList<string>> { ["fs"] = targets })
            .IssueAsync(
                new StepEnvelope(
                    new StepId("s"),
                    targets.Select(t => new Effect("fs", t, Write: true)).ToList(),
                    Reversibility.Compensable, Interruptible: true,
                    new Payload("test/write@1", default)),
                CancellationToken.None)
            .GetAwaiter().GetResult();

    [Fact]
    public async Task IdenticalContentIsHeldOnce()
    {
        var realm = Realm();
        using var handle = Grant("a.bin", "b.bin");
        var content = Encoding.UTF8.GetBytes("the same forty-two bytes, twice over ......");

        await realm.WriteAsync(
            handle, new StepId("s1"), "a.bin", content, promised: null, CancellationToken.None);
        await realm.WriteAsync(
            handle, new StepId("s2"), "b.bin", content, promised: null, CancellationToken.None);

        Blobs().Should().HaveCount(1,
            "deduplication is the store's whole point; two targets of one content are one blob");
        File.ReadAllBytes(Path.Combine(_root, "world", "a.bin")).Should().Equal(content);
        File.ReadAllBytes(Path.Combine(_root, "world", "b.bin")).Should().Equal(content);
    }

    [Fact]
    public async Task AStagedFormDoesNotSurviveACommit()
    {
        var realm = Realm();
        using var handle = Grant("a.bin");

        await realm.WriteAsync(
            handle, new StepId("s1"), "a.bin", Encoding.UTF8.GetBytes("one"), promised: null,
            CancellationToken.None);

        (await realm.HasStagedAsync(new StepId("s1"), CancellationToken.None)).Should().BeFalse(
            "admission consumes the staged form, so recovery never has to guess whether it was used");
        Directory.GetFiles(Path.Combine(_root, "stage")).Should().BeEmpty();
    }

    [Fact]
    public async Task TheReportedMaterializationIsTheOneThatHappened()
    {
        var realm = Realm();
        var store = realm.Store;
        var id = await Admit(store, "clone me");

        var how = store.Materialize(id, Path.Combine(_root, "world", "cloned.bin"),
            MaterializationPolicy.Default.Within(realm.Features));

        how.Should().Be(
            realm.Features.Reflink ? Materialization.Reflink : Materialization.Copy,
            "a realm that cannot clone must say Copy; a nominal Reflink would make every " +
            "deduplication figure a lie");

        var independent = store.Materialize(id, Path.Combine(_root, "world", "copied.bin"),
            MaterializationPolicy.Independent);
        independent.Should().Be(Materialization.Copy, "a policy that forbids sharing gets none");
        File.ReadAllBytes(Path.Combine(_root, "world", "copied.bin")).Should()
            .Equal(Encoding.UTF8.GetBytes("clone me"), "degrading must not cost correctness");
    }

    [Fact]
    public async Task ASharedTargetIsTheSameFileAndAnIndependentOneIsNot()
    {
        var realm = Realm();
        var store = realm.Store;
        var id = await Admit(store, "shared bytes");
        var shared = Path.Combine(_root, "world", "shared.bin");
        var independent = Path.Combine(_root, "world", "independent.bin");

        var how = store.Materialize(
            id, shared, MaterializationPolicy.ImmutableTargets.Within(realm.Features));
        store.Materialize(id, independent, MaterializationPolicy.Independent);

        if (how is Materialization.Hardlink)
            Inode(shared).Should().Be(Inode(store.PathOf(id)),
                "Hardlink is a claim about identity: one inode, so a second instance of a game " +
                "costs nothing for the content it shares");

        Inode(independent).Should().NotBe(Inode(store.PathOf(id)),
            "Copy is a claim too - independent bytes, safe to write through");
    }

    [Fact]
    public async Task AdmittedContentIsReadOnly()
    {
        var realm = Realm();
        var id = await Admit(realm.Store, "immutable");

        var overwrite = () => File.WriteAllBytes(realm.Store.PathOf(id), new byte[] { 0 });

        overwrite.Should().Throw<UnauthorizedAccessException>(
            "an address that stops naming its content is worse than a cache miss, and a hardlinked " +
            "target would otherwise be a writable handle on shared bytes");
    }

    [Fact]
    public async Task ARewriteReplacesTheTargetAndKeepsTheOldContentAddressable()
    {
        var realm = Realm();
        using var handle = Grant("a.bin");
        var before = Encoding.UTF8.GetBytes("first");
        var after = Encoding.UTF8.GetBytes("second");

        await realm.WriteAsync(
            handle, new StepId("s1"), "a.bin", before, promised: null, CancellationToken.None);
        await realm.WriteAsync(
            handle, new StepId("s2"), "a.bin", after, promised: null, CancellationToken.None);

        File.ReadAllBytes(Path.Combine(_root, "world", "a.bin")).Should().Equal(after);
        Blobs().Should().HaveCount(2,
            "the superseded content stays addressable, which is what makes going back a " +
            "materialization rather than a download");
        Directory.GetFiles(Path.Combine(_root, "world")).Should()
            .OnlyContain(f => !f.EndsWith(".re-pending", StringComparison.Ordinal),
                "the world holds no half-finished materialization");
    }

    [Fact]
    public async Task AFingerprintIsAnsweredInTheCurrencyItWasAskedFor()
    {
        var realm = Realm();
        using var handle = Grant("a.bin");
        var content = Encoding.UTF8.GetBytes("published elsewhere");
        await realm.WriteAsync(
            handle, new StepId("s1"), "a.bin", content, promised: null, CancellationToken.None);

        var asSha1 = await realm.FingerprintAsync("a.bin", "sha1", CancellationToken.None);
        var asSha256 = await realm.FingerprintAsync("a.bin", "sha256", CancellationToken.None);
        var byDefault = await realm.FingerprintAsync("a.bin", null, CancellationToken.None);

        asSha1!.Value.Value.Should().Be(
            $"sha1:{Convert.ToHexStringLower(SHA1.HashData(content))}",
            "a promise made from a publisher's sha1 must be verifiable without re-publishing it");
        asSha256!.Value.Value.Should().Be($"sha256:{Convert.ToHexStringLower(SHA256.HashData(content))}");
        byDefault.Should().Be(asSha256, "the realm's own currency when nothing else is asked");

        var unknown = async () =>
            await realm.FingerprintAsync("a.bin", "crc32", CancellationToken.None);
        await unknown.Should().ThrowAsync<CapabilityRefusedException>(
            "answering in another algorithm would report corruption where there is none");
    }

    [Theory]
    [InlineData("sha1:0000000000000000000000000000000000000000", true)]
    [InlineData("sha256:" + "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("sha1:../../etc/passwd", false)]
    [InlineData("sha1:0000000000000000000000000000000000000000/x", false)]
    [InlineData("sha1:0000000000000000000000000000000000000ABC", false)] // upper case is a second name
    [InlineData("sha1:000", false)]
    [InlineData("crc32:00000000", false)]
    [InlineData("0123456789abcdef0123456789abcdef01234567", false)] // no algorithm, no address
    [InlineData(":0000000000000000000000000000000000000000", false)]
    [InlineData("sha1:", false)]
    public void ADigestFromOutsideIsRefusedUnlessItIsAnAddress(string token, bool valid) =>
        BlobId.TryParse(token, out _).Should().Be(valid,
            "a digest out of a manifest is untrusted input that becomes a file name, so the " +
            "alphabet and the length are the boundary, not a formality");

    [Fact]
    public void BlobIdConstructorRefusesUnconfinedComponents()
    {
        var traversal = () => new BlobId("sha1", "../../etc/passwd");
        var algorithm = () => new BlobId("../sha1", new string('0', 40));

        traversal.Should().Throw<ArgumentException>();
        algorithm.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task ExistingCorruptBlobIsRefusedInsteadOfTrusted()
    {
        var store = Realm().Store;
        var content = Encoding.UTF8.GetBytes("expected");
        var id = new BlobId("sha256", Convert.ToHexStringLower(SHA256.HashData(content)));
        var blob = store.PathOf(id);
        Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
        await File.WriteAllTextAsync(blob, "corrupt");
        var staged = Path.Combine(_root, "candidate.bin");
        await File.WriteAllBytesAsync(staged, content);

        var admit = async () => await store.AdmitAsync(staged, "sha256", CancellationToken.None);

        await admit.Should().ThrowAsync<IOException>().WithMessage("*refusing corrupted content*");
        File.Exists(staged).Should().BeTrue("the caller's candidate was not admitted");
    }

    [Fact]
    public async Task BlobAdmissionLimitRefusesBeforeHashingOrMoving()
    {
        var store = new ContentStore(Path.Combine(_root, "limited"), maxBlobBytes: 3);
        var staged = Path.Combine(_root, "large.bin");
        await File.WriteAllBytesAsync(staged, new byte[] { 1, 2, 3, 4 });

        var admit = async () => await store.AdmitAsync(staged, "sha256", CancellationToken.None);

        await admit.Should().ThrowAsync<IOException>().WithMessage("*admission limit*");
        File.Exists(staged).Should().BeTrue();
        Directory.EnumerateFiles(store.Root, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task EnumerateReportsEveryAdmittedBlobAndNothingElse()
    {
        var store = Realm().Store;
        var one = await Admit(store, "first blob");
        var two = await Admit(store, "second blob");
        // A stray that is not a blob address must never be reported: a collector reasons only about
        // content it can name, so a half-written pending file is invisible here.
        var stray = Path.Combine(store.PathOf(one) + ".re-pending");
        await File.WriteAllTextAsync(stray, "not a blob");

        var enumerated = store.Enumerate().ToHashSet();

        enumerated.Should().BeEquivalentTo(new[] { one, two });
    }

    [Fact]
    public async Task CollectRemovesExactlyOneBlobAndIsIdempotent()
    {
        var store = Realm().Store;
        var kept = await Admit(store, "keep me");
        var swept = await Admit(store, "sweep me");

        store.Collect(swept).Should().BeTrue("a held blob is removed and reported as removed");
        store.Has(swept).Should().BeFalse();
        store.Has(kept).Should().BeTrue("collect removes the address it was given and no other");
        store.Collect(swept).Should().BeFalse(
            "a second collection of a gone blob is a no-op, so a re-run after a partial sweep is safe");
    }

    [Fact]
    public async Task CollectDeletesASealedReadOnlyBlob()
    {
        var store = Realm().Store;
        var id = await Admit(store, "sealed content");
        // Admission seals a blob read-only; collect must lift that seal to delete, exactly as a
        // reachability sweep depends on.
        store.Has(id).Should().BeTrue();

        store.Collect(id).Should().BeTrue();

        store.Has(id).Should().BeFalse("a sealed blob is still collectable");
    }

    [Fact]
    public async Task EquivalentBytesUnderTwoAlgorithmsCostOneCopy()
    {
        var realm = Realm();
        var store = realm.Store;
        var content = Encoding.UTF8.GetBytes("same bytes, two digest currencies, over and over ...");

        // One source promises sha1, another sha256 - the store keeps each publisher's currency as a
        // distinct address, but the bytes behind them are one.
        var underSha1 = await AdmitAs(store, content, "sha1");
        var underSha256 = await AdmitAs(store, content, "sha256");

        underSha1.Algorithm.Should().Be("sha1");
        underSha256.Algorithm.Should().Be("sha256");
        store.Has(underSha1).Should().BeTrue();
        store.Has(underSha256).Should().BeTrue();

        // Either address hands back the one content, whether the second was shared or copied.
        var out256 = Path.Combine(_root, "world", "out256.bin");
        store.Materialize(underSha256, out256, MaterializationPolicy.Independent);
        File.ReadAllBytes(out256).Should().Equal(content);

        // Where the filesystem admits hard links, the second currency is the same inode: one copy of
        // the bytes, two addresses. Where it does not, an honest independent copy is stored instead.
        if (realm.Features.Hardlink)
            Inode(store.PathOf(underSha256)).Should().Be(Inode(store.PathOf(underSha1)),
                "cross-algorithm equivalence must share the bytes, not store them twice");
    }

    private static async Task<BlobId> Admit(ContentStore store, string content)
    {
        var path = Path.Combine(store.Root, "..", $"admit-{Guid.NewGuid():N}");
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(content));
        return await store.AdmitAsync(path, "sha256", CancellationToken.None);
    }

    private async Task<BlobId> AdmitAs(ContentStore store, byte[] content, string algorithm)
    {
        var path = Path.Combine(_root, $"admit-{Guid.NewGuid():N}");
        await File.WriteAllBytesAsync(path, content);
        return await store.AdmitAsync(path, algorithm, CancellationToken.None);
    }

    private IEnumerable<string> Blobs() => Directory
        .EnumerateFiles(Path.Combine(_root, "store"), "*", SearchOption.AllDirectories);

    /// <summary>The inode, because sharing is a claim about identity and nothing in the BCL exposes
    /// one; null where the question has no answer.</summary>
    private static string? Inode(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var handle = File.OpenHandle(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var info)
                ? $"{info.VolumeSerialNumber}:{info.FileIndexHigh:x8}{info.FileIndexLow:x8}"
                : null;
        }

        using var stat = Process.Start(new ProcessStartInfo("stat", $"-c %i \"{path}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var value = stat.StandardOutput.ReadToEnd().Trim();
        stat.WaitForExit(2000);
        return stat.ExitCode == 0 ? value : null;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [System.Runtime.InteropServices.DllImport(
        "kernel32.dll", SetLastError = true)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(
        System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern bool GetFileInformationByHandle(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        out ByHandleFileInformation information);

    /// <summary>Sealed blobs are read-only, and a read-only tree does not delete on Windows.</summary>
    private static void Unseal(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            try
            {
                if (OperatingSystem.IsWindows())
                    File.SetAttributes(file, FileAttributes.Normal);
                else
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A file that will not unseal will fail the delete loudly; nothing to add here.
            }
    }
}
