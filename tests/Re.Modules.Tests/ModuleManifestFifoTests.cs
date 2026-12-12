using System.Runtime.InteropServices;
using FluentAssertions;

namespace Re.Modules.Tests;

/// <summary>The manifest reader is the first code that touches an installed module directory. A
/// FIFO named module.json must be rejected by its regular-file boundary, not opened and waited on.</summary>
public sealed class ModuleManifestFifoTests
{
    [Fact]
    public void AFifoManifestIsReportedWithoutBlocking()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            Path.GetTempPath(), "re-manifest-fifo-" + Guid.NewGuid().ToString("n"));
        var module = Path.Combine(root, "module");
        Directory.CreateDirectory(module);
        var fifo = Path.Combine(module, "module.json");
        try
        {
            MkFifo(fifo, 0x180).Should().Be(0, "the harness needs a real FIFO");

            var read = () => ModuleManifestReader.TryRead(module, out _, out var error);

            read.Should().NotThrow("the type check runs before any open");
            ModuleManifestReader.TryRead(module, out _, out var error).Should().BeFalse();
            error.Should().Contain("not a regular file");
        }
        finally
        {
            try { File.Delete(fifo); } catch (IOException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "mkfifo")]
    private static extern int MkFifo(string path, int mode);
}
