using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.Kernel.Tests;

/// <summary>The store writes through descriptors opened with <c>O_NOFOLLOW</c>, and every
/// publication gets a fresh random name created exclusively. A link planted at the old fixed
/// pending name, at a fan-out directory, or swapped in while materialization runs must therefore
/// fail or publish into the already-open directory — never touch the link's target.</summary>
public sealed class ContentStoreConfinementTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-store-confine-{Guid.NewGuid():N}");

    public ContentStoreConfinementTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }


    [Fact]
    public async Task ASymlinkedAdmissionSourceIsRefusedBeforeItIsRead()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var storeRoot = Path.Combine(_root, "store");
        var outside = Path.Combine(_root, "outside.bin");
        await File.WriteAllTextAsync(outside, "not admitted");
        var source = Path.Combine(_root, "source.bin");
        File.CreateSymbolicLink(source, outside);
        var store = new ContentStore(storeRoot);

        var admit = () => store.AdmitAsync(source, "sha256", CancellationToken.None);

        await admit.Should().ThrowAsync<IOException>();
        File.ReadAllText(outside).Should().Be("not admitted");
        Directory.EnumerateFiles(storeRoot, "*", SearchOption.AllDirectories)
            .Should().BeEmpty();
    }

    [Fact]
    public async Task AFanoutSymlinkIsRefusedInsteadOfReadOrWrittenThrough()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var storeRoot = Path.Combine(_root, "store");
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        var content = Encoding.UTF8.GetBytes("bytes behind a replaced fan-out");
        var store = new ContentStore(storeRoot);
        var id = await AdmitAsync(store, content);
        var fanout = Path.Combine(storeRoot, id.Algorithm, id.Hex[..2]);
        var parked = fanout + ".parked";
        Directory.Move(fanout, parked);
        Directory.CreateSymbolicLink(fanout, outside);
        File.WriteAllText(Path.Combine(outside, id.Hex), "outside bytes");

        var target = Path.Combine(_root, "world", "placed.bin");
        var materialize = () => store.Materialize(
            id, target, MaterializationPolicy.Independent);

        materialize.Should().Throw<IOException>(
            "a replaced fan-out is not the address the store admitted");
        store.Has(id).Should().BeFalse("the address now names a link, not a regular blob");
        File.ReadAllText(Path.Combine(outside, id.Hex)).Should().Be("outside bytes");
        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public async Task APlantedPendingSymlinkIsNeverFollowed()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var storeRoot = Path.Combine(_root, "store");
        var store = new ContentStore(storeRoot);
        var content = Encoding.UTF8.GetBytes("a fixed pending name is not a contract");
        var id = await AdmitAsync(store, content);
        var target = Path.Combine(_root, "world", "placed.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var outside = Path.Combine(_root, "outside.txt");
        File.WriteAllText(outside, "keep");
        File.CreateSymbolicLink(target + ".re-pending", outside);

        store.Materialize(id, target, MaterializationPolicy.Independent);

        File.ReadAllText(outside).Should().Be("keep");
        File.ReadAllBytes(target).Should().Equal(content);
        File.Exists(target + ".re-pending").Should().BeTrue(
            "the planted entry is unrelated to the random pending name and is left alone");
    }

    [Fact]
    public async Task ASwappedTargetParentCannotRedirectMaterialization()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var storeRoot = Path.Combine(_root, "store");
        var store = new ContentStore(storeRoot);
        var content = Encoding.UTF8.GetBytes("parent swap during publication");
        var id = await AdmitAsync(store, content);
        var world = Path.Combine(_root, "world");
        var parked = Path.Combine(_root, "world.parked");
        var outside = Path.Combine(_root, "outside");
        var target = Path.Combine(world, "placed.bin");
        Directory.CreateDirectory(world);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep"), "keep");

        using var stop = new CancellationTokenSource();
        var swapper = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    Directory.Move(world, parked);
                    Directory.CreateSymbolicLink(world, outside);
                    File.Delete(world);
                    Directory.Move(parked, world);
                }
                catch (Exception exception)
                    when (exception is IOException or UnauthorizedAccessException)
                {
                    // The materializer may hold the directory; the next iteration tries again.
                }
            }
        });

        for (var attempt = 0; attempt < 200; attempt++)
        {
            try
            {
                store.Materialize(id, target, MaterializationPolicy.Independent);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                // A swapped parent is refused; that is the contract.
            }
        }

        stop.Cancel();
        await swapper;

        File.Exists(Path.Combine(outside, "keep")).Should().BeTrue(
            "the sentinel directory is only a redirect target, never a write destination");
        File.Exists(Path.Combine(outside, "placed.bin")).Should().BeFalse(
            "a parent swapped for a symlink after the check must fail the no-follow open");
    }

    [Fact]
    public async Task AMaterializationWhileTheTargetParentIsALinkIsRefused()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var storeRoot = Path.Combine(_root, "store");
        var store = new ContentStore(storeRoot);
        var id = await AdmitAsync(store, Encoding.UTF8.GetBytes("deterministic parent link"));
        var world = Path.Combine(_root, "world");
        var parked = Path.Combine(_root, "world.parked");
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(world);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep"), "keep");
        Directory.Move(world, parked);
        Directory.CreateSymbolicLink(world, outside);

        var materialize = () => store.Materialize(
            id, Path.Combine(world, "placed.bin"), MaterializationPolicy.Independent);

        materialize.Should().Throw<IOException>();
        File.Exists(Path.Combine(outside, "placed.bin")).Should().BeFalse();
        File.ReadAllText(Path.Combine(outside, "keep")).Should().Be("keep");
    }

    [Fact]
    public async Task AnAdmissionFanoutSymlinkRefusesBeforeConsumingTheSource()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var storeRoot = Path.Combine(_root, "store");
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(Path.Combine(storeRoot, "sha256"));
        Directory.CreateDirectory(outside);
        var content = Encoding.UTF8.GetBytes("admission through a replaced fan-out");
        var hex = Convert.ToHexStringLower(SHA256.HashData(content));
        Directory.CreateSymbolicLink(
            Path.Combine(storeRoot, "sha256", hex[..2]), outside);
        var source = Path.Combine(_root, "source.bin");
        await File.WriteAllBytesAsync(source, content);
        var store = new ContentStore(storeRoot);

        var admit = () => store.AdmitAsync(source, "sha256", CancellationToken.None);

        await admit.Should().ThrowAsync<IOException>();
        File.Exists(source).Should().BeTrue(
            "a refused placement gives the caller its file back rather than consuming it");
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty(
            "the symlinked fan-out is not a place admission may write");
    }

    [Fact]
    public async Task CollectNeverDeletesThroughASymlinkedFanout()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var storeRoot = Path.Combine(_root, "store");
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        var store = new ContentStore(storeRoot);
        var id = await AdmitAsync(store, Encoding.UTF8.GetBytes("collect must stay in the store"));
        var fanout = Path.Combine(storeRoot, id.Algorithm, id.Hex[..2]);
        Directory.Move(fanout, fanout + ".parked");
        Directory.CreateSymbolicLink(fanout, outside);
        var outsideBlob = Path.Combine(outside, id.Hex);
        File.WriteAllText(outsideBlob, "not a store blob");

        store.Collect(id).Should().BeFalse("the link is not an address the store may collect");
        File.ReadAllText(outsideBlob).Should().Be("not a store blob");
    }

    private static async Task<BlobId> AdmitAsync(ContentStore store, byte[] content)
    {
        var source = Path.Combine(
            Path.GetTempPath(), $"re-store-admit-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(source, content);
        try
        {
            return await store.AdmitAsync(source, "sha256", CancellationToken.None);
        }
        finally
        {
            try { File.Delete(source); } catch (IOException) { }
        }
    }
}
