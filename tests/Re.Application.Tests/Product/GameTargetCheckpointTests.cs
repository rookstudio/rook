using FluentAssertions;
using Re.Product;

namespace Re.Application.Tests.Product;

public sealed class GameTargetCheckpointTests
{
    [Fact]
    public async Task CheckpointRestoresAChangedFileAndVerifiesBytes()
    {
        var root = NewRoot();
        try
        {
            var file = Path.Combine(root, "profile.json");
            await File.WriteAllTextAsync(file, "before");
            var game = new CheckpointGame(root);
            var statuses = new GameStatusRegistry();
            statuses.Add(game);
            var targets = new GameTargetRegistry(statuses);
            var checkpoints = new GameTargetCheckpoints(
                targets, statuses, Path.Combine(root, "checkpoints"));

            var checkpoint = await checkpoints.CreateAsync(
                game.Id, "default", "before apply");
            await File.WriteAllTextAsync(file, "after");

            var restored = await checkpoints.RestoreAsync(checkpoint.Id);

            restored.Failures.Should().BeEmpty();
            restored.Files.Should().Be(1);
            (await File.ReadAllTextAsync(file)).Should().Be("before");
            (await checkpoints.ListAsync(game.Id, "default"))
                .Should().ContainSingle(item => item.Id == checkpoint.Id);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task TargetWithoutBackupDeclarationRefusesCheckpoint()
    {
        var root = NewRoot();
        try
        {
            var game = new CheckpointGame(root, declareBackup: false);
            var statuses = new GameStatusRegistry();
            statuses.Add(game);
            var targets = new GameTargetRegistry(statuses);
            var checkpoints = new GameTargetCheckpoints(
                targets, statuses, Path.Combine(root, "checkpoints"));

            var action = () => checkpoints.CreateAsync(game.Id, "default", "test");

            await action.Should().ThrowAsync<GameTargetException>()
                .Where(exception => exception.Code == GameTargetErrorCodes.NoCheckpoint);
        }
        finally
        {
            Delete(root);
        }
    }

    private static string NewRoot()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "rook-checkpoint-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Delete(string root)
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class CheckpointGame(string root, bool declareBackup = true)
        : IGameStatus, IBackupGame
    {
        public string Id => "eco:checkpoint";
        public string DisplayName => "Checkpoint";
        public string GameId => Id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(
                Id, DisplayName, Ready: true, Summary: "ready", Steps: [])
            {
                Targets =
                [
                    new GameTarget(
                        Id, DisplayName, "default", "Default",
                        GameTargetKind.Profile, GameTargetIsolation.Switched,
                        null, 0, Active: true)
                    {
                        Capabilities = declareBackup
                            ? [GameTargetCapabilities.Backup]
                            : [],
                        CheckpointSets = ["default"],
                    },
                ],
            });

        public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupSet>>(
            [
                new BackupSet(
                    "default",
                    "Default",
                    root,
                    [new BackupItem(Path.Combine(root, "profile.json"), BackupContentClass.Metadata)]),
            ]);

        public Task<BackupRestoreResult> RestoreAsync(
            BackupRestoreContext context, CancellationToken ct = default) =>
            Task.FromResult(new BackupRestoreResult(0, 0, [], []));
    }
}
