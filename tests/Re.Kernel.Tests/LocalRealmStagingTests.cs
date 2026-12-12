using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The staging name is derived from a step id and is therefore predictable. A link planted
/// at that name must be replaced, never followed into an outside file.</summary>
public sealed class LocalRealmStagingTests
{
    [Fact]
    public async Task APlantedStageSymlinkIsNotWrittenThrough()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            Path.GetTempPath(), "re-realm-stage-" + Guid.NewGuid().ToString("n"));
        try
        {
            var world = Path.Combine(root, "world");
            var stage = Path.Combine(root, "stage");
            var store = Path.Combine(root, "store");
            Directory.CreateDirectory(root);
            var realm = new LocalRealm(world, stage, store);
            var step = new StepId("victim-step");
            var stagePath = Path.Combine(
                stage, Uri.EscapeDataString(step.Value) + ".staged");
            var outside = Path.Combine(root, "outside.txt");
            File.WriteAllText(outside, "keep");
            File.CreateSymbolicLink(stagePath, outside);

            await realm.StageAsync(step, new byte[] { 1, 2, 3 }, CancellationToken.None);

            File.ReadAllText(outside).Should().Be("keep");
            new FileInfo(stagePath).LinkTarget.Should().BeNull();
            (await File.ReadAllBytesAsync(stagePath)).Should().Equal(1, 2, 3);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
