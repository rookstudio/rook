using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>Hardware races for the realm boundary: a parent directory is repeatedly replaced by a
/// symbolic link to a sealed sibling while a write or delete is in flight. The implementation must
/// either finish inside the directory it opened or refuse; it must never publish or unlink through
/// the replacement link.</summary>
public sealed class RealmConfinementRaceTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-realm-race-{Guid.NewGuid():N}");

    public RealmConfinementRaceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task ASwappedGrantedParentNeverRedirectsAWriteIntoASealedSibling()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var world = Path.Combine(_root, "world");
        var stage = Path.Combine(_root, "stage");
        var store = Path.Combine(_root, "store");
        var mods = Path.Combine(world, "mods");
        var parked = Path.Combine(world, "mods.parked");
        var saves = Path.Combine(world, "saves");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(saves);
        var sentinel = Path.Combine(saves, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep");
        var realm = new LocalRealm(
            world, stage, store, seals: [new Seal("fs", "saves", "user-owned saves")]);
        using var capability = await GrantAsync(
            "fs", "mods/file.bin", write: true, "write-race");
        var content = new byte[] { 1, 2, 3, 4 };

        using var stop = new CancellationTokenSource();
        var swapper = Task.Run(() => Swap(mods, parked, saves, stop.Token));
        for (var attempt = 0; attempt < 300; attempt++)
        {
            try
            {
                await realm.WriteAsync(
                    capability, new StepId($"write-{attempt}"), "mods/file.bin",
                    content, promised: null, CancellationToken.None);
            }
            catch (Exception exception)
                when (exception is CapabilityRefusedException
                    or IOException or UnauthorizedAccessException)
            {
                // A swapped parent is refused; that is the contract.
            }
        }

        stop.Cancel();
        await swapper;

        File.ReadAllText(sentinel).Should().Be("keep");
        File.Exists(Path.Combine(saves, "file.bin")).Should().BeFalse(
            "the sealed directory is a redirect target, never a destination");
    }

    [Fact]
    public async Task ASwappedParentNeverRedirectsADeleteIntoASealedSibling()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var world = Path.Combine(_root, "world");
        var stage = Path.Combine(_root, "stage");
        var store = Path.Combine(_root, "store");
        var mods = Path.Combine(world, "mods");
        var parked = Path.Combine(world, "mods.parked");
        var saves = Path.Combine(world, "saves");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(saves);
        var sentinel = Path.Combine(saves, "file.bin");
        await File.WriteAllTextAsync(sentinel, "sealed bytes");
        var realm = new LocalRealm(
            world, stage, store, seals: [new Seal("fs", "saves", "user-owned saves")]);
        using var capability = await GrantAsync(
            "fs", "mods", write: true, "delete-race");
        for (var index = 0; index < 300; index++)
            await File.WriteAllTextAsync(Path.Combine(mods, $"f{index}.bin"), "delete me");

        using var stop = new CancellationTokenSource();
        var swapper = Task.Run(() => Swap(mods, parked, saves, stop.Token));
        for (var attempt = 0; attempt < 300; attempt++)
        {
            try
            {
                await realm.DeleteAsync(
                    capability, new StepId($"delete-{attempt}"), $"mods/f{attempt}.bin",
                    CancellationToken.None);
            }
            catch (Exception exception)
                when (exception is CapabilityRefusedException
                    or IOException or UnauthorizedAccessException)
            {
                // A swapped parent is refused; that is the contract.
            }
        }

        stop.Cancel();
        await swapper;

        File.ReadAllText(sentinel).Should().Be("sealed bytes");
    }


    [Fact]
    public async Task AStagePathSwapCannotSubstituteTheCommittedBytes()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var world = Path.Combine(_root, "world");
        var stage = Path.Combine(_root, "stage");
        var store = Path.Combine(_root, "store");
        var realm = new LocalRealm(world, stage, store);
        using var capability = await GrantAsync(
            "fs", "target.bin", write: true, "stage-race");
        var stagePath = Path.Combine(stage, "stage-race.staged");
        var parked = Path.Combine(stage, "stage-race.parked");
        var outside = Path.Combine(_root, "outside-stage.bin");
        await File.WriteAllTextAsync(outside, "swapped bytes");
        var expected = new byte[] { 1, 2, 3, 4 };
        var target = Path.Combine(world, "target.bin");

        using var stop = new CancellationTokenSource();
        var swapper = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (File.Exists(stagePath))
                        File.Move(stagePath, parked, overwrite: true);
                    File.CreateSymbolicLink(stagePath, outside);
                    File.Delete(stagePath);
                }
                catch (Exception exception)
                    when (exception is IOException or UnauthorizedAccessException)
                {
                    // The writer owns the name for a moment; the next iteration retries.
                }
            }
        });

        var committed = 0;
        for (var attempt = 0; attempt < 200; attempt++)
        {
            try
            {
                await realm.WriteAsync(
                    capability, new StepId("stage-race"), "target.bin",
                    expected, promised: null, CancellationToken.None);
                committed++;
                (await File.ReadAllBytesAsync(target)).Should().Equal(expected,
                    "admission reads the descriptor that was written, not a swapped stage name");
            }
            catch (IOException)
            {
                // The swapper won the exclusive-create race; refusing the write is the contract.
            }
        }

        stop.Cancel();
        await swapper;
        committed.Should().BeGreaterThan(0,
            "the harness must exercise at least one successful commit, not only refusals");
    }

    [Fact]
    public async Task AReplacedRealmRootIsRefusedBeforeAnyCommit()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var world = Path.Combine(_root, "world");
        var stage = Path.Combine(_root, "stage");
        var store = Path.Combine(_root, "store");
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(Path.Combine(world, "mods"));
        Directory.CreateDirectory(outside);
        var realm = new LocalRealm(world, stage, store);
        using var capability = await GrantAsync(
            "fs", "mods/file.bin", write: true, "root-swap");
        var parked = Path.Combine(_root, "world.parked");
        Directory.Move(world, parked);
        Directory.CreateSymbolicLink(world, outside);

        var write = () => realm.WriteAsync(
            capability, new StepId("root-swap"), "mods/file.bin", new byte[] { 1 },
            promised: null, CancellationToken.None);

        await write.Should().ThrowAsync<Exception>();
        File.Exists(Path.Combine(outside, "mods", "file.bin")).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();
    }

    private static void Swap(string live, string parked, string target, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Directory.Move(live, parked);
                Directory.CreateSymbolicLink(live, target);
                File.Delete(live);
                Directory.Move(parked, live);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                // The operation under test may hold the directory; try again while it is stopped.
            }
        }
    }


    [Fact]
    public async Task ASwappedParentNeverRedirectsAReadOutsideTheRealm()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var world = Path.Combine(_root, "world");
        var stage = Path.Combine(_root, "stage");
        var store = Path.Combine(_root, "store");
        var mods = Path.Combine(world, "mods");
        var parked = Path.Combine(world, "mods.parked");
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(mods, "file.bin"), "inside");
        await File.WriteAllTextAsync(Path.Combine(outside, "file.bin"), "outside secret");
        var realm = new LocalRealm(world, stage, store);
        using var capability = await GrantAsync(
            "fs", "mods/file.bin", write: false, "read-race");

        using var stop = new CancellationTokenSource();
        var swapper = Task.Run(() => Swap(mods, parked, outside, stop.Token));
        var leaks = 0;
        for (var attempt = 0; attempt < 300; attempt++)
        {
            try
            {
                var bytes = realm.Read(capability, "mods/file.bin");
                if (System.Text.Encoding.UTF8.GetString(bytes) == "outside secret")
                    leaks++;
            }
            catch (Exception exception)
                when (exception is CapabilityRefusedException
                    or IOException or UnauthorizedAccessException)
            {
                // A swapped parent is refused; that is the contract.
            }
        }

        stop.Cancel();
        await swapper;

        leaks.Should().Be(0,
            "a read either reaches the already-open real directory or fails; never the link target");
    }

    private static Task<ICapability> GrantAsync(
        string kind, string target, bool write, string stepId) =>
        new CapabilityBroker(
                new Dictionary<string, IReadOnlyList<string>> { [kind] = [target] })
            .IssueAsync(
                new StepEnvelope(
                    new StepId(stepId),
                    [new Effect(kind, target, write)],
                    Reversibility.Compensable, Interruptible: true,
                    new Payload("test/race@1", default)),
                CancellationToken.None);
}
