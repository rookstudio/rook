using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.App;
using Re.Host;
using Re.Kernel;

namespace Re.Cli.Tests;

/// <summary>The storage surface is the content store itself without a second source of truth:
/// usage counts the layout, verify re-hashes it, and relocate moves blobs between configured roots
/// with the target verified before any source copy is removed.</summary>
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
            TestDirectory.Delete(_root);
        TestDirectory.Delete(_source);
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
        var payload = document.RootElement.GetProperty("data");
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
        var corrupt = document.RootElement.GetProperty("data")
            .GetProperty("corrupt").EnumerateArray().Single();
        corrupt.GetProperty("expected").GetString().Should().Be(id.ToString());
        corrupt.GetProperty("actual").GetString().Should().Be(
            $"sha256:{Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData("changed"u8))}");
        corrupt.GetProperty("path").GetString().Should().Be(
            Path.Combine(id.Algorithm, id.Hex[..2], id.Hex));
        document.RootElement.GetProperty("diagnostics").EnumerateArray().First()
            .GetProperty("code").GetString().Should().Be("storage.corrupt");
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
        usageDocument.RootElement.GetProperty("data")
            .GetProperty("blobCount").GetInt64().Should().Be(1);

        var verify = await harness.RunAsync(["--json", "storage", "verify"]);
        using var verifyDocument = JsonDocument.Parse(verify.Written.Trim());
        verifyDocument.RootElement.GetProperty("data")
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

    [Fact]
    public async Task Relocate_preview_reports_the_move_and_changes_nothing()
    {
        var primary = Path.Combine(_root, "store");
        var target = Path.Combine(_root, "store-two");
        var store = new ContentStore(primary);
        var id = await AdmitAsync(store, "content previewed, not moved");
        var harness = await HarnessAsync(primary, target);

        var run = await harness.RunAsync(["storage", "relocate", target]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Source").And.Contain("Target")
            .And.Contain("Blobs").And.Contain("Bytes").And.Contain("Consent");
        Compact(run.Written).Should().Contain(Compact(target));
        File.Exists(store.PathOf(id)).Should().BeTrue("a preview moves nothing");
        Directory.Exists(target).Should().BeFalse("a preview does not create the target");

        var json = await harness.RunAsync(["--json", "storage", "relocate", target]);
        json.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(json.Written.Trim());
        var payload = document.RootElement.GetProperty("data");
        payload.GetProperty("source").GetString().Should().Be(Path.GetFullPath(primary));
        payload.GetProperty("target").GetString().Should().Be(Path.GetFullPath(target));
        payload.GetProperty("blobCount").GetInt64().Should().Be(1);
        payload.GetProperty("totalBytes").GetInt64().Should().Be(
            Encoding.UTF8.GetByteCount("content previewed, not moved"));
    }

    [Fact]
    public async Task Relocate_with_yes_moves_blobs_and_reports_counts()
    {
        var primary = Path.Combine(_root, "store");
        var target = Path.Combine(_root, "store-two");
        var store = new ContentStore(primary);
        var id = await AdmitAsync(store, "content that moves once");
        var harness = await HarnessAsync(primary, target);

        var run = await harness.RunAsync(["--json", "storage", "relocate", target, "--yes"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var payload = document.RootElement.GetProperty("data");
        payload.GetProperty("moved").GetInt64().Should().Be(1);
        payload.GetProperty("skipped").GetInt64().Should().Be(0);
        payload.GetProperty("movedBytes").GetInt64().Should().Be(
            Encoding.UTF8.GetByteCount("content that moves once"));
        payload.GetProperty("target").GetString().Should().Be(Path.GetFullPath(target));

        var moved = Path.Combine(target, id.Algorithm, id.Hex[..2], id.Hex);
        File.Exists(moved).Should().BeTrue();
        File.Exists(store.PathOf(id)).Should().BeFalse("the source copy is removed after verification");
    }

    [Fact]
    public async Task Relocate_honours_from_and_creates_an_absent_target()
    {
        var primary = Path.Combine(_root, "store");
        var secondary = Path.Combine(_root, "store-source");
        var target = Path.Combine(_root, "store-new");
        var id = await AdmitAsync(new ContentStore(secondary), "content in a secondary source");
        var harness = await HarnessAsync(primary, secondary, target);

        var run = await harness.RunAsync(
            ["storage", "relocate", target, "--from", secondary, "--yes"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Moved").And.Contain("1");
        File.Exists(Path.Combine(target, id.Algorithm, id.Hex[..2], id.Hex)).Should().BeTrue();
        File.Exists(Path.Combine(secondary, id.Algorithm, id.Hex[..2], id.Hex)).Should().BeFalse();
        Directory.Exists(primary).Should().BeFalse("no configured root other than the target is created");
    }

    [Fact]
    public async Task Relocate_refuses_an_unknown_root()
    {
        var primary = Path.Combine(_root, "store");
        var unknown = Path.Combine(_root, "not-configured");
        var store = new ContentStore(primary);
        var id = await AdmitAsync(store, "stays put for an unknown target");
        var harness = await HarnessAsync(primary);

        var run = await harness.RunAsync(["storage", "relocate", unknown, "--yes"]);

        run.Exit.Should().Be(1);
        Regex.Replace(run.Written, @"\s+", " ").Should().Contain("not a configured content-store root");
        File.Exists(store.PathOf(id)).Should().BeTrue();
        Directory.Exists(unknown).Should().BeFalse();
    }

    [Fact]
    public async Task Relocate_refuses_the_same_root()
    {
        var primary = Path.Combine(_root, "store");
        var store = new ContentStore(primary);
        var id = await AdmitAsync(store, "stays put when source is target");
        var harness = await HarnessAsync(primary);

        var run = await harness.RunAsync(["storage", "relocate", primary, "--yes"]);

        run.Exit.Should().Be(1);
        run.Written.Should().Contain("same content-store root");
        File.Exists(store.PathOf(id)).Should().BeTrue();
    }

    [Fact]
    public async Task Rebalance_preview_reports_the_plan_and_changes_nothing()
    {
        var primary = Path.Combine(_root, "store");
        var target = Path.Combine(_root, "store-two");
        var store = new ContentStore(primary);
        var id = await AdmitAsync(store, "content over its target");
        var harness = await HarnessWithCapacityAsync(
            [new ContentStoreRootCapacity(primary, 0)], primary, target);

        var run = await harness.RunAsync(["storage", "rebalance"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Planned moves").And.Contain("Planned bytes")
            .And.Contain("Root").And.Contain("Consent");
        File.Exists(store.PathOf(id)).Should().BeTrue("a preview moves nothing");
        Directory.Exists(target).Should().BeFalse("a preview creates no destination");

        var json = await harness.RunAsync(["--json", "storage", "rebalance"]);
        json.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(json.Written.Trim());
        var payload = document.RootElement.GetProperty("data");
        payload.GetProperty("moveCount").GetInt64().Should().BeGreaterThan(0);
        payload.GetProperty("roots").EnumerateArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task Rebalance_with_yes_moves_the_planned_blobs()
    {
        var primary = Path.Combine(_root, "store");
        var target = Path.Combine(_root, "store-two");
        var content = "content that the target must carry";
        var store = new ContentStore(primary);
        var id = await AdmitAsync(store, content);
        var harness = await HarnessWithCapacityAsync(
            [new ContentStoreRootCapacity(primary, 0)], primary, target);

        var run = await harness.RunAsync(["--json", "storage", "rebalance", "--yes"]);

        run.Exit.Should().Be(0);
        using var document = JsonDocument.Parse(run.Written.Trim());
        var payload = document.RootElement.GetProperty("data");
        payload.GetProperty("moved").GetInt64().Should().Be(1);
        payload.GetProperty("skipped").GetInt64().Should().Be(0);
        payload.GetProperty("movedBytes").GetInt64().Should().Be(
            Encoding.UTF8.GetByteCount(content));
        payload.GetProperty("withinTargets").GetBoolean().Should().BeTrue();
        payload.GetProperty("roots").EnumerateArray().Should().Contain(root =>
            root.GetProperty("root").GetString() == Path.GetFullPath(primary)
            && root.GetProperty("bytes").GetInt64() == 0);

        File.Exists(Path.Combine(target, id.Algorithm, id.Hex[..2], id.Hex)).Should().BeTrue();
        File.Exists(store.PathOf(id)).Should().BeFalse();
    }

    [Fact]
    public async Task Rebalance_reports_excess_that_cannot_fit()
    {
        var primary = Path.Combine(_root, "store");
        var target = Path.Combine(_root, "store-two");
        var store = new ContentStore(primary);
        var id = await AdmitAsync(store, "excess with no destination");
        var harness = await HarnessWithCapacityAsync(
            [
                new ContentStoreRootCapacity(primary, 0),
                new ContentStoreRootCapacity(target, 0),
            ],
            primary,
            target);

        var run = await harness.RunAsync(["--json", "storage", "rebalance", "--yes"]);

        run.Exit.Should().Be(1);
        run.Written.Should().Contain("storage.balance.incomplete");
        using var document = JsonDocument.Parse(run.Written.Trim());
        document.RootElement.GetProperty("status").GetString().Should().Be("Failure");
        document.RootElement.GetProperty("data")
            .GetProperty("withinTargets").GetBoolean().Should().BeFalse();
        document.RootElement.GetProperty("diagnostics").EnumerateArray().First()
            .GetProperty("code").GetString().Should().Be("storage.balance.incomplete");
        File.Exists(store.PathOf(id)).Should().BeTrue("excess stays where it is");
    }

    [Fact]
    public async Task Rebalance_without_targets_names_the_configuration()
    {
        var primary = Path.Combine(_root, "store");
        var store = new ContentStore(primary);
        await AdmitAsync(store, "no target configured");
        var harness = await HarnessAsync(primary);

        var run = await harness.RunAsync(["storage", "rebalance"]);

        run.Exit.Should().Be(1);
        run.Written.Should().Contain("No per-root capacity target")
            .And.Contain("RL_KERNEL_STORE_CAPACITY");
    }

    [Fact]
    public async Task Usage_lists_each_root_with_its_target()
    {
        var primary = Path.Combine(_root, "store");
        var store = new ContentStore(primary);
        await AdmitAsync(store, "targeted content");
        var harness = await HarnessWithCapacityAsync(
            [new ContentStoreRootCapacity(primary, 1024)], primary);

        var run = await harness.RunAsync(["storage", "usage"]);

        run.Exit.Should().Be(0);
        run.Written.Should().Contain("Root").And.Contain("target 1.0 KiB");
    }

    [Fact]
    public async Task CatalogDoesNotAdvertiseASinglePayloadTypeForDualShapeStorageCommands()
    {
        var primary = Path.Combine(_root, "store");
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(
            StorageProductPlugin.Id,
            new StorageProductPlugin(primary),
            TrustLevel.Trusted);
        await host.BuildAsync();

        var surface = ReCliApplication.Surface(host);

        foreach (var id in new[]
                 {
                     "re.product/storage.relocate",
                     "re.product/storage.rebalance",
                 })
        {
            var command = surface.Commands.Should().ContainSingle(
                candidate => candidate.CommandId.Value == id).Subject;
            command.Declaration.PayloadType.Should().BeNull(
                $"{id} returns different payload shapes for preview and applied runs");
        }
    }

    private static async Task<SurfaceFixture.CliHarness> HarnessWithCapacityAsync(
        IReadOnlyList<ContentStoreRootCapacity> capacities, params string[] storeRoots) =>
        await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (StorageProductPlugin.Id,
                new StorageProductPlugin(storeRoots[0], [.. storeRoots[1..]], capacities),
                TrustLevel.Trusted));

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
