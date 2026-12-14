using System.Text.Json;
using FluentAssertions;
using Re.GameKit;

namespace Re.GameKit.Tests;

/// <summary>The delivery transaction is the crash boundary for module installs and launcher
/// updates: a commit is all-or-nothing, a planned target without a backup is refused, and an
/// interrupted journal is rolled back from the filesystem on the next operation.</summary>
public sealed class DeliveryTransactionTests
{
    [Fact]
    public void Commit_moves_paths_and_retains_the_previous_copy()
    {
        using var root = new Root();
        var target = Path.Combine(root.Path, "module");
        var staged = Path.Combine(root.Path, "staged");
        var backup = Path.Combine(root.Path, ".backups", "module", "1");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(staged);
        File.WriteAllText(Path.Combine(target, "version"), "1");
        File.WriteAllText(Path.Combine(staged, "version"), "2");

        using (var transaction = DeliveryTransaction.Begin(
                   root.Journal, "module-install"))
        {
            transaction.Plan(target, staged, backup);
            transaction.Commit();
        }

        File.ReadAllText(Path.Combine(target, "version")).Should().Be("2");
        File.ReadAllText(Path.Combine(backup, "version")).Should().Be("1");
        Directory.Exists(staged).Should().BeFalse();
        Directory.EnumerateFiles(root.Journal, "*.json").Should().BeEmpty();
    }

    [Fact]
    public void A_mid_commit_failure_restores_every_moved_path()
    {
        using var root = new Root();
        var first = Path.Combine(root.Path, "first");
        var firstStage = Path.Combine(root.Path, "first.stage");
        var second = Path.Combine(root.Path, "second");
        var secondStage = Path.Combine(root.Path, "second.stage");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(firstStage);
        Directory.CreateDirectory(second);
        Directory.CreateDirectory(secondStage);
        File.WriteAllText(Path.Combine(first, "value"), "old-first");
        File.WriteAllText(Path.Combine(firstStage, "value"), "new-first");
        File.WriteAllText(Path.Combine(second, "value"), "old-second");
        File.WriteAllText(Path.Combine(secondStage, "value"), "new-second");

        using (var transaction = DeliveryTransaction.Begin(
                   root.Journal, "module-install"))
        {
            transaction.Plan(first, firstStage, Path.Combine(root.Path, "first.backup"));
            transaction.Plan(second, secondStage, Path.Combine(root.Path, "second.backup"));
            TestDirectory.Delete(secondStage);
            var commit = () => transaction.Commit();

            commit.Should().Throw<IOException>();
            File.ReadAllText(Path.Combine(first, "value")).Should().Be("old-first");
            File.ReadAllText(Path.Combine(second, "value")).Should().Be("old-second");
            Directory.Exists(Path.Combine(root.Path, "first.backup")).Should().BeFalse();
            Directory.Exists(Path.Combine(root.Path, "second.backup")).Should().BeFalse();
        }
    }

    [Fact]
    public void A_prepared_journal_is_rolled_back_on_the_next_recovery()
    {
        using var root = new Root();
        var target = Path.Combine(root.Path, "module");
        var backup = Path.Combine(root.Path, "module.previous");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(target, "value"), "new");
        File.WriteAllText(Path.Combine(backup, "value"), "old");
        Directory.CreateDirectory(root.Journal);
        File.WriteAllText(
            Path.Combine(root.Journal, "crashed.json"),
            JsonSerializer.Serialize(
                new
                {
                    schemaVersion = 1,
                    operation = "module-install",
                    state = "prepared",
                    entries = new[]
                    {
                        new
                        {
                            target,
                            staged = Path.Combine(root.Path, "gone"),
                            backup,
                            targetExisted = true,
                        },
                    },
                },
                AtomicFile.JsonOptions));

        DeliveryTransaction.Recover(root.Journal);

