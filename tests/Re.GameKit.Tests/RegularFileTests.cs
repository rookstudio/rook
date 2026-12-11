using System.Runtime.InteropServices;
using FluentAssertions;

namespace Re.GameKit.Tests;

/// <summary>A manifest or Steam config path is attacker-influenced input. A FIFO there would make
/// an ordinary ReadAllText wait forever, so the read boundary checks the type first.</summary>
public sealed class RegularFileTests
{
    [Fact]
    public void AFifoIsRefusedBeforeAReadCanBlock()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            Path.GetTempPath(), "re-regular-file-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var fifo = Path.Combine(root, "pipe");
        try
        {
            MkFifo(fifo, 0x180).Should().Be(0, "the harness needs a real FIFO");

            var text = () => RegularFile.ReadAllText(fifo);
            var stream = () => RegularFile.OpenRead(fifo);

            text.Should().Throw<IOException>();
            stream.Should().Throw<IOException>();
        }
        finally
        {
            try { File.Delete(fifo); } catch (IOException) { }
            try { Directory.Delete(root); } catch (IOException) { }
        }
    }

    [Fact]
    public void ASymlinkToARegularFileStillReads()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            Path.GetTempPath(), "re-regular-link-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var target = Path.Combine(root, "target.json");
        var link = Path.Combine(root, "config.json");
        try
        {
            File.WriteAllText(target, "{\"ok\":true}");
            File.CreateSymbolicLink(link, target);

            RegularFile.ReadAllText(link).Should().Be("{\"ok\":true}");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "mkfifo")]
    private static extern int MkFifo(string path, int mode);
}
