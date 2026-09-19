using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

public sealed class KernelWorkspaceInspectionTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"re-workspace-inspection-{Guid.NewGuid():N}");

    private KernelWorkspace Workspace => new(_root);

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task MissingWorkspace_IsNotMaterializedByInspection()
    {
        var inspection = new KernelWorkspaceInspection(Workspace);

        var capacity = await inspection.ReadCapacityAsync(CancellationToken.None);
        var journal = await inspection.ReadUnclosedAsync(CancellationToken.None);

        capacity.Should().BeGreaterThan(0);
        journal.Should().BeEmpty();
        Directory.Exists(_root).Should().BeFalse();
        File.Exists(Workspace.Journal).Should().BeFalse();
    }

    [Fact]
    public async Task ExistingJournal_IsReadWithoutCreatingAnEffectSession()
    {
        Directory.CreateDirectory(_root);
        await using (var journal = new SqliteJournal(Workspace.Journal))
        {
            await journal.WriteIntentsAsync(
                new OperationId("operation"),
                [Step("unfinished")],
                CancellationToken.None);
        }

        var before = Snapshot(_root);
        var inspection = new KernelWorkspaceInspection(Workspace);

        var unclosed = await inspection.ReadUnclosedAsync(CancellationToken.None);

        unclosed.Should().ContainSingle().Which.Step.Value.Should().Be("unfinished");
        Snapshot(_root).Where(path => !path.StartsWith("journal.db-", StringComparison.Ordinal))
            .Should().BeEquivalentTo(before);
        Directory.Exists(Workspace.World).Should().BeFalse();
        Directory.Exists(Workspace.Stage).Should().BeFalse();
        Directory.Exists(Workspace.Store).Should().BeFalse();
    }

    [Fact]
    public async Task Inspection_PropagatesCancellationBeforeStorageAccess()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var inspection = new KernelWorkspaceInspection(Workspace);

        var journal = () => inspection.ReadUnclosedAsync(cancellation.Token);
        var capacity = () => inspection.ReadCapacityAsync(cancellation.Token);
        var volume = () => inspection.ReadStoreSharesWorldVolumeAsync(cancellation.Token);

        await journal.Should().ThrowAsync<OperationCanceledException>();
        await capacity.Should().ThrowAsync<OperationCanceledException>();
        await volume.Should().ThrowAsync<OperationCanceledException>();
        Directory.Exists(_root).Should().BeFalse();
    }

    [Fact]
    public async Task StoreAndWorld_UnderOneRoot_ShareAVolume()
    {
        var inspection = new KernelWorkspaceInspection(Workspace);

        var shares = await inspection.ReadStoreSharesWorldVolumeAsync(CancellationToken.None);

        // The store and world are siblings under one root, so they can never be on different
        // volumes: a procfs host proves it true, and a host without the mount table answers null
        // rather than guessing. Neither creates the workspace.
        if (File.Exists("/proc/self/mountinfo"))
            shares.Should().BeTrue();
        else
            shares.Should().BeNull();
        Directory.Exists(_root).Should().BeFalse();
    }

    private static (StepEnvelope, IReadOnlyDictionary<string, string>) Step(string id) => (
        new StepEnvelope(
            new StepId(id),
            [new Effect("fs", $"{id}/target", Write: true)],
            Reversibility.Compensable,
            Interruptible: true,
            new Payload("test/step@1", new byte[] { 1 })),
        new Dictionary<string, string>());

    private static string[] Snapshot(string root) => Directory
        .EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(root, path))
        .OrderBy(path => path, StringComparer.Ordinal)
        .ToArray();
}
