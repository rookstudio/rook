using FluentAssertions;
using Re.Application.Saving;
using Re.Product;
using Re.Testing;

namespace Re.Application.Tests.Saving;

/// <summary>Save manifests are the platform's durable content references. A collector receives
/// only valid blob tokens, deduplicated across every snapshot, and a deleted manifest stops
/// pinning its bytes on the next read.</summary>
public sealed class SaveContentReferencesTests
{
    [Fact]
    public async Task References_are_unique_valid_blob_tokens_from_every_snapshot()
    {
        var store = new InMemoryStore();
        var manifests = new SaveSnapshotStore(store);
        var first = Blob('a');
        var second = Blob('b');
        await manifests.SaveAsync(Snapshot("one", "main", [first, first, "not-a-blob"]));
        await manifests.SaveAsync(Snapshot("two", "other", [second, first]));

        var references = await new SaveContentReferences(store).ListReferencedAsync();

        references.Should().Equal(first, second);
    }

    [Fact]
    public async Task Deleting_the_last_manifest_stops_pinning_its_bytes()
    {
        var store = new InMemoryStore();
        var manifests = new SaveSnapshotStore(store);
        var blob = Blob('c');
        var snapshot = Snapshot("only", "main", [blob]);
        await manifests.SaveAsync(snapshot);

        var references = new SaveContentReferences(store);
        (await references.ListReferencedAsync()).Should().Equal(blob);

        await manifests.DeleteAsync(snapshot.Id);

        (await references.ListReferencedAsync()).Should().BeEmpty();
    }

    private static SaveSnapshot Snapshot(string id, string instanceId, string[] blobs) => new()
    {
        Id = SaveSnapshotStore.Key("eco:test", instanceId, id),
        GameId = "eco:test",
        InstanceId = instanceId,
        SnapshotId = id,
        CreatedUtc = "2026-01-01T00:00:00Z",
        Entries = [.. blobs.Select((blob, index) =>
            new SaveSnapshotEntry($"saves/file-{index}.dat", blob, 1))],
    };

    private static string Blob(char digit) => "sha256:" + new string(digit, 64);
}