        File.ReadAllText(Path.Combine(target, "value")).Should().Be("old");
        Directory.Exists(backup).Should().BeFalse();
        Directory.EnumerateFiles(root.Journal, "*.json").Should().BeEmpty();
    }

    [Fact]
    public void A_recovery_journal_cannot_delete_a_path_outside_its_root()
    {
        using var root = new Root();
        var victim = Path.Combine(
            Path.GetTempPath(), "rook-journal-victim-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(victim, "keep");
        try
        {
            WriteJournal(
                root,
                "prepared",
                new
                {
                    target = victim,
                    staged = Path.Combine(root.Path, "gone"),
                    backup = (string?)null,
                    targetExisted = false,
                });

            var recover = () => DeliveryTransaction.Recover(root.Journal);

            recover.Should().Throw<IOException>().WithMessage("*outside transaction root*");
            File.ReadAllText(victim).Should().Be("keep");
        }
        finally
        {
            File.Delete(victim);
        }
    }

    [Fact]
    public void A_recovery_journal_cannot_cross_a_symlinked_parent()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var root = new Root();
        var outside = Path.Combine(
            Path.GetTempPath(), "rook-journal-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        var victim = Path.Combine(outside, "victim");
        File.WriteAllText(victim, "keep");
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "linked"), outside);
        try
        {
            WriteJournal(
                root,
                "prepared",
                new
                {
                    target = Path.Combine(root.Path, "linked", "victim"),
                    staged = Path.Combine(root.Path, "gone"),
                    backup = (string?)null,
                    targetExisted = false,
                });

            var recover = () => DeliveryTransaction.Recover(root.Journal);

            recover.Should().Throw<IOException>().WithMessage("*symbolic link*");
            File.ReadAllText(victim).Should().Be("keep");
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void A_recovery_journal_with_an_unknown_state_is_refused()
    {
        using var root = new Root();
        WriteJournal(root, "hand-edited", new
        {
            target = Path.Combine(root.Path, "module"),
            staged = Path.Combine(root.Path, "gone"),
            backup = (string?)null,
            targetExisted = false,
        });

        var recover = () => DeliveryTransaction.Recover(root.Journal);

        recover.Should().Throw<IOException>().WithMessage("*unsupported delivery journal*");
    }

    private static void WriteJournal(Root root, string state, object entry)
    {
        Directory.CreateDirectory(root.Journal);
        File.WriteAllText(
            Path.Combine(root.Journal, "crafted.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                operation = "module-install",
                state,
                entries = new[] { entry },
            }));
    }

    [Fact]
    public void A_concurrent_parent_swap_cannot_move_a_committed_path_outside_the_root()
    {
        if (!OperatingSystem.IsLinux())
            return;

        for (var iteration = 0; iteration < 30; iteration++)
        {
            using var root = new Root();
            using var outsideTree = new TempTree();
            var outside = outsideTree.Root;
            var parent = Path.Combine(root.Path, "parent");
            var parked = Path.Combine(root.Path, "parked");
            Directory.CreateDirectory(parent);
            var staged = Path.Combine(root.Path, "staged.txt");
            File.WriteAllText(staged, "payload");
            var target = Path.Combine(parent, "file.txt");

            using var transaction = DeliveryTransaction.Begin(root.Journal, "parent-swap");
            transaction.Plan(target, staged);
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
                        // Losing the race to the committer is expected.
                    }
                }
            });

            try
            {
                transaction.Commit();
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                // A refusal is the other correct outcome.
            }
            finally
            {
                stop.Cancel();
                swapper.Wait();
            }

            Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty(
                $"iteration {iteration} moved a file through a swapped parent");
        }
    }

    [Fact]
    public void A_second_operation_cannot_enter_the_same_root()
    {
        using var root = new Root();
        using var first = DeliveryTransaction.Begin(root.Journal, "first");

        var second = () => DeliveryTransaction.Begin(
            root.Journal,
            "second",
            TimeSpan.FromMilliseconds(50));

        second.Should().Throw<IOException>().WithMessage("*holds*");
    }

    private sealed class Root : IDisposable
    {
        public Root()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "rook-delivery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
            Journal = System.IO.Path.Combine(Path, ".transactions");
        }

        public string Path { get; }

        public string Journal { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    TestDirectory.Delete(Path);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
            }
        }
    }
}
