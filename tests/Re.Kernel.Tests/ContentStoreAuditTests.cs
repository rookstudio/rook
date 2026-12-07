using System.Security.Cryptography;
using FluentAssertions;

namespace Re.Kernel.Tests;

/// <summary>The content store's audit answers what it holds and whether every blob still earns its
/// address. It is deliberately read-only: nothing here may create a missing store, rewrite a blob
/// or collect a stray, because inspection and repair are different rights.</summary>
public class ContentStoreAuditTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-store-audit-{Guid.NewGuid():N}");

    private readonly string _source =
        Path.Combine(Path.GetTempPath(), $"re-store-audit-src-{Guid.NewGuid():N}");

    public ContentStoreAuditTests()
    {
        Directory.CreateDirectory(_source);
    }

    public void Dispose()
    {
        Unseal(_root);
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
        Directory.Delete(_source, recursive: true);
    }

    [Fact]
    public async Task Usage_counts_blobs_and_bytes_per_algorithm()
    {
        var store = new ContentStore(Path.Combine(_root, "store"));
        var first = await AdmitAsync(store, "first content");
        var second = await AdmitAsync(store, "second content, a little longer");

        var usage = store.Usage();

        usage.BlobCount.Should().Be(2);
        usage.TotalBytes.Should().Be(first.Bytes + second.Bytes);
        usage.Algorithms.Should().ContainSingle()
            .Which.Should().Be(new ContentStoreAlgorithmUsage(
                "sha256", 2, first.Bytes + second.Bytes));
    }

    [Fact]
    public async Task Verify_detects_a_blob_that_does_not_match_its_address()
    {
        var store = new ContentStore(Path.Combine(_root, "store"));
        var id = (await AdmitAsync(store, "the bytes the address promises")).Id;
        var blob = store.PathOf(id);
        Unseal(blob);
        var replacement = "bytes that no longer name the blob"u8.ToArray();
        await File.WriteAllBytesAsync(blob, replacement);

        var verification = await store.VerifyAsync(includeStrays: false, CancellationToken.None);

        verification.Checked.Should().Be(1);
        verification.Healthy.Should().BeFalse();
        verification.Corrupt.Should().ContainSingle();
        var corrupt = verification.Corrupt[0];
        corrupt.Expected.Should().Be(id.ToString());
        corrupt.Actual.Should().Be(
            $"sha256:{Convert.ToHexStringLower(SHA256.HashData(replacement))}");
        corrupt.Error.Should().BeNull();
        corrupt.Path.Should().Be(
            Path.Combine(id.Algorithm, id.Hex[..2], id.Hex));
        File.ReadAllBytes(blob).Should().Equal(replacement,
            "verification reports corruption; it must not repair or delete the evidence");
    }

    [Fact]
    public async Task Verify_reports_strays_only_when_requested()
    {
        var store = new ContentStore(Path.Combine(_root, "store"));
        await AdmitAsync(store, "a blob that is not a stray");
        var stray = Path.Combine(store.Root, "notes.txt");
        await File.WriteAllTextAsync(stray, "left behind");

        var quiet = await store.VerifyAsync(includeStrays: false, CancellationToken.None);
        quiet.Strays.Should().BeEmpty("the walk only looks for strays when asked");
        quiet.Corrupt.Should().BeEmpty();

        var thorough = await store.VerifyAsync(includeStrays: true, CancellationToken.None);
        thorough.Corrupt.Should().BeEmpty();
        thorough.Strays.Should().Equal("notes.txt");
        File.Exists(stray).Should().BeTrue("a stray is reported, never collected");
    }

    [Fact]
    public async Task Audit_does_not_create_an_absent_store()
    {
        var absent = Path.Combine(_root, "never-created");
        var store = ContentStore.OpenExisting(absent);

        var usage = store.Usage();
        usage.BlobCount.Should().Be(0);
        usage.TotalBytes.Should().Be(0);
        usage.Algorithms.Should().BeEmpty();

        var verification = await store.VerifyAsync(includeStrays: true, CancellationToken.None);
        verification.Checked.Should().Be(0);
        verification.Corrupt.Should().BeEmpty();
        verification.Strays.Should().BeEmpty();

        Directory.Exists(absent).Should().BeFalse(
            "a read-only audit must not bring a missing store into existence");
    }

    private async Task<(BlobId Id, long Bytes)> AdmitAsync(ContentStore store, string content)
    {
        var file = Path.Combine(_source, $"{Guid.NewGuid():N}.bin");
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        await File.WriteAllBytesAsync(file, bytes);
        var id = await store.AdmitAsync(file, "sha256", CancellationToken.None);
        return (id, bytes.LongLength);
    }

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
