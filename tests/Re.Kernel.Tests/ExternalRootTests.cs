using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>A game's own absolute directory — a RimWorld <c>Config</c> folder, say — can be
/// journalled, written and deleted without loosening the realm's escape check: the host composition
/// declares the root, a step names it, and the realm confines every target beneath it exactly as it
/// confines the workspace world.</summary>
public sealed class ExternalRootTests : IDisposable
{
    private const string GameRootId = "game-config";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"re-external-root-{Guid.NewGuid():N}");

    private KernelWorkspace Workspace => new(Path.Combine(_root, "kernel"));

    private string GameRoot => Path.Combine(_root, "game", "Config");

    private string Outside => Path.Combine(_root, "outside");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private KernelRealmRoot[] Roots() => [new(GameRootId, GameRoot)];

    private static string Digest(byte[] bytes) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static StepEnvelope Write(string id, string target, string content, string? root)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new StepEnvelope(
            new StepId(id),
            [new Effect(EffectKinds.FileSystem, target, Write: true)],
            Reversibility.Compensable,
            Interruptible: true,
            new Payload("test/write@1", bytes))
        {
            Root = root,
        };
    }

    private static StepEnvelope Delete(string id, string target, string? root) => new(
        new StepId(id),
        [new Effect(EffectKinds.FileDelete, target, Write: true)],
        Reversibility.Compensable,
        Interruptible: true,
        new Payload("test/delete@1", default))
    {
        Root = root,
    };

    private static Dictionary<StepId, IReadOnlyDictionary<string, string>> Expected(
        StepEnvelope step, string? content = null)
    {
        var promise = content is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string>
            {
                [step.Effects[0].Target] = Digest(Encoding.UTF8.GetBytes(content)),
            };
        return new Dictionary<StepId, IReadOnlyDictionary<string, string>>
        {
            [step.Id] = promise,
        };
    }

    [Fact]
    public async Task WritesOverwritesAndDeletesInAnExternalRoot()
    {
        var first = Write("write-1", "Prefs.xml", "first", GameRootId);
        await using (var session = new KernelSession(Workspace, [], realmRoots: Roots()))
        {
            var expected = Expected(first, "first");
            var applied = await session.Reconciler.ApplyAsync(
                new OperationId("write"), [first], expected, CancellationToken.None);
            applied.Kind.Should().Be(OutcomeKind.Complete);
        }

        File.ReadAllText(Path.Combine(GameRoot, "Prefs.xml")).Should().Be("first");
        File.Exists(Path.Combine(Workspace.World, "Prefs.xml")).Should().BeFalse(
            "a step routed to the external root must not land in the workspace world");

        // A second plan replaces the same absolute file; a write is idempotent apply, not
        // create-only.
        var second = Write("write-2", "Prefs.xml", "second", GameRootId);
        await using (var session = new KernelSession(Workspace, [], realmRoots: Roots()))
        {
            var applied = await session.Reconciler.ApplyAsync(
                new OperationId("overwrite"), [second], Expected(second, "second"),
                CancellationToken.None);
            applied.Kind.Should().Be(OutcomeKind.Complete);
        }

        File.ReadAllText(Path.Combine(GameRoot, "Prefs.xml")).Should().Be("second");

        foreach (var (id, attempt) in new[]
                 {
                     ("delete-1", "delete"),
                     ("delete-2", "delete again"),
                 })
        {
            var delete = Delete(id, "Prefs.xml", GameRootId);
            await using var session = new KernelSession(Workspace, [], realmRoots: Roots());
            var applied = await session.Reconciler.ApplyAsync(
                new OperationId(attempt), [delete], Expected(delete), CancellationToken.None);
            applied.Kind.Should().Be(OutcomeKind.Complete,
                "deleting an absent target is a successful no-op, so a retry closes idempotently");
        }

        File.Exists(Path.Combine(GameRoot, "Prefs.xml")).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteRemovesOnlyAnEmptyDirectory()
    {
        Directory.CreateDirectory(Path.Combine(GameRoot, "empty"));
        Directory.CreateDirectory(Path.Combine(GameRoot, "full"));
        File.WriteAllText(Path.Combine(GameRoot, "full", "keep.txt"), "keep");

        var empty = Delete("delete-empty", "empty", GameRootId);
        var full = Delete("delete-full", "full", GameRootId);
        await using var session = new KernelSession(Workspace, [], realmRoots: Roots());

        var removed = await session.Reconciler.ApplyAsync(
            new OperationId("empty"), [empty], Expected(empty), CancellationToken.None);
        removed.Kind.Should().Be(OutcomeKind.Complete);
        Directory.Exists(Path.Combine(GameRoot, "empty")).Should().BeFalse();

        var refused = await session.Reconciler.ApplyAsync(
            new OperationId("full"), [full], Expected(full), CancellationToken.None);
        refused.Kind.Should().Be(OutcomeKind.Partial,
            "the delete was attempted and failed, which is not 'refused before any effect'");
        Directory.Exists(Path.Combine(GameRoot, "full")).Should().BeTrue();
        File.Exists(Path.Combine(GameRoot, "full", "keep.txt")).Should().BeTrue(
            "a non-empty directory is never emptied behind the user's back");
    }

    [Fact]
    public async Task AnEscapeFromTheExternalRootIsStillRefused()
    {
        if (OperatingSystem.IsWindows())
            return;

        Directory.CreateDirectory(GameRoot);
        Directory.CreateDirectory(Outside);
        Directory.CreateSymbolicLink(Path.Combine(GameRoot, "link"), Outside);

        var escaped = Write("escape", "link/stolen.txt", "stolen", GameRootId);
        await using var session = new KernelSession(Workspace, [], realmRoots: Roots());

        var outcome = await session.Reconciler.ApplyAsync(
            new OperationId("escape"), [escaped], Expected(escaped, "stolen"),
            CancellationToken.None);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Should().ContainSingle(item => item.Reason.Code == "realm.escape");
        File.Exists(Path.Combine(Outside, "stolen.txt")).Should().BeFalse(
            "declaring a root widens what is writable, never what one target may escape to");
    }

    [Fact]
    public async Task AnUnknownRootIsRefusedWithAMachineReadableCode()
    {
        var step = Write("unknown", "Prefs.xml", "x", root: "never-declared");
        await using var session = new KernelSession(Workspace, [], realmRoots: Roots());

        var outcome = await session.Reconciler.ApplyAsync(
            new OperationId("unknown-root"), [step], Expected(step, "x"), CancellationToken.None);

        outcome.Kind.Should().Be(OutcomeKind.Refused);
        outcome.Failed.Should().ContainSingle()
            .Which.Reason.Code.Should().Be("realm.unknown-root");
        outcome.Failed.Single().Reason.JournalRef.Should().Contain("never-declared",
            "the refusal names the root it could not open");
        (await session.ReadJournalAsync(CancellationToken.None)).Should().BeEmpty(
            "a refusal happens before an intent is written");
    }

    [Fact]
    public async Task TheDefaultRootStillWritesIntoTheWorkspaceWorld()
    {
        var world = Write("world", "Prefs.xml", "world", root: null);
        await using var session = new KernelSession(Workspace, ["Prefs.xml"], realmRoots: Roots());

        var outcome = await session.Reconciler.ApplyAsync(
            new OperationId("default"), [world], Expected(world, "world"), CancellationToken.None);

        outcome.Kind.Should().Be(OutcomeKind.Complete);
        File.ReadAllText(Path.Combine(Workspace.World, "Prefs.xml")).Should().Be("world");
        File.Exists(Path.Combine(GameRoot, "Prefs.xml")).Should().BeFalse();
    }

    [Fact]
    public async Task AnInterruptedExternalWriteIsJournalledAndRecoveredAfterARestart()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(GameRoot);
        var content = Encoding.UTF8.GetBytes("ModsConfig after restart");
        var step = Write("mods-config", "ModsConfig.xml", "ModsConfig after restart", GameRootId);

        // The durable intent a killed process leaves behind: root written, no effect yet.
        Directory.CreateDirectory(Workspace.Root);
        await using (var journal = new SqliteJournal(Workspace.Journal))
            await journal.WriteIntentsAsync(
                new OperationId("interrupted"), [(step, Expected(step)[step.Id])], CancellationToken.None);

        var inspection = new KernelWorkspaceInspection(Workspace);
        (await inspection.ReadUnclosedAsync(CancellationToken.None))
            .Should().ContainSingle().Which.Root.Should().Be(GameRootId,
                "the operation's root map is part of the journal, not a session-only detail");

        // A new entry point: recover, then apply. Nothing of the world is inherited in memory.
        await using (var restarted = new KernelSession(Workspace, [], realmRoots: Roots()))
        {
            var report = await restarted.RecoverAsync(CancellationToken.None);
            report.Quarantined.Should().BeEmpty();
            report.Steps.Should().ContainSingle()
                .Which.Case.Should().Be(RecoveryCase.NeverStarted,
                    "the external target was never written, so the step simply re-runs");

            var outcome = await restarted.Reconciler.ApplyAsync(
                new OperationId("interrupted"), [step], Expected(step, "ModsConfig after restart"),
                CancellationToken.None);
            outcome.Kind.Should().Be(OutcomeKind.Complete);
        }

        File.ReadAllBytes(Path.Combine(GameRoot, "ModsConfig.xml")).Should().Equal(content);
        File.Exists(Path.Combine(Workspace.World, "ModsConfig.xml")).Should().BeFalse();
        (await new KernelWorkspaceInspection(Workspace).ReadUnclosedAsync(CancellationToken.None))
            .Should().BeEmpty("the intent was closed by its outcome");
    }

    [Fact]
    public async Task AnInterruptedDeleteWhoseEffectLandedIsAdoptedIdempotently()
    {
        Directory.CreateDirectory(_root);
        var target = Path.Combine(GameRoot, "obsolete.cfg");
        Directory.CreateDirectory(GameRoot);
        File.WriteAllText(target, "old");

        var step = Delete("obsolete", "obsolete.cfg", GameRootId);
        Directory.CreateDirectory(Workspace.Root);
        await using (var journal = new SqliteJournal(Workspace.Journal))
            await journal.WriteIntentsAsync(
                new OperationId("interrupted-delete"), [(step, Expected(step)[step.Id])],
                CancellationToken.None);

        // The delete itself reached the world before the process died; only the outcome is missing.
        File.Delete(target);

        await using var restarted = new KernelSession(Workspace, [], realmRoots: Roots());
        var report = await restarted.RecoverAsync(CancellationToken.None);

        report.Quarantined.Should().BeEmpty();
        report.Steps.Should().ContainSingle()
            .Which.Case.Should().Be(RecoveryCase.Adopted,
                "an absent target is exactly what the delete promised");
        (await restarted.ReadJournalAsync(CancellationToken.None))
            .Should().Contain(row => row.Step.Value == "obsolete" && row.Kind == JournalKind.Outcome,
                "adopting closes the intent so it cannot wedge recovery forever");
    }

    [Fact]
    public async Task RecoveryQuarantinesAnIntentFromARootThisSessionDidNotOpen()
    {
        Directory.CreateDirectory(_root);
        var step = Write("elsewhere", "Prefs.xml", "x", GameRootId);
        Directory.CreateDirectory(Workspace.Root);
        await using (var journal = new SqliteJournal(Workspace.Journal))
            await journal.WriteIntentsAsync(
                new OperationId("foreign-root"), [(step, Expected(step)[step.Id])], CancellationToken.None);

        // The restart opens only the default world, so the journalled root is not there to observe.
        await using var restarted = new KernelSession(Workspace, []);
        var report = await restarted.RecoverAsync(CancellationToken.None);

        report.Quarantined.Should().ContainSingle()
            .Which.Reason!.Code.Should().Be("recovery.unknown-root");
    }

    [Fact]
    public async Task RecoveryQuarantinesAnIntentWhoseRootVanished()
    {
        Directory.CreateDirectory(_root);
        var step = Write("vanished", "Prefs.xml", "x", GameRootId);
        Directory.CreateDirectory(Workspace.Root);
        await using (var journal = new SqliteJournal(Workspace.Journal))
            await journal.WriteIntentsAsync(
                new OperationId("vanished-root"), [(step, Expected(step)[step.Id])], CancellationToken.None);

        // The declared root is opened by this session, but it did not exist when the session began:
        // the directory a plan reached is gone, and recovery must say so rather than treat the
        // freshly recreated empty directory as evidence the step never started.
        Directory.Exists(GameRoot).Should().BeFalse();
        await using var restarted = new KernelSession(Workspace, [], realmRoots: Roots());
        var report = await restarted.RecoverAsync(CancellationToken.None);

        report.Quarantined.Should().ContainSingle()
            .Which.Reason!.Code.Should().Be("recovery.root-missing");
    }

    [Fact]
    public async Task AJournalFromBeforeRootsKeepsItsRowsReadable()
    {
        // The schema an older build wrote: no root column at all.
        Directory.CreateDirectory(Workspace.Root);
        await using (var connection = new SqliteConnection(
            $"Data Source={Workspace.Journal};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                CREATE TABLE journal(
                    seq       INTEGER PRIMARY KEY AUTOINCREMENT,
                    operation TEXT NOT NULL,
                    step      TEXT NOT NULL,
                    kind      INTEGER NOT NULL,
                    effects   TEXT NOT NULL,
                    expected  TEXT NOT NULL);
                INSERT INTO journal(operation, step, kind, effects, expected)
                VALUES('old-operation', 'old-step', 0,
                       '[{"Kind":"fs","Target":"Prefs.xml","Write":true,"ExactBytes":null}]', '{}');
                """;
            await command.ExecuteNonQueryAsync();
        }

        await using var journal = new SqliteJournal(Workspace.Journal);
        var rows = await journal.ReadAllAsync(CancellationToken.None);

        rows.Should().ContainSingle();
        rows[0].Root.Should().BeNull("an old row is the single world it was written for");
        rows[0].Step.Value.Should().Be("old-step");

        // The migrated journal accepts a rooted intent, so opening it once healed the schema.
        var rooted = Write("new", "Prefs.xml", "x", GameRootId);
        await journal.WriteIntentsAsync(
            new OperationId("new-operation"), [(rooted, Expected(rooted)[rooted.Id])],
            CancellationToken.None);
        (await journal.UnclosedAsync(CancellationToken.None))
            .Should().Contain(row => row.Root == GameRootId);
    }

    [Fact]
    public async Task AnExternalRootPlanCanReplaceItsOwnFileAcrossSessions()
    {
        // The same absolute target, two operations, one after the other: the second must see the
        // first's bytes as the current world and replace them, not append or refuse.
        var first = Write("same-target-1", "Prefs.xml", "one", GameRootId);
        var second = Write("same-target-2", "Prefs.xml", "two", GameRootId);

        await using (var session = new KernelSession(Workspace, [], realmRoots: Roots()))
        {
            (await session.Reconciler.ApplyAsync(
                new OperationId("one"), [first], Expected(first, "one"), CancellationToken.None))
                .Kind.Should().Be(OutcomeKind.Complete);
            (await session.Reconciler.ApplyAsync(
                new OperationId("two"), [second], Expected(second, "two"), CancellationToken.None))
                .Kind.Should().Be(OutcomeKind.Complete);
        }

        File.ReadAllText(Path.Combine(GameRoot, "Prefs.xml")).Should().Be("two");
    }
}
