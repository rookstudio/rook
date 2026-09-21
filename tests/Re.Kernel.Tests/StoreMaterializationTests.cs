using System.Text;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The fourth source family: bytes the store already holds under their own digest are placed
/// at a target by address alone, reaching nothing outside the machine. It is how a repair restores a
/// pack override deleted from a live instance — the archive that first carried it need not be present,
/// because its bytes were admitted to the store when it was staged.</summary>
public sealed class StoreMaterializationTests : IDisposable
{
    private const string Target = "overrides/mods/example.jar";
    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("bytes the store already holds");

    private readonly StoreWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task AnAdmittedBlobIsPlacedAtItsTargetByAddressAlone()
    {
        var id = await AdmitAsync(Bytes);
        var step = Step(id.ToString());
        using var handle = await Broker(id.ToString()).IssueAsync(step, CancellationToken.None);

        await _world.Realm.MaterializeFromStoreAsync(
            handle, step.Id, Target, Source(id.ToString()), CancellationToken.None);

        System.IO.File.ReadAllBytes(_world.At(Target)).Should().Equal(Bytes);
    }

    [Fact]
    public async Task ABlobTheStoreDoesNotHoldIsRefused()
    {
        var absent = "sha256:" + new string('a', 64);
        var step = Step(absent);
        using var handle = await Broker(absent).IssueAsync(step, CancellationToken.None);

        var materialize = () => _world.Realm.MaterializeFromStoreAsync(
            handle, step.Id, Target, Source(absent), CancellationToken.None);

        (await materialize.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*store-missing-blob*");
    }

    [Fact]
    public async Task AReadOfAnUnknownDigestIsRefused()
    {
        const string garbled = "store/not-a-digest";
        var step = Step(garbled);
        using var handle = await Broker(garbled).IssueAsync(step, CancellationToken.None);

        var materialize = () => _world.Realm.MaterializeFromStoreAsync(
            handle, step.Id, Target, Source(garbled), CancellationToken.None);

        (await materialize.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*unknown-digest*");
    }

    [Fact]
    public async Task AWriteNobodyGrantedIsRefused()
    {
        var id = await AdmitAsync(Bytes);
        // A handle that holds only the store read, never a write to the target: the realm demands
        // the write and finds nothing in the handle covering it, so the write is refused before a
        // byte is placed even though the store read is fully granted.
        var broker = new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
        {
            ["store"] = [id.ToString()],
        });
        var readOnly = new StepEnvelope(
            new StepId(Target),
            [Source(id.ToString())],
            Reversibility.Compensable,
            Interruptible: true,
            new Payload("test/materialize@1", default));
        using var handle = await broker.IssueAsync(readOnly, CancellationToken.None);

        var materialize = () => _world.Realm.MaterializeFromStoreAsync(
            handle, readOnly.Id, Target, Source(id.ToString()), CancellationToken.None);

        (await materialize.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*write of fs*");
    }

    private async Task<BlobId> AdmitAsync(byte[] bytes)
    {
        var scratch = Path.Combine(Path.GetTempPath(), $"re-admit-{Guid.NewGuid():n}");
        await System.IO.File.WriteAllBytesAsync(scratch, bytes);
        return await _world.Realm.Store.AdmitAsync(scratch, "sha256", CancellationToken.None);
    }

    // A store grant covers the exact content-addressed id the plan declared, not a prefix: a blob
    // address is separated by ':' and has no path boundary a prefix could stop on, so production
    // grants each declared id verbatim (ReconciliationWorkflow.StoreGrantsOf).
    private static CapabilityBroker Broker(string storeGrant) =>
        new(new Dictionary<string, IReadOnlyList<string>>
        {
            ["fs"] = ["overrides/"],
            ["store"] = [storeGrant],
        });

    private static StepEnvelope Step(string blob) => new(
        new StepId(Target),
        [Source(blob), new Effect("fs", Target, Write: true)],
        Reversibility.Compensable,
        Interruptible: true,
        new Payload("test/materialize@1", default));

    private static Effect Source(string blob) =>
        new("store", blob, Write: false, ExactBytes: Bytes.LongLength);

    /// <summary>A throwaway realm for asserting a stored blob reaches the world.</summary>
    private sealed class StoreWorld : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), $"re-store-world-{Guid.NewGuid():n}");

        public StoreWorld() => Realm = new LocalRealm(
            Path.Combine(_root, "world"), Path.Combine(_root, "stage"), Path.Combine(_root, "store"));

        public LocalRealm Realm { get; }

        public string At(string target) =>
            Path.Combine(_root, "world", target.Replace('/', Path.DirectorySeparatorChar));

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
