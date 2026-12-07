using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Kernel;

namespace Re.Cli.Tests;

/// <summary>The storage surface is the content store's audit without a second source of truth:
/// usage counts the layout, verify re-hashes it, and neither command creates, repairs or deletes
/// what it inspects.</summary>
public sealed class StorageCommandTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-storage-cli-{Guid.NewGuid():N}");

    private readonly string _source =
        Path.Combine(Path.GetTempPath(), $"re-storage-cli-src-{Guid.NewGuid():N}");

    public StorageCommandTests()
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
    public async Task Usage_reports_blobs_bytes_and_algorithms()
    {
        var store = new ContentStore(Path.Combine(_root, "store"));
        var id = await AdmitAsync(store, "twelve bytes");
        var harness = await HarnessAsync(store.Root);

        var run = await harness.RunAsync(["storage", "usage"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Blobs").And.Contain("1")
            .And.Contain("Bytes").And.Contain("sha256");

        var json = await harness.RunAsync(["--json", "storage", "usage"]);
        json.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(json.Written.Trim());
        var payload = document.RootElement.GetProperty("data").GetProperty("payload");
        payload.GetProperty("blobCount").GetInt64().Should().Be(1);
        payload.GetProperty("totalBytes").GetInt64().Should().Be(12);
        payload.GetProperty("algorithms").EnumerateArray().Single()
            .GetProperty("algorithm").GetString().Should().Be(id.Algorithm);
    }

    [Fact]
    public async Task Verify_reports_corruption_as_a_failed_result()
    {
        var store = new ContentStore(Path.Combine(_root, "store"));
        var id = await AdmitAsync(store, "the bytes the address promises");
        var blob = store.PathOf(id);
        Unseal(blob);
        await File.WriteAllTextAsync(blob, "changed");
        var harness = await HarnessAsync(store.Root);

        var run = await harness.RunAsync(["storage", "verify"]);

        run.Exit.Should().Be(1, "a blob that no longer names its content is a failure a script sees");
        run.Written.Should().Contain("Corrupt").And.Contain("expected");
        File.Exists(blob).Should().BeTrue("verify must not delete the evidence it reports");

        var json = await harness.RunAsync(["--json", "storage", "verify"]);
        json.Exit.Should().Be(1);
        using var document = JsonDocument.Parse(json.Written.Trim());
        document.RootElement.GetProperty("status").GetString().Should().Be("Failure");
        var corrupt = document.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("corrupt").EnumerateArray().Single();
        corrupt.GetProperty("expected").GetString().Should().Be(id.ToString());
        corrupt.GetProperty("actual").GetString().Should().Be(
            $"sha256:{Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData("changed"u8))}");
        corrupt.GetProperty("path").GetString().Should().Be(
            Path.Combine(id.Algorithm, id.Hex[..2], id.Hex));
    }

    [Fact]
    public async Task Verify_reports_strays_on_request_and_leaves_them_alone()
    {
        var store = new ContentStore(Path.Combine(_root, "store"));
        await AdmitAsync(store, "a blob");
        var stray = Path.Combine(store.Root, "notes.txt");
        await File.WriteAllTextAsync(stray, "left behind");
        var harness = await HarnessAsync(store.Root);

        var run = await harness.RunAsync(["storage", "verify", "--strays"]);

        run.Exit.Should().Be(0, "a stray is not corruption; it is only reported");
        run.Written.Should().Contain("Stray").And.Contain("notes.txt");
        File.Exists(stray).Should().BeTrue("verification never collects");
    }

    [Fact]
    public async Task An_absent_store_reads_as_zero_without_being_created()
    {
        var absent = Path.Combine(_root, "never-created");
        var harness = await HarnessAsync(absent);

        var usage = await harness.RunAsync(["storage", "usage"]);
        usage.Exit.Should().Be(0);
        usage.Written.Should().Contain("absent").And.Contain("0");

        var verify = await harness.RunAsync(["storage", "verify"]);
        verify.Exit.Should().Be(0);
        verify.Written.Should().Contain("Checked").And.Contain("0");

        Directory.Exists(absent).Should().BeFalse();
    }

    [Fact]
    public async Task Usage_and_verify_audit_every_configured_root()
    {
        var primary = Path.Combine(_root, "store");
        var secondary = Path.Combine(_root, "store-two");
        var first = new ContentStore(primary);
        var second = new ContentStore(secondary);
        await AdmitAsync(first, "primary content");
        await AdmitAsync(second, "secondary content");
        var harness = await HarnessAsync(primary, secondary);

        var usage = await harness.RunAsync(["storage", "usage"]);

        usage.Exit.Should().Be(0);
        usage.Written.Should().Contain("Blobs").And.Contain("2")
            .And.Contain("Roots");
        Compact(usage.Written).Should().Contain(Compact(secondary));

        var verify = await harness.RunAsync(["storage", "verify"]);

        verify.Exit.Should().Be(0);
        verify.Written.Should().Contain("Checked").And.Contain("2")
            .And.Contain("Roots");
        Compact(verify.Written).Should().Contain(Compact(secondary));
    }

    [Fact]
    public async Task A_blob_duplicated_across_roots_is_audited_once()
    {
        var primary = Path.Combine(_root, "store");
        var secondary = Path.Combine(_root, "store-two");
        var first = new ContentStore(primary);
        var second = new ContentStore(secondary);
        await AdmitAsync(first, "same content in both roots");
        await AdmitAsync(second, "same content in both roots");
        var harness = await HarnessAsync(primary, secondary);

        var usage = await harness.RunAsync(["--json", "storage", "usage"]);
        using var usageDocument = JsonDocument.Parse(usage.Written.Trim());
        usageDocument.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("blobCount").GetInt64().Should().Be(1);

        var verify = await harness.RunAsync(["--json", "storage", "verify"]);
        using var verifyDocument = JsonDocument.Parse(verify.Written.Trim());
        verifyDocument.RootElement.GetProperty("data").GetProperty("payload")
            .GetProperty("checked").GetInt64().Should().Be(1);
    }

    [Fact]
    public async Task Every_absent_root_reads_as_zero_without_being_created()
    {
        var absentPrimary = Path.Combine(_root, "never-created");
        var absentSecondary = Path.Combine(_root, "never-created-either");
        var harness = await HarnessAsync(absentPrimary, absentSecondary);

        var usage = await harness.RunAsync(["storage", "usage"]);
        usage.Exit.Should().Be(0);
        usage.Written.Should().Contain("absent").And.Contain("0");
        Compact(usage.Written).Should().Contain(Compact(absentSecondary));

        var verify = await harness.RunAsync(["storage", "verify"]);
        verify.Exit.Should().Be(0);
        verify.Written.Should().Contain("Checked").And.Contain("0");

        Directory.Exists(absentPrimary).Should().BeFalse();
        Directory.Exists(absentSecondary).Should().BeFalse();
    }

    private static async Task<SurfaceFixture.CliHarness> HarnessAsync(params string[] storeRoots) =>
        await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (StorageProductPlugin.Id,
                new StorageProductPlugin(storeRoots[0], [.. storeRoots[1..]]),
                TrustLevel.Trusted));

    private async Task<BlobId> AdmitAsync(ContentStore store, string content)
    {
        var file = Path.Combine(_source, $"{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(file, Encoding.UTF8.GetBytes(content));
        return await store.AdmitAsync(file, "sha256", CancellationToken.None);
    }

    private static string Compact(string text) =>
        string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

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
