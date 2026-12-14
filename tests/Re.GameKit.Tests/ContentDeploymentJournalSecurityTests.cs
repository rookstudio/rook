using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

/// <summary>A deployment journal is data on disk, not a capability. Recovery must not let a crafted
/// undo path or folder name move or delete a path the deployment never owned.</summary>
public sealed class ContentDeploymentJournalSecurityTests
{
    [Fact]
    public void AnEmptyJournalIsAnInterruptedRunWithNoEffects()
    {
        using var tree = new TempTree();
        var state = Path.Combine(tree.Root, "state");
        Directory.CreateDirectory(state);
        File.WriteAllText(
            Path.Combine(state, ContentDeploymentStore.JournalName),
            string.Empty);

        var parsed = ContentDeploymentJournal.Read(state);

        parsed.Should().NotBeNull();
        parsed!.Entries.Should().BeEmpty();
        parsed.Done.Should().BeEmpty();
        parsed.Closed.Should().BeFalse();
    }

    [Fact]
    public void UndoKeepsAnIdenticalTargetAndDropsTheDuplicateUndoCopy()
    {
        using var tree = new TempTree();
        var game = Path.Combine(tree.Root, "game");
        var state = Path.Combine(tree.Root, "state");
        var undo = Path.Combine(state, "backups", "op", "undo-0");
        var target = Path.Combine(game, "file.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(undo)!);
        Directory.CreateDirectory(game);
        File.WriteAllText(undo, "same bytes");
        File.WriteAllText(target, "same bytes");
        var entries = new Dictionary<int, ContentJournalOperation>
        {
            [0] = new(
                ContentDeploymentOperationKinds.Backup,
                "game",
                "file.bin",
                EntryId: "entry",
                ExpectedSha256: null,
                UndoPath: "backups/op/undo-0"),
        };

        ContentDeploymentExecutor.Undo(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game"] = game },
            state,
            entries,
            new HashSet<int> { 0 });

        File.ReadAllText(target).Should().Be("same bytes");
        File.Exists(undo).Should().BeFalse(
            "the copy-based move already left the target in place");
    }

    [Fact]
    public async Task AnEmptyJournalDoesNotBlockTheNextApply()
    {
        using var fixture = new DeploymentFixture();
        Directory.CreateDirectory(fixture.State);
        var journal = Path.Combine(fixture.State, ContentDeploymentStore.JournalName);
        File.WriteAllText(journal, string.Empty);

        var recovery = await fixture.Engine().RecoverAsync("instance");
        recovery.Outcome.Should().Be(ContentDeploymentRecoveryOutcomes.RolledBack);
        File.Exists(journal).Should().BeFalse();

        var source = fixture.WriteSource("a.bin", "content");
        var engine = fixture.Engine();
        var desired = fixture.Desired("a.bin", source);
        var plan = await engine.PlanAsync("instance", [desired]);
        var apply = await engine.ApplyAsync(
            "instance",
            [desired],
            DeploymentFixture.Confirmed(plan.PlanHash));
        apply.Applied.Should().BeTrue();
        fixture.ReadTarget("a.bin").Should().Be("content");
    }

    [Fact]
    public void AJournalOperationIdOutsideTheBackupDirectoryIsRefused()
    {
        using var tree = new TempTree();
        var state = Path.Combine(tree.Root, "state");
        Directory.CreateDirectory(state);
        File.WriteAllText(
            Path.Combine(state, ContentDeploymentStore.JournalName),
            "{\"type\":\"header\",\"version\":1,\"operationId\":\"../victim\","
            + "\"planHash\":\"abc\",\"count\":0}\n");

        var read = () => ContentDeploymentJournal.Read(state);

        (read.Should().Throw<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentDeploymentErrorCodes.JournalInvalid);
    }

    [Fact]
    public void AnUndoPathOutsideTheStateDirectoryIsRefused()
    {
        using var tree = new TempTree();
        var game = Path.Combine(tree.Root, "game");
        var state = Path.Combine(tree.Root, "state");
        var victim = Path.Combine(tree.Root, "victim.txt");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(state);
        File.WriteAllText(victim, "keep");
        var entries = new Dictionary<int, ContentJournalOperation>
        {
            [0] = new(
                ContentDeploymentOperationKinds.Delete,
                "game",
                "victim.txt",
                EntryId: "entry",
                ExpectedSha256: null,
                UndoPath: "../victim.txt"),
        };
        var roots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["game"] = game,
        };

        var undo = () => ContentDeploymentExecutor.Undo(
            roots, state, entries, new HashSet<int> { 0 });

        undo.Should().Throw<ContentCapabilityException>()
            .WithMessage("*could not be rolled back*");
        File.ReadAllText(victim).Should().Be("keep");
        File.Exists(Path.Combine(game, "victim.txt")).Should().BeFalse();
    }

    [Fact]
    public void RecoveryDoesNotPruneAnEmptyFolderOutsideEveryRoot()
    {
        using var tree = new TempTree();
        var game = Path.Combine(tree.Root, "game");
        var state = Path.Combine(tree.Root, "state");
        var outside = Path.Combine(tree.Root, "outside-empty");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(outside);
        var roots = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["game"] = game,
        };

        ContentDeploymentExecutor.Undo(
            roots,
            state,
            new Dictionary<int, ContentJournalOperation>(),
            new HashSet<int>(),
            [outside]);

        Directory.Exists(outside).Should().BeTrue(
            "a journal may name only folders below a declared root");
    }

    [Fact]
    public void AnUndoPathThroughASymlinkedBackupDirectoryIsRefused()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var state = Path.Combine(tree.Root, "state");
        var outside = Path.Combine(tree.Root, "outside");
        Directory.CreateDirectory(state);
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(state, "backups"), outside);

        var lookup = () => ContentDeploymentStore.BackupFull(state, "backups/0");

        lookup.Should().Throw<ContentCapabilityException>()
            .WithMessage("*symbolic link*");
    }
}
