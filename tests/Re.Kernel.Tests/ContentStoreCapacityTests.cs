using System.Text;
using FluentAssertions;

namespace Re.Kernel.Tests;

/// <summary>Capacity targets are soft placement decisions, and a rebalance is an automatic plan
/// over every over-target root: admission prefers room below a target, the plan names no source
/// pair, and every move still verifies the destination before the source is removed.</summary>
public class ContentStoreCapacityTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-store-capacity-{Guid.NewGuid():N}");

    private readonly string _source =
        Path.Combine(Path.GetTempPath(), $"re-store-capacity-src-{Guid.NewGuid():N}");

    public ContentStoreCapacityTests()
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
    public async Task Admission_prefers_a_root_below_its_target()
    {
        var store = new ContentStore(
            [Primary, Secondary],
            [new ContentStoreRootCapacity(Primary, 5), new ContentStoreRootCapacity(Secondary, 6)]);

        var large = await AdmitAsync(store, "six by", 6);
        store.PathOf(large).Should().Be(BlobPath(Secondary, large),
            "the primary target has only five bytes left");
        var small = await AdmitAsync(store, "four", 4);
        store.PathOf(small).Should().Be(BlobPath(Primary, small),
            "the secondary target is now full and the primary still fits the smaller blob");
    }

    [Fact]
    public async Task Admission_accepts_content_when_every_target_is_full()
    {
        var store = new ContentStore(
            [Primary, Secondary],
            [new ContentStoreRootCapacity(Primary, 0), new ContentStoreRootCapacity(Secondary, 0)]);

        var id = await AdmitAsync(store, "over every target", 17);

        store.Has(id).Should().BeTrue("a target is a preference, not a write quota");
        store.Capacities.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_plan_projects_roots_and_a_rebalance_moves_only_the_excess()
    {
        var primary = new ContentStore(Primary);
        var first = await AdmitAsync(primary, "1234");
        var second = await AdmitAsync(primary, "5678");
        var store = new ContentStore(
            [Primary, Secondary],
            [new ContentStoreRootCapacity(Primary, 5), new ContentStoreRootCapacity(Secondary, 100)]);

        var plan = store.PlanRebalance();

        plan.MoveCount.Should().Be(1, "moving either four-byte blob leaves the primary under five");
        plan.MoveBytes.Should().Be(4);
        plan.WithinTargets.Should().BeTrue();
        plan.Roots.Single(root => root.Root == Primary).Bytes.Should().Be(4);
        File.Exists(BlobPath(Primary, first)).Should().BeTrue("a plan changes nothing");
        File.Exists(BlobPath(Primary, second)).Should().BeTrue("a plan changes nothing");

        var result = await store.RebalanceAsync(CancellationToken.None);

        result.Healthy.Should().BeTrue();
        result.WithinTargets.Should().BeTrue();
        result.Moved.Should().Be(1);
        result.MovedBytes.Should().Be(4);
        store.RootUsage().Should().Contain(root =>
            root.Root == Primary && root.Bytes == 4);
        store.RootUsage().Should().Contain(root =>
            root.Root == Secondary && root.Bytes == 4);
        store.Enumerate().Should().BeEquivalentTo([first, second]);
    }

    [Fact]
    public async Task A_duplicate_in_the_destination_is_removed_without_copying_bytes()
    {
        var content = Encoding.UTF8.GetBytes("duplicate");
        var primary = new ContentStore(Primary);
        var secondary = new ContentStore(Secondary);
        var id = await AdmitAsync(primary, content);
        (await AdmitAsync(secondary, content)).Should().Be(id);
        var store = new ContentStore(
            [Primary, Secondary],
            [new ContentStoreRootCapacity(Primary, 0)]);

        var plan = store.PlanRebalance();
        plan.MoveCount.Should().Be(1);
        plan.MoveBytes.Should().Be(0, "the destination already holds the address");

        var result = await store.RebalanceAsync(CancellationToken.None);

        result.Moved.Should().Be(0);
        result.Skipped.Should().Be(1);
        result.MovedBytes.Should().Be(0);
        File.Exists(BlobPath(Primary, id)).Should().BeFalse("the redundant source copy is removed");
        File.Exists(BlobPath(Secondary, id)).Should().BeTrue();
    }

    [Fact]
    public async Task A_corrupt_source_is_reported_and_left_in_place()
    {
        var id = await AdmitAsync(
            new ContentStore(Primary), "the address promised these bytes");
        var store = new ContentStore(
            [Primary, Secondary],
            [new ContentStoreRootCapacity(Primary, 0)]);
        var blob = BlobPath(Primary, id);
        UnsealFile(blob);
        await File.WriteAllTextAsync(blob, "changed");

        var result = await store.RebalanceAsync(CancellationToken.None);

        result.Healthy.Should().BeFalse();
        result.WithinTargets.Should().BeFalse();
        result.Corrupt.Should().ContainSingle().Which.Expected.Should().Be(id.ToString());
        File.Exists(blob).Should().BeTrue("a corrupt source must not be moved or deleted");
        File.Exists(BlobPath(Secondary, id)).Should().BeFalse();
    }

    [Fact]
    public async Task A_target_with_no_destination_room_is_reported_not_forced()
    {
        var id = await AdmitAsync(new ContentStore(Primary), "nowhere to go");
        var store = new ContentStore(
            [Primary, Secondary],
            [new ContentStoreRootCapacity(Primary, 0), new ContentStoreRootCapacity(Secondary, 0)]);

        var plan = store.PlanRebalance();
        plan.MoveCount.Should().Be(0, "both targets leave no destination headroom");
        plan.WithinTargets.Should().BeFalse();

        var result = await store.RebalanceAsync(CancellationToken.None);

        result.Moved.Should().Be(0);
        result.Healthy.Should().BeTrue();
        result.WithinTargets.Should().BeFalse();
        File.Exists(BlobPath(Primary, id)).Should().BeTrue("excess is left in place");
        File.Exists(BlobPath(Secondary, id)).Should().BeFalse("a full target is never overfilled");
    }

    [Fact]
    public void Without_targets_there_is_nothing_to_rebalance()
    {
        var store = new ContentStore([Primary, Secondary]);

        var plan = store.PlanRebalance();

        plan.MoveCount.Should().Be(0);
        plan.MoveBytes.Should().Be(0);
        plan.WithinTargets.Should().BeTrue();
    }

    [Fact]
    public async Task Collect_makes_a_target_visible_again()
    {
        var store = new ContentStore(
            [Primary, Secondary],
            [new ContentStoreRootCapacity(Primary, 10), new ContentStoreRootCapacity(Secondary, 8)]);
        var first = await AdmitAsync(store, "eight123", 8);
        store.PathOf(first).Should().Be(BlobPath(Primary, first));

        store.Collect(first).Should().BeTrue();

        var second = await AdmitAsync(store, "eight456", 8);
        store.PathOf(second).Should().Be(BlobPath(Primary, second),
            "collection invalidates the cached per-root byte totals");
    }

    [Fact]
    public async Task Usage_reports_addressed_bytes_per_root()
    {
        var content = Encoding.UTF8.GetBytes("one address in two places");
        var id = await AdmitAsync(new ContentStore(Primary), content);
        (await AdmitAsync(new ContentStore(Secondary), content)).Should().Be(id);
        var store = new ContentStore([Primary, Secondary]);

        var usage = store.Usage();

        usage.BlobCount.Should().Be(1, "the aggregate stays deduplicated");
        usage.Roots.Should().HaveCount(2);
        usage.Roots.Should().OnlyContain(root => root.BlobCount == 1);
        usage.Roots.Should().OnlyContain(root => root.Bytes == content.LongLength);
    }

    [Fact]
    public void A_realm_carries_targets_into_its_store()
    {
        var workspace = new KernelWorkspace(Path.Combine(_root, "workspace"));
        workspace = workspace with
        {
            AdditionalStoreRoots = [Secondary],
            StoreCapacities = [new ContentStoreRootCapacity(workspace.Store, 1024)],
        };

        var realm = new LocalRealm(
            Path.Combine(_root, "world"),
            Path.Combine(_root, "stage"),
            workspace.Store,
            storeCapacities: workspace.StoreCapacities ?? [],
            storeRoots: workspace.StoreRoots);

        realm.Store.Capacities.Should().ContainSingle()
            .Which.CapacityBytes.Should().Be(1024);
    }

    [Fact]
    public void A_target_must_name_a_configured_root()
    {
        var action = () => new ContentStore(
            [Primary], [new ContentStoreRootCapacity(Secondary, 1)]);

        action.Should().Throw<ArgumentException>()
            .WithMessage("*not a configured content-store root*");
    }

    [Fact]
    public void Capacity_parsing_reads_byte_suffixes_and_refuses_duplicates()
    {
        var value = string.Join(
            Path.PathSeparator,
            $"{Primary}=1KiB",
            $"{Secondary}=2MiB");

        var targets = KernelWorkspace.ParseStoreCapacities(value);

        targets.Should().Equal(
            new ContentStoreRootCapacity(Primary, 1024),
            new ContentStoreRootCapacity(Secondary, 2 * 1024 * 1024));
        KernelWorkspace.ParseStoreCapacities(null).Should().BeEmpty();

        var duplicate = string.Join(Path.PathSeparator, $"{Primary}=1", $"{Primary}=2");
        var duplicateAction = () => KernelWorkspace.ParseStoreCapacities(duplicate);
        duplicateAction.Should().Throw<ArgumentException>().WithMessage("*more than one*");

        var malformedAction = () => KernelWorkspace.ParseStoreCapacities($"{Primary}=lots");
        malformedAction.Should().Throw<ArgumentException>().WithMessage("*byte size*");
    }

    private async Task<BlobId> AdmitAsync(ContentStore store, string content, int? length = null)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        if (length is { } size)
            Array.Resize(ref bytes, size);
        return await AdmitAsync(store, bytes);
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
