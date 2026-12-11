using FluentAssertions;
using Re.Application.Saving;
using Re.Kernel;
using Re.Product;
using Re.Testing;

namespace Re.Application.Tests.Saving;

public sealed class SaveSnapshotWorkflowTests
{
    [Fact]
    public async Task CaptureRestoreAndSafetyAreReversible()
    {
        using var temp = new TempWorkspace();
        var game = new FakeSaveGame(temp);
        var engine = new SaveSnapshotWorkflow(new InMemoryStore(), temp.Workspace);
        temp.Write("saves/World/level.dat", "v1");
        temp.Write("config/settings.txt", "one");

        var capture = await engine.CaptureAsync(game, "main", "before");

        capture.Snapshot.Entries.Should().HaveCount(2);
        capture.Snapshot.Automatic.Should().BeFalse();
        temp.Read("saves/World/level.dat").Should().Be("v1");

        temp.Write("saves/World/level.dat", "v2");
        temp.Write("config/settings.txt", "two");

        var refusal = await FluentActions.Awaiting(() =>
                engine.RestoreAsync(game, "main", capture.Snapshot.SnapshotId))
            .Should().ThrowAsync<SaveException>();
        refusal.Which.Code.Should().Be(SaveErrorCodes.ConfirmationRequired);
        temp.Read("saves/World/level.dat").Should().Be("v2");

        var restore = await engine.RestoreAsync(
            game, "main", capture.Snapshot.SnapshotId, confirmed: true);

        restore.Files.Should().Be(2);
        restore.SafetySnapshot.Should().NotBeNullOrWhiteSpace();
        temp.Read("saves/World/level.dat").Should().Be("v1");
        temp.Read("config/settings.txt").Should().Be("one");

        var listed = await engine.ListAsync(game, "main");
        listed.Should().HaveCount(2);
        listed.Should().Contain(snapshot => snapshot.Automatic);
    }

    [Fact]
    public async Task RetentionPrunesOldManifestsButKeepsTheirBytesAddressable()
    {
        using var temp = new TempWorkspace();
        var game = new FakeSaveGame(temp) { Retention = 2 };
        var engine = new SaveSnapshotWorkflow(new InMemoryStore(), temp.Workspace);
        temp.Write("saves/World/level.dat", "one");

        var first = await engine.CaptureAsync(game, "main");
        await Task.Delay(10);
        var second = await engine.CaptureAsync(game, "main");
        await Task.Delay(10);
        var third = await engine.CaptureAsync(game, "main");

        third.Pruned.Should().Be(1);
        var listed = await engine.ListAsync(game, "main");
        listed.Should().HaveCount(2);
        listed.Select(snapshot => snapshot.SnapshotId)
            .Should().BeEquivalentTo([second.Snapshot.SnapshotId, third.Snapshot.SnapshotId]);
        listed.Should().NotContain(snapshot => snapshot.SnapshotId == first.Snapshot.SnapshotId);
    }

    [Fact]
    public async Task RestoreRefusesAManifestWhoseBlobsAreGone()
    {
        using var temp = new TempWorkspace();
        var game = new FakeSaveGame(temp);
        var store = new InMemoryStore();
        var engine = new SaveSnapshotWorkflow(store, temp.Workspace);
        var manifests = new SaveSnapshotStore(store);
        var snapshot = Snapshot("missing", "saves/World/level.dat",
            "sha256:" + new string('a', 64));
        await manifests.SaveAsync(snapshot);

        var failure = await FluentActions.Awaiting(() =>
                engine.RestoreAsync(game, "main", snapshot.SnapshotId, confirmed: true))
            .Should().ThrowAsync<SaveException>();
        failure.Which.Code.Should().Be(SaveErrorCodes.IncompleteSnapshot);
    }

