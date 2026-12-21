using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

public sealed class GuestStoreAtomicTests
{
    private static readonly Type StoreType = typeof(GuestModuleRuntime).Assembly
        .GetType("Re.Sandbox.Guest.GuestStore", throwOnError: true)!;

    [Fact]
    public async Task Update_AcrossSeparateStoreInstances_SerializesReadModifyWrite()
    {
        using var temp = new TempRoot();
        var first = CreateStore(temp.State);
        var second = CreateStore(temp.State);
        var entity = new EntityRef("sunrise", "state");
        await first.Store.SetAsync(entity, new Counter("start", 0)).ConfigureAwait(false);

        const int writers = 8;
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, writers)
            .Select(index => Task.Run(async () =>
            {
                await started.Task.ConfigureAwait(false);
                var atomic = index % 2 == 0 ? first.Atomic : second.Atomic;
                return await atomic.UpdateAsync<Counter>(
                    entity,
                    counter =>
                    {
                        Thread.Sleep(5);
                        return counter with { Count = counter.Count + 1 };
                    },
                    CancellationToken.None).ConfigureAwait(false);
            }))
            .ToArray();
        started.SetResult(true);

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        results.Should().OnlyContain(result => result.Status == StoreWriteStatus.Written);
        results.Select(result => result.Revision).Should().BeEquivalentTo(
            Enumerable.Range(2, writers).Select(revision => (long)revision));
        var stored = await first.Store.GetAsync<Counter>(entity).ConfigureAwait(false);
        stored.Should().Be(new Counter("start", writers));
    }

    [Fact]
    public async Task TryAdd_AcrossSeparateStoreInstances_HasOneWinnerAndReportsConflicts()
    {
        using var temp = new TempRoot();
        var first = CreateStore(temp.State);
        var second = CreateStore(temp.State);
        var entity = new EntityRef("sunrise", "state");
        const int racers = 6;
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, racers)
            .Select(index => Task.Run(async () =>
            {
                await started.Task.ConfigureAwait(false);
                var atomic = index % 2 == 0 ? first.Atomic : second.Atomic;
                return await atomic.TryAddAsync(
                    entity,
                    new Counter($"writer-{index}", index),
                    CancellationToken.None).ConfigureAwait(false);
            }))
            .ToArray();
        started.SetResult(true);

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var winners = results.Where(result => result.Written).ToArray();
        winners.Should().ContainSingle();
        winners[0].Status.Should().Be(StoreWriteStatus.Written);
        winners[0].Revision.Should().Be(1);
        winners[0].Value.Should().NotBeNull();
        results.Where(result => !result.Written).Should().OnlyContain(result =>
            result.Status == StoreWriteStatus.AlreadyExists
            && result.Revision == 0
            && result.Value == null);
        (await second.Store.GetAsync<Counter>(entity).ConfigureAwait(false))
            .Should().Be(winners[0].Value);
    }

    [Fact]
    public async Task AtomicMutations_ReportMissingTypeMismatchAndDelegateResults()
    {
        using var temp = new TempRoot();
        var (store, atomic) = CreateStore(temp.State);
        var entity = new EntityRef("sunrise", "state");
        var missingDelegateCalled = false;

        var missing = await atomic.UpdateAsync<Counter>(
            entity,
            _ =>
            {
                missingDelegateCalled = true;
                return new Counter("unused", 0);
            }).ConfigureAwait(false);
        missing.Status.Should().Be(StoreWriteStatus.Missing);
        missing.Revision.Should().Be(0);
        missing.Value.Should().BeNull();
        missingDelegateCalled.Should().BeFalse();

        var added = await atomic.TryAddAsync(entity, new Counter("v", 1)).ConfigureAwait(false);
        added.Status.Should().Be(StoreWriteStatus.Written);
        added.Revision.Should().Be(1);
        added.Value.Should().Be(new Counter("v", 1));

        var duplicate = await atomic.TryAddAsync(entity, new Counter("dup", 9)).ConfigureAwait(false);
        duplicate.Status.Should().Be(StoreWriteStatus.AlreadyExists);
        duplicate.Revision.Should().Be(0);
        duplicate.Value.Should().BeNull();

        var wrongTypeAdd = await atomic.TryAddAsync(entity, new Other("other")).ConfigureAwait(false);
        wrongTypeAdd.Status.Should().Be(StoreWriteStatus.TypeMismatch);
        wrongTypeAdd.Revision.Should().Be(0);
        wrongTypeAdd.Value.Should().BeNull();

        var updated = await atomic.UpdateAsync<Counter>(
            entity,
            current => new Counter(current.Label + "!", current.Count + 1)).ConfigureAwait(false);
        updated.Status.Should().Be(StoreWriteStatus.Written);
        updated.Revision.Should().Be(2);
        updated.Value.Should().Be(new Counter("v!", 2));
        (await store.GetAsync<Counter>(entity).ConfigureAwait(false))
            .Should().Be(new Counter("v!", 2));

        var unchanged = await atomic.UpdateAsync<Counter>(entity, current => current).ConfigureAwait(false);
        unchanged.Status.Should().Be(StoreWriteStatus.Written);
        unchanged.Revision.Should().Be(3);
        unchanged.Value.Should().Be(new Counter("v!", 2));

        var wrongTypeUpdate = await atomic.UpdateAsync<Other>(
            entity,
            _ => new Other("nope")).ConfigureAwait(false);
        wrongTypeUpdate.Status.Should().Be(StoreWriteStatus.TypeMismatch);
        wrongTypeUpdate.Revision.Should().Be(0);
        wrongTypeUpdate.Value.Should().BeNull();

        await FluentActions.Awaiting(() => atomic.UpdateAsync<Counter>(entity, _ => null!))
            .Should().ThrowAsync<ArgumentNullException>();
        (await store.GetAsync<Counter>(entity).ConfigureAwait(false))
            .Should().Be(new Counter("v!", 2));

        var afterFailedWrite = await atomic.UpdateAsync<Counter>(
            entity,
            current => current with { Count = current.Count + 1 }).ConfigureAwait(false);
        afterFailedWrite.Revision.Should().Be(4);
        afterFailedWrite.Value.Should().Be(new Counter("v!", 3));
    }

    [Fact]
    public async Task Delete_ReportsPresenceAndRemovesStoredValue()
    {
        using var temp = new TempRoot();
        var (store, atomic) = CreateStore(temp.State);
        var entity = new EntityRef("sunrise", "state");

        (await store.DeleteAsync<Counter>(entity).ConfigureAwait(false)).Should().BeFalse();
        await atomic.TryAddAsync(entity, new Counter("delete", 0)).ConfigureAwait(false);
        (await store.DeleteAsync<Counter>(entity).ConfigureAwait(false)).Should().BeTrue();
        (await store.GetAsync<Counter>(entity).ConfigureAwait(false)).Should().BeNull();
        (await atomic.UpdateAsync<Counter>(entity, current => current).ConfigureAwait(false))
            .Status.Should().Be(StoreWriteStatus.Missing);
        (await store.DeleteAsync<Counter>(entity).ConfigureAwait(false)).Should().BeFalse();
    }

    [Fact]
    public async Task Cancellation_PreCancelledAndWaitingForLock_DoNotWrite()
    {
        using var temp = new TempRoot();
        var (store, atomic) = CreateStore(temp.State);
        var entity = new EntityRef("sunrise", "state");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await FluentActions.Awaiting(
                () => atomic.TryAddAsync(entity, new Counter("cancelled", 0), cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => store.GetAsync<Counter>(entity, cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        Directory.Exists(Path.Combine(temp.State, "store")).Should().BeFalse();

        var storeRoot = Path.Combine(temp.State, "store");
        Directory.CreateDirectory(storeRoot);
        var lockPath = Path.Combine(storeRoot, ".store.lock");
        using (new FileStream(
            lockPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            await FluentActions.Awaiting(
                    () => atomic.TryAddAsync(entity, new Counter("waiting", 0), timeout.Token))
                .Should().ThrowAsync<OperationCanceledException>();
        }

        var added = await atomic.TryAddAsync(entity, new Counter("released", 1)).ConfigureAwait(false);
        added.Status.Should().Be(StoreWriteStatus.Written);
        added.Value.Should().Be(new Counter("released", 1));
    }

    [Fact]
    public async Task LeftoverTemporaryFiles_AreCleanedBeforeMutation()
    {
        using var temp = new TempRoot();
        var storeRoot = Path.Combine(temp.State, "store");
        Directory.CreateDirectory(storeRoot);
        var leftover = Path.Combine(storeRoot, "deadbeef.json.0123456789abcdef.tmp");
        await File.WriteAllTextAsync(leftover, "crashed write").ConfigureAwait(false);
        var (_, atomic) = CreateStore(temp.State);

        var added = await atomic.TryAddAsync(
            new EntityRef("sunrise", "state"),
            new Counter("clean", 0)).ConfigureAwait(false);

        added.Status.Should().Be(StoreWriteStatus.Written);
        File.Exists(leftover).Should().BeFalse();
    }

    [Fact]
    public async Task LockPath_RejectsSymbolicLinks()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new TempRoot();
        var storeRoot = Path.Combine(temp.State, "store");
        Directory.CreateDirectory(storeRoot);
        var target = Path.Combine(temp.Root, "target.txt");
        await File.WriteAllTextAsync(target, "untouched").ConfigureAwait(false);
        var lockPath = Path.Combine(storeRoot, ".store.lock");
        File.CreateSymbolicLink(lockPath, target);
        var (_, atomic) = CreateStore(temp.State);

        await FluentActions.Awaiting(
                () => atomic.TryAddAsync(
                    new EntityRef("sunrise", "state"),
                    new Counter("link", 0)))
            .Should().ThrowAsync<IOException>();
        (await File.ReadAllTextAsync(target).ConfigureAwait(false)).Should().Be("untouched");
    }

    [Fact]
    public async Task Bounds_AreEnforcedOnAtomicInsertAndUpdate()
    {
        using var temp = new TempRoot();
        var (store, atomic) = CreateStore(temp.State);
        var maxKeyBytes = ConstantInt("MaxEntityKeyBytes");
        var maxValueBytes = ConstantInt("MaxValueBytes");
        var entity = new EntityRef("sunrise", "state");
        var oversizedKey = new EntityRef("sunrise", new string('k', maxKeyBytes));
        var oversizedValue = new Counter(new string('x', maxValueBytes + 70_000), 0);

        await FluentActions.Awaiting(
                () => atomic.TryAddAsync(oversizedKey, new Counter("key", 0)))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(
                () => atomic.UpdateAsync<Counter>(oversizedKey, current => current))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => atomic.TryAddAsync(entity, oversizedValue))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*byte store value limit*");
        (await store.GetAsync<Counter>(entity).ConfigureAwait(false)).Should().BeNull();

        await atomic.TryAddAsync(entity, new Counter("small", 1)).ConfigureAwait(false);
        await FluentActions.Awaiting(
                () => atomic.UpdateAsync<Counter>(entity, _ => oversizedValue))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*byte store value limit*");
        (await store.GetAsync<Counter>(entity).ConfigureAwait(false))
            .Should().Be(new Counter("small", 1));
    }

    [Fact]
    public async Task Capacity_RefusesAtomicInsertWhenFull()
    {
        using var temp = new TempRoot();
        var storeRoot = Path.Combine(temp.State, "store");
        Directory.CreateDirectory(storeRoot);
        var maxEntities = ConstantInt("MaxEntities");
        for (var index = 0; index < maxEntities; index++)
        {
            await File.WriteAllBytesAsync(
                Path.Combine(storeRoot, $"{index:x64}.json"),
                []).ConfigureAwait(false);
        }

        var (_, atomic) = CreateStore(temp.State);
        await FluentActions.Awaiting(
                () => atomic.TryAddAsync(
                    new EntityRef("sunrise", "overflow"),
                    new Counter("full", 0)))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*full*");
    }

    private static (IStore Store, IStoreAtomic Atomic) CreateStore(string stateRoot)
    {
        var constructor = StoreType.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            [typeof(string)],
            null)!;
        var instance = constructor.Invoke([stateRoot]);
        return ((IStore)instance, (IStoreAtomic)instance);
    }

    private static int ConstantInt(string name) =>
        (int)StoreType.GetField(
            name,
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetRawConstantValue()!;

    public sealed record Counter(string Label, int Count);

    public sealed record Other(string Label);
}
