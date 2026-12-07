using System.Text;
using FluentAssertions;

namespace Re.Kernel.Tests;

/// <summary>A store with more than one root is still one content-addressed address space: lookup
/// reads the first root that holds a blob, the audit counts a duplicated address once, and
/// admission picks a root without ever publishing a partial blob.</summary>
public class ContentStoreMultiRootTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-store-roots-{Guid.NewGuid():N}");

    private readonly string _source =
        Path.Combine(Path.GetTempPath(), $"re-store-roots-src-{Guid.NewGuid():N}");

    public ContentStoreMultiRootTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_source);
    }

    private string Primary => Path.Combine(_root, "primary");

    private string Secondary => Path.Combine(_root, "secondary");

    public void Dispose()
    {
        Unseal(_root);
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
        if (Directory.Exists(_source))
            Directory.Delete(_source, recursive: true);
    }

    [Fact]
    public async Task Content_in_a_secondary_root_is_found_materialized_and_collected()
    {
        var content = Encoding.UTF8.GetBytes("content that lives only in the second root");
        var secondary = new ContentStore(Secondary);
        var id = await AdmitAsync(secondary, content);
        var store = new ContentStore([Primary, Secondary]);

        Directory.Exists(Primary).Should().BeTrue("the constructor still creates the primary root");
        store.Roots.Should().Equal(Primary, Secondary);
        store.Has(id).Should().BeTrue("lookup reaches every configured root");
        store.PathOf(id).Should().Be(
            secondary.PathOf(id), "the first root that holds the blob answers the path");
        store.Usage().BlobCount.Should().Be(1);
        (await store.VerifyAsync(includeStrays: false, CancellationToken.None))
            .Checked.Should().Be(1);

        var target = Path.Combine(_root, "world", "from-secondary.bin");
        store.Materialize(id, target, MaterializationPolicy.Independent);
        File.ReadAllBytes(target).Should().Equal(content);

        store.Collect(id).Should().BeTrue();
        store.Has(id).Should().BeFalse();
        File.Exists(secondary.PathOf(id)).Should().BeFalse(
            "collect removes every copy of the requested address");
    }

    [Fact]
    public async Task A_blob_held_by_two_roots_is_counted_and_verified_once()
    {
        var content = Encoding.UTF8.GetBytes("one address, two copies on disk");
        var primary = new ContentStore(Primary);
        var secondary = new ContentStore(Secondary);
        var first = await AdmitAsync(primary, content);
        var second = await AdmitAsync(secondary, content);
        second.Should().Be(first);

        var store = new ContentStore([Primary, Secondary]);

        store.Enumerate().Should().ContainSingle().Which.Should().Be(first);
        var usage = store.Usage();
        usage.BlobCount.Should().Be(1);
        usage.TotalBytes.Should().Be(content.LongLength);

        var verification = await store.VerifyAsync(includeStrays: false, CancellationToken.None);
        verification.Checked.Should().Be(1);
        verification.Healthy.Should().BeTrue();

        store.Collect(first).Should().BeTrue();
        File.Exists(primary.PathOf(first)).Should().BeFalse();
        File.Exists(secondary.PathOf(first)).Should().BeFalse();
    }

    [Fact]
    public async Task Usage_and_verify_walk_every_root()
    {
        var primaryBytes = Encoding.UTF8.GetBytes("primary root content");
        var secondaryBytes = Encoding.UTF8.GetBytes("secondary root content, a little longer");
        var primary = new ContentStore(Primary);
        var secondary = new ContentStore(Secondary);
        await AdmitAsync(primary, primaryBytes);
        await AdmitAsync(secondary, secondaryBytes);

        var store = new ContentStore([Primary, Secondary]);

        var usage = store.Usage();
        usage.BlobCount.Should().Be(2);
        usage.TotalBytes.Should().Be(primaryBytes.LongLength + secondaryBytes.LongLength);

        var verification = await store.VerifyAsync(includeStrays: false, CancellationToken.None);
        verification.Checked.Should().Be(2);
        verification.Corrupt.Should().BeEmpty();
    }

    [Fact]
    public async Task Read_only_inspection_does_not_create_absent_roots()
    {
        var absentPrimary = Path.Combine(_root, "absent-primary");
        var absentSecondary = Path.Combine(_root, "absent-secondary");
        var store = ContentStore.OpenExisting([absentPrimary, absentSecondary]);

        var usage = store.Usage();
        usage.BlobCount.Should().Be(0);
        usage.TotalBytes.Should().Be(0);

        var verification = await store.VerifyAsync(includeStrays: true, CancellationToken.None);
        verification.Checked.Should().Be(0);
        verification.Strays.Should().BeEmpty();

        Directory.Exists(absentPrimary).Should().BeFalse();
        Directory.Exists(absentSecondary).Should().BeFalse();
    }

    [Fact]
    public async Task Admission_lands_in_one_configured_root_and_reads_back_through_the_store()
    {
        var content = Encoding.UTF8.GetBytes("placed once, found anywhere");
        var store = new ContentStore([Primary, Secondary]);
        var incoming = Path.Combine(_source, "incoming.bin");
        await File.WriteAllBytesAsync(incoming, content);

        var id = await store.AdmitAsync(incoming, "sha256", CancellationToken.None);

        File.Exists(incoming).Should().BeFalse("admission consumes the caller's file");
        store.Has(id).Should().BeTrue();
        var copies = new[]
        {
            BlobPath(Primary, id),
            BlobPath(Secondary, id),
        };
        copies.Count(File.Exists).Should().Be(1,
            "admission places the blob in exactly one configured root");

        var target = Path.Combine(_root, "world", "admitted.bin");
        store.Materialize(id, target, MaterializationPolicy.Independent);
        File.ReadAllBytes(target).Should().Equal(content);
    }

    [Fact]
    public async Task Admission_recognizes_content_already_in_a_secondary_root()
    {
        var content = Encoding.UTF8.GetBytes("already held by the second root");
        var secondary = new ContentStore(Secondary);
        var id = await AdmitAsync(secondary, content);
        var store = new ContentStore([Primary, Secondary]);
        var incoming = Path.Combine(_source, "duplicate.bin");
        await File.WriteAllBytesAsync(incoming, content);

        var admitted = await store.AdmitAsync(incoming, "sha256", CancellationToken.None);

        admitted.Should().Be(id);
        File.Exists(incoming).Should().BeFalse("the incoming file is consumed by the duplicate");
        File.Exists(BlobPath(Primary, id)).Should().BeFalse(
            "a blob already held elsewhere is not copied into the primary");
        File.Exists(BlobPath(Secondary, id)).Should().BeTrue();
    }

    [Fact]
    public void Workspace_orders_the_primary_before_additional_roots()
    {
        var workspace = new KernelWorkspace(Path.Combine(_root, "workspace"));
        workspace = workspace with
        {
            AdditionalStoreRoots = [Secondary, workspace.Store, "  ", Secondary],
        };

        workspace.StoreRoots.Should().Equal(workspace.Store, Secondary);
    }

    [Fact]
    public void Store_root_parsing_reads_an_os_path_list_once()
    {
        var value = string.Join(
            Path.PathSeparator, string.Empty, "  ", Primary, $" {Primary} ", Secondary, string.Empty);

        var roots = KernelWorkspace.ParseStoreRoots(value);

        roots.Should().Equal(Primary, Secondary);
        KernelWorkspace.ParseStoreRoots(null).Should().BeEmpty();
        KernelWorkspace.ParseStoreRoots("  ").Should().BeEmpty();
    }

    [Fact]
    public void A_realm_shares_the_workspaces_ordered_store_roots()
    {
        var workspace = new KernelWorkspace(Path.Combine(_root, "workspace"));
        workspace = workspace with { AdditionalStoreRoots = [Secondary] };

        var realm = new LocalRealm(
            Path.Combine(_root, "world"), Path.Combine(_root, "stage"), workspace.Store,
            storeRoots: workspace.StoreRoots);

        realm.Store.Roots.Should().Equal(workspace.Store, Secondary);
    }

    private async Task<BlobId> AdmitAsync(ContentStore store, byte[] content)
    {
        var file = Path.Combine(_source, $"{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(file, content);
        return await store.AdmitAsync(file, "sha256", CancellationToken.None);
    }

    private static string BlobPath(string root, BlobId id) =>
        Path.Combine(root, id.Algorithm, id.Hex[..2], id.Hex);

    private static void Unseal(string path)
    {
        if (!Directory.Exists(path))
        {
            UnsealFile(path);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            UnsealFile(file);
    }

    private static void UnsealFile(string file)
    {
        if (!File.Exists(file))
            return;
        if (OperatingSystem.IsWindows())
            File.SetAttributes(file, FileAttributes.Normal);
        else
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
