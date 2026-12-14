using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

/// <summary>Backup restores verify the recorded fingerprint and keep failing bytes visible; path
/// mutations on Linux stay anchored even while a parent directory is swapped for a link.</summary>
public sealed class ContentDeploymentIntegrityTests
{
    [Theory]
    [InlineData("truncate")]
    [InlineData("rewrite")]
    public async Task PurgeRefusesATamperedBackupAndKeepsItAsRemaining(string tamper)
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        fixture.WriteTarget("a.bin", "user edit");
        var source = fixture.WriteSource("a.bin", "ours");
        await engine.ApplyAsync(
            "instance",
            [fixture.Desired("a.bin", source)],
            await DeploymentFixture.ConfirmedForAsync(
                engine, [fixture.Desired("a.bin", source)]));

        var lockfile = ContentDeploymentStore.Read(fixture.State, "instance");
        var backup = lockfile.Backups.Should().ContainSingle().Subject;
        backup.Sha256.Should().Be(AtomicFile.Sha256("user edit"u8));
        backup.Size.Should().Be(9);
        backup.IsSymbolicLink.Should().BeFalse();
        var backupFull = ContentDeploymentStore.BackupFull(fixture.State, backup.BackupPath);
        File.Exists(backupFull).Should().BeTrue();

        var tampered = tamper == "truncate" ? "user" : "USER EDIT";
        File.WriteAllText(backupFull, tampered);

        var purge = await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        purge.Removed.Should().Be(1);
        File.Exists(fixture.Target("a.bin")).Should().BeFalse(
            "tampered backup bytes must never be restored over a target");
        File.ReadAllText(backupFull).Should().Be(tampered, "the evidence stays in the backup area");
        purge.Warnings.Should().Contain(warning =>
            warning.Contains("integrity check", StringComparison.Ordinal)
            && warning.Contains(backup.BackupPath, StringComparison.Ordinal));
        var manifest = Path.Combine(
            fixture.State, "backups", purge.OperationId, "manifest.json");
        File.Exists(manifest).Should().BeTrue();
        File.ReadAllText(manifest).Should().Contain(backup.BackupPath);
    }

    [Fact]
    public async Task PurgeRefusesALegacyBackupWithoutARecordedDigest()
    {
        using var fixture = new DeploymentFixture();
        var engine = fixture.Engine();
        Directory.CreateDirectory(fixture.Root);
        var backupFull = Path.Combine(fixture.State, "backups", "old", "0");
        Directory.CreateDirectory(Path.GetDirectoryName(backupFull)!);
        File.WriteAllText(backupFull, "preserved");
        ContentDeploymentStore.Write(
            fixture.State,
            new ContentDeploymentLockfile(
                1,
                "instance",
                ContentDeploymentMethods.Copy,
                [],
                [new ContentLockedBackup(
                    "game",
                    "a.bin",
                    "backups/old/0",
                    DateTimeOffset.UtcNow)]));

        var purge = await engine.PurgeAsync(
            "instance", new ContentDeploymentPurgeRequest("instance", Confirmed: true));

        File.Exists(fixture.Target("a.bin")).Should().BeFalse();
        File.ReadAllText(backupFull).Should().Be("preserved");
        purge.Warnings.Should().Contain(warning =>
            warning.Contains("no recorded digest", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AConcurrentParentSwapCannotRedirectAnApplyOutsideTheRoot()
    {
        if (!OperatingSystem.IsLinux())
            return;

        for (var iteration = 0; iteration < 20; iteration++)
        {
            using var fixture = new DeploymentFixture();
            using var outsideTree = new TempTree();
            var outside = outsideTree.Root;
            Directory.CreateDirectory(fixture.Root);
            var parent = Path.Combine(fixture.Root, "parent");
            var parked = Path.Combine(fixture.Root, "parked");
            Directory.CreateDirectory(parent);
            var source = fixture.WriteSource("file.bin", "payload");
            var desired = fixture.Desired("parent/file.bin", source);
            var engine = fixture.Engine();
            var plan = await engine.PlanAsync("instance", [desired]);
            using var stop = new CancellationTokenSource();
            var swapper = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        if (Directory.Exists(parent) && !Directory.Exists(parked))
                        {
                            Directory.Move(parent, parked);
                            Directory.CreateSymbolicLink(parent, outside);
                        }
                        else if (new DirectoryInfo(parent).LinkTarget is not null)
                        {
                            Directory.Delete(parent);
                        }

                        if (Directory.Exists(parked) && !Directory.Exists(parent))
                            Directory.Move(parked, parent);
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException)
                    {
                        // Losing the race to the committer is expected; the assertion below is
                        // about where the payload landed, not which side won.
                    }
                }
            });

            try
            {
                await engine.ApplyAsync(
                    "instance", [desired], DeploymentFixture.Confirmed(plan.PlanHash));
            }
            catch (Exception exception) when (exception is ContentCapabilityException
                or IOException
                or UnauthorizedAccessException)
            {
                // A refusal is the other correct outcome.
            }
            finally
            {
                stop.Cancel();
                await swapper;
            }

            Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty(
                $"iteration {iteration} wrote through a swapped parent");
        }
    }
}
