using FluentAssertions;
using Re.Platform.Local.Metadata;

namespace Re.Platform.Local.Tests;

public sealed class MetadataCacheHealthTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "relauncher-metadata-health-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AbsentRootIsReportedWithoutCreatingIt()
    {
        LocalMetadataCache.InspectHealth(_root).Should().Be(MetadataCacheRootHealth.Absent);
        Directory.Exists(_root).Should().BeFalse();
    }

    [Fact]
    public void ReadableRootIsOk()
    {
        Directory.CreateDirectory(_root);
        LocalMetadataCache.InspectHealth(_root).Should().Be(MetadataCacheRootHealth.Ok);
    }

    [Fact]
    public void EmptyButReadableRootIsOk()
    {
        Directory.CreateDirectory(_root);
        LocalMetadataCache.InspectHealth(_root).Should().Be(MetadataCacheRootHealth.Ok);
    }
}
