using System.Security.Cryptography;
using System.Text;
using FluentAssertions;

namespace Re.Kernel.Tests;

/// <summary>A relocation is a verified move between two roots of one store: the target copy is
/// published and verified before the source disappears, an existing valid target copy is skipped,
/// a corrupt source is reported and left alone, and a re-run after an interruption finishes the
/// job without moving anything twice.</summary>
public class ContentStoreRelocationTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-store-relocate-{Guid.NewGuid():N}");

    private readonly string _source =
        Path.Combine(Path.GetTempPath(), $"re-store-relocate-src-{Guid.NewGuid():N}");

    public ContentStoreRelocationTests()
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
    public async Task Relocation_moves_every_blob_drains_the_source_and_keeps_the_seal()
    {
        var content = Encoding.UTF8.GetBytes("the only copy lives in the primary root");
        var primary = new ContentStore(Primary);
        var id = await AdmitAsync(primary, content);
        var store = new ContentStore([Primary, Secondary]);

        var report = await store.RelocateAsync(Primary, Secondary, CancellationToken.None);

        report.Source.Should().Be(Path.GetFullPath(Primary));
        report.Target.Should().Be(Path.GetFullPath(Secondary));
        report.Moved.Should().Be(1);
        report.Skipped.Should().Be(0);
        report.MovedBytes.Should().Be(content.LongLength);
        report.Healthy.Should().BeTrue();

        var target = BlobPath(Secondary, id);
        var source = BlobPath(Primary, id);
        File.Exists(target).Should().BeTrue("the target copy is published by rename");
        File.Exists(source).Should().BeFalse("the source is removed only after the target verifies");
        File.ReadAllBytes(target).Should().Equal(content);
        AssertSealed(target);

        var verification = await ContentStore.OpenExisting([Primary, Secondary])
            .VerifyAsync(includeStrays: false, CancellationToken.None);
        verification.Checked.Should().Be(1);
        verification.Healthy.Should().BeTrue();
    }

    [Fact]
    public async Task A_target_copy_is_skipped_and_the_source_is_still_removed()
    {
        var content = Encoding.UTF8.GetBytes("the same address already exists twice");
        var id = await AdmitAsync(new ContentStore(Primary), content);
        var duplicate = await AdmitAsync(new ContentStore(Secondary), content);
        duplicate.Should().Be(id);

        var store = new ContentStore([Primary, Secondary]);
        var report = await store.RelocateAsync(Primary, Secondary, CancellationToken.None);

        report.Moved.Should().Be(0);
        report.Skipped.Should().Be(1);
        report.MovedBytes.Should().Be(0);
        report.Healthy.Should().BeTrue();
        File.Exists(BlobPath(Secondary, id)).Should().BeTrue();
        File.Exists(BlobPath(Primary, id)).Should().BeFalse();
    }

    [Fact]
    public async Task Relocation_is_idempotent_after_it_completes()
    {
        var id = await AdmitAsync(
            new ContentStore(Primary), Encoding.UTF8.GetBytes("moved exactly once"));
        var store = new ContentStore([Primary, Secondary]);

        (await store.RelocateAsync(Primary, Secondary, CancellationToken.None))
            .Moved.Should().Be(1);
        var second = await store.RelocateAsync(Primary, Secondary, CancellationToken.None);

        second.Moved.Should().Be(0);
        second.Skipped.Should().Be(0);
        second.MovedBytes.Should().Be(0);
        second.Corrupt.Should().BeEmpty();
        File.Exists(BlobPath(Secondary, id)).Should().BeTrue();
        ContentStore.OpenExisting(Primary).Usage().BlobCount.Should().Be(0,
            "a completed relocation drains the source root");
    }

    [Fact]
    public async Task A_corrupt_source_is_reported_and_left_in_place()
    {
        var id = await AdmitAsync(
            new ContentStore(Primary), Encoding.UTF8.GetBytes("what the address promised"));
        var blob = BlobPath(Primary, id);
        UnsealFile(blob);
        await File.WriteAllTextAsync(blob, "changed underneath the address");
        var store = new ContentStore([Primary, Secondary]);

        var report = await store.RelocateAsync(Primary, Secondary, CancellationToken.None);

        report.Moved.Should().Be(0);
        report.Skipped.Should().Be(0);
        report.Healthy.Should().BeFalse();
        report.Corrupt.Should().ContainSingle()
            .Which.Actual.Should().Be(
                $"sha256:{Convert.ToHexStringLower(SHA256.HashData("changed underneath the address"u8))}");
        File.Exists(blob).Should().BeTrue("bad bytes are reported, never moved");
        File.Exists(BlobPath(Secondary, id)).Should().BeFalse();
        Directory.Exists(Secondary).Should().BeFalse(
            "no placement happened, so the absent target was not created");
    }

    [Fact]
    public async Task An_absent_target_root_is_created_on_first_placement()
    {
        var content = Encoding.UTF8.GetBytes("target did not exist before this move");
        var id = await AdmitAsync(new ContentStore(Primary), content);
        Directory.Exists(Secondary).Should().BeFalse();
        var store = new ContentStore([Primary, Secondary]);

        var report = await store.RelocateAsync(Primary, Secondary, CancellationToken.None);

        report.Moved.Should().Be(1);
        Directory.Exists(Secondary).Should().BeTrue();
        File.ReadAllBytes(BlobPath(Secondary, id)).Should().Equal(content);
    }

    [Fact]
    public async Task Pending_strays_in_the_source_are_not_moved_and_stay_where_they_are()
    {
        var id = await AdmitAsync(new ContentStore(Primary), Encoding.UTF8.GetBytes("a real blob"));
        var fanout = Path.GetDirectoryName(BlobPath(Primary, id))!;
        var stray = Path.Combine(fanout, $"{id.Hex}.re-pending-leftover");
        await File.WriteAllTextAsync(stray, "half-written nothing");
        var store = new ContentStore([Primary, Secondary]);

        var report = await store.RelocateAsync(Primary, Secondary, CancellationToken.None);

        report.Moved.Should().Be(1);
        report.Corrupt.Should().BeEmpty();
        File.Exists(stray).Should().BeTrue("a stray is not a blob and relocation does not collect it");
        Directory.Exists(Path.Combine(Secondary, id.Algorithm)).Should().BeTrue();
        Directory.EnumerateFiles(Secondary, "*.re-pending-*", SearchOption.AllDirectories)
            .Should().BeEmpty("the temp copy a move creates is cleaned up");
    }

    [Fact]
    public async Task Unknown_and_identical_roots_are_refused_before_anything_moves()
    {
        var id = await AdmitAsync(new ContentStore(Primary), Encoding.UTF8.GetBytes("untouched"));
        var store = new ContentStore([Primary, Secondary]);
        var unknown = Path.Combine(_root, "not-configured");

        await FluentActions.Awaiting(async () =>
                await store.RelocateAsync(unknown, Secondary, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(async () =>
                await store.RelocateAsync(Primary, Primary, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();

        File.Exists(BlobPath(Primary, id)).Should().BeTrue();
        Directory.Exists(Secondary).Should().BeFalse();
    }

    [Fact]
    public async Task Cancellation_leaves_only_valid_blobs_in_both_roots_and_a_rerun_finishes()
    {
        const int blobs = 32;
        var payloads = new byte[blobs][];
        var primary = new ContentStore(Primary);
        for (var index = 0; index < blobs; index++)
        {
            payloads[index] = Encoding.UTF8.GetBytes(
                $"{index:D2}-" + new string((char)('a' + (index % 26)), 96 * 1024));
            await AdmitAsync(primary, payloads[index]);
        }

        var store = new ContentStore([Primary, Secondary]);
        using var cancellation = new CancellationTokenSource();
        var move = store.RelocateAsync(Primary, Secondary, cancellation.Token);
        // Cancel once the target has started receiving bytes, or let the move finish first; either
        // way no source blob may be removed before its target copy is complete and verified.
        while (!move.IsCompleted && !ContainsAnyFile(Secondary))
            await Task.Delay(1);
        cancellation.Cancel();
        try
        {
            await move;
        }
        catch (OperationCanceledException)
        {
        }

        (await ContentStore.OpenExisting(Primary)
                .VerifyAsync(includeStrays: false, CancellationToken.None))
            .Healthy.Should().BeTrue();
        (await ContentStore.OpenExisting(Secondary)
                .VerifyAsync(includeStrays: false, CancellationToken.None))
            .Healthy.Should().BeTrue();
        var pendingStrays = Directory.Exists(Secondary)
            ? Directory.EnumerateFiles(Secondary, "*.re-pending-*", SearchOption.AllDirectories)
                .ToArray()
            : [];
        pendingStrays.Should().BeEmpty("a cancelled copy deletes its staged file");

        var remaining = ContentStore.OpenExisting(Primary).Usage().BlobCount;
        var finish = await store.RelocateAsync(Primary, Secondary, CancellationToken.None);
        finish.Corrupt.Should().BeEmpty();
        (finish.Moved + finish.Skipped).Should().Be(remaining,
            "a rerun moves exactly what the cancelled run left behind");
        var usage = ContentStore.OpenExisting(Secondary).Usage();
        usage.BlobCount.Should().Be(blobs);
        usage.TotalBytes.Should().Be(payloads.Sum(payload => (long)payload.Length));
        ContentStore.OpenExisting(Primary).Usage().BlobCount.Should().Be(0);
    }

    [Fact]
    public async Task A_cancelled_token_leaves_the_source_untouched()
    {
        var content = Encoding.UTF8.GetBytes("cancel before any bytes cross");
        var id = await AdmitAsync(new ContentStore(Primary), content);
        var store = new ContentStore([Primary, Secondary]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await FluentActions.Awaiting(async () =>
                await store.RelocateAsync(Primary, Secondary, cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        File.Exists(BlobPath(Primary, id)).Should().BeTrue();
        File.ReadAllBytes(BlobPath(Primary, id)).Should().Equal(content);
        Directory.Exists(Secondary).Should().BeFalse(
            "cancellation before the first placement never creates the target");
    }

    [Fact]
    public async Task A_corrupt_target_copy_is_reported_and_the_source_is_kept()
    {
        var content = Encoding.UTF8.GetBytes("source is valid but the target is not");
        var id = await AdmitAsync(new ContentStore(Primary), content);
        var duplicate = await AdmitAsync(new ContentStore(Secondary), content);
        duplicate.Should().Be(id);
        var target = BlobPath(Secondary, id);
        UnsealFile(target);
        await File.WriteAllTextAsync(target, "target bytes changed");
        var store = new ContentStore([Primary, Secondary]);

        var report = await store.RelocateAsync(Primary, Secondary, CancellationToken.None);

        report.Moved.Should().Be(0);
        report.Skipped.Should().Be(0);
        report.Corrupt.Should().ContainSingle()
            .Which.Path.Should().Be(Path.Combine(id.Algorithm, id.Hex[..2], id.Hex));
        File.Exists(BlobPath(Primary, id)).Should().BeTrue(
            "a target that does not verify is never a reason to delete the source");
        File.ReadAllBytes(BlobPath(Primary, id)).Should().Equal(content);
    }

    private async Task<BlobId> AdmitAsync(ContentStore store, byte[] content)
    {
        var file = Path.Combine(_source, $"{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(file, content);
        return await store.AdmitAsync(file, "sha256", CancellationToken.None);
    }

    private static string BlobPath(string root, BlobId id) =>
        Path.Combine(root, id.Algorithm, id.Hex[..2], id.Hex);

    private static bool ContainsAnyFile(string root) =>
        Directory.Exists(root)
        && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any();

    private static void AssertSealed(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            File.GetAttributes(file).Should().HaveFlag(FileAttributes.ReadOnly);
        }
        else
        {
            File.GetUnixFileMode(file).Should().NotHaveFlag(UnixFileMode.OtherWrite);
        }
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