    [Fact]
    public async Task RestoreRefusesATargetOutsideTheCurrentRoots()
    {
        using var temp = new TempWorkspace();
        var game = new FakeSaveGame(temp);
        var store = new InMemoryStore();
        var engine = new SaveSnapshotWorkflow(store, temp.Workspace);
        temp.Write("saves/World/level.dat", "live");
        var capture = await engine.CaptureAsync(game, "main");
        var blob = capture.Snapshot.Entries.Single().Blob;

        var manifests = new SaveSnapshotStore(store);
        var malicious = capture.Snapshot with
        {
            Id = SaveSnapshotStore.Key(game.GameId, "main", "malicious"),
            SnapshotId = "malicious",
            Entries = [new SaveSnapshotEntry("saves/../../outside.txt", blob, 4)],
        };
        await manifests.SaveAsync(malicious);

        var failure = await FluentActions.Awaiting(() =>
                engine.RestoreAsync(game, "main", "malicious", confirmed: true))
            .Should().ThrowAsync<SaveException>();
        failure.Which.Code.Should().Be(SaveErrorCodes.TargetOutsideRoots);
        File.Exists(Path.Combine(temp.Root, "outside.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteIsGatedAndRemovesOnlyTheManifest()
    {
        using var temp = new TempWorkspace();
        var game = new FakeSaveGame(temp);
        var engine = new SaveSnapshotWorkflow(new InMemoryStore(), temp.Workspace);
        temp.Write("saves/World/level.dat", "one");
        var capture = await engine.CaptureAsync(game, "main");

        var refusal = await FluentActions.Awaiting(() =>
                engine.DeleteAsync(game, "main", capture.Snapshot.SnapshotId))
            .Should().ThrowAsync<SaveException>();
        refusal.Which.Code.Should().Be(SaveErrorCodes.ConfirmationRequired);

        var deleted = await engine.DeleteAsync(
            game, "main", capture.Snapshot.SnapshotId, confirmed: true);
        deleted.SnapshotId.Should().Be(capture.Snapshot.SnapshotId);
        (await engine.ListAsync(game, "main")).Should().BeEmpty();
    }

    private static SaveSnapshot Snapshot(string id, string target, string blob) => new()
    {
        Id = SaveSnapshotStore.Key("eco:test", "main", id),
        GameId = "eco:test",
        InstanceId = "main",
        SnapshotId = id,
        CreatedUtc = "2026-01-01T00:00:00Z",
        Entries = [new SaveSnapshotEntry(target, blob, 4)],
    };

    [Fact]
    public async Task ANullRootListIsAnInvalidSaveSet()
    {
        using var temp = new TempWorkspace();
        var game = new FakeSaveGame(temp) { NullRoots = true };
        var engine = new SaveSnapshotWorkflow(new InMemoryStore(), temp.Workspace);

        var action = () => engine.CaptureAsync(game, "main");

        var error = await action.Should().ThrowAsync<SaveException>();
        error.Which.Code.Should().Be(SaveErrorCodes.InvalidSaveSet);
    }

    private sealed class FakeSaveGame(TempWorkspace temp) : ISaveGame
    {
        public int Retention { get; init; } = 10;

        public bool NullRoots { get; init; }

        public string GameId => "eco:test";

        public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SaveSet>>([Set()]);

        public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
            Task.FromResult<SaveSet?>(instanceId == "main" ? Set() : null);

        private SaveSet Set() => new(
            GameId,
            "main",
            "Test game",
            "1.0",
            NullRoots
                ? null!
                :
            [
                new SaveRoot("saves", Path.Combine(temp.Root, "saves")),
                new SaveRoot("config", Path.Combine(temp.Root, "config")),
            ],
            Retention);
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(), "re-save-tests", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
            Workspace = new KernelWorkspace(Path.Combine(Root, "kernel"));
            Directory.CreateDirectory(Workspace.World);
            Directory.CreateDirectory(Workspace.Stage);
            Directory.CreateDirectory(Workspace.Store);
        }

        public string Root { get; }

        public KernelWorkspace Workspace { get; }

        public void Write(string relative, string content)
        {
            var path = Path.Combine(
                Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public string Read(string relative) => File.ReadAllText(Path.Combine(
            Root, relative.Replace('/', Path.DirectorySeparatorChar)));

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
