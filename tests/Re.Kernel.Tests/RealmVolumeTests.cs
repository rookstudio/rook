using FluentAssertions;
using Re.Kernel;

namespace Re.Kernel.Tests;

/// <summary>A realm reports an observed volume boundary instead of assuming every materialization
/// can share extents. The reconciliation workflow refuses writes when that feature is false.</summary>
public sealed class RealmVolumeTests
{
    [Fact]
    public void SameVolumeUnderOneRootIsReported()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-volume-{Guid.NewGuid():n}");
        try
        {
            var realm = new LocalRealm(
                Path.Combine(root, "world"),
                Path.Combine(root, "stage"),
                Path.Combine(root, "store"));

            realm.Features.SameVolume.Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AnObservedDifferentVolumeIsReported()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm"))
            return;
        var root = Path.Combine(Path.GetTempPath(), $"re-volume-{Guid.NewGuid():n}");
        var store = Path.Combine("/dev/shm", $"re-volume-{Guid.NewGuid():n}");
        try
        {
            var realm = new LocalRealm(
                Path.Combine(root, "world"),
                Path.Combine(root, "stage"),
                store);

            realm.Features.SameVolume.Should().BeFalse(
                "the world is on the root filesystem and the store on tmpfs");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
            if (Directory.Exists(store))
                Directory.Delete(store, recursive: true);
        }
    }
}
