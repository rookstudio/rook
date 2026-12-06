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
            Directory.Delete(secondStage, recursive: true);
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
            """
            {
              "schemaVersion": 1,
              "operation": "module-install",
              "state": "prepared",
              "entries": [
                {
                  "target": "TARGET",
                  "staged": "STAGED",
                  "backup": "BACKUP",
                  "targetExisted": true
                }
              ]
            }
            """.Replace("TARGET", target, StringComparison.Ordinal)
                .Replace("STAGED", Path.Combine(root.Path, "gone"), StringComparison.Ordinal)
                .Replace("BACKUP", backup, StringComparison.Ordinal));

        DeliveryTransaction.Recover(root.Journal);

        File.ReadAllText(Path.Combine(target, "value")).Should().Be("old");
        Directory.Exists(backup).Should().BeFalse();
        Directory.EnumerateFiles(root.Journal, "*.json").Should().BeEmpty();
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
                    Directory.Delete(Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
            }
        }
    }
}
