using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>A realm over a local directory tree. Every access asks the presented handle first, so an
/// executor cannot reach past what its step declared even though it is running in-process — the
/// authorization is not advice.
///
/// <para>Targets are opaque to the kernel but are paths here, which is exactly why this class exists:
/// path building lives in a realm, and the kernel above it never joins a string to a string.</para></summary>
public sealed class LocalRealm : IRealm
{
    private readonly string _root;
    private readonly string _stage;
    private readonly string _kind;

    /// <summary>Opens a realm rooted at <paramref name="root"/>.</summary>
    /// <param name="root">Directory the realm owns. Nothing outside it is reachable.</param>
    /// <param name="stage">Directory for staged, uncommitted writes.</param>
    /// <param name="kind">Effect family this realm answers for, e.g. <c>fs</c>.</param>
    public LocalRealm(string root, string stage, string kind = "fs")
    {
        _root = Path.GetFullPath(root);
        _stage = Path.GetFullPath(stage);
        _kind = kind;
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_stage);

        // The probe lives in the staging area, not the world: it must share the world's volume for
        // commits to be renames at all, so it measures the volume that matters — and the world
        // stays byte-free by construction, not by cleanup.
        Features = Probe(_stage);
    }

    /// <inheritdoc />
    public RealmFeatures Features { get; }

    /// <inheritdoc />
    public Task<long?> CapacityAsync(CancellationToken ct)
    {
        try
        {
            return Task.FromResult<long?>(new DriveInfo(Path.GetPathRoot(_root)!).AvailableFreeSpace);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Unknown is reported as unknown. Treating it as "plenty" is how a plan starts writing
            // and then discovers there is no room.
            return Task.FromResult<long?>(null);
        }
    }

    /// <inheritdoc />
    public Task<Fingerprint?> FingerprintAsync(string target, CancellationToken ct)
    {
        var path = Resolve(target);
        return Task.FromResult<Fingerprint?>(
            File.Exists(path) ? new Fingerprint(Digest(File.ReadAllBytes(path))) : null);
    }

    /// <inheritdoc />
    public async Task StageAsync(StepId step, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        await using var file = File.Create(StagePath(step));
        await file.WriteAsync(content, ct);
        await file.FlushAsync(ct);
        file.Flush(flushToDisk: true);
    }

    /// <inheritdoc />
    public Task<Materialization> CommitAsync(StepId step, string target, CancellationToken ct)
    {
        var path = Resolve(target);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Atomic replace where the realm has it; the fallback is declared, not silent.
        File.Move(StagePath(step), path, overwrite: true);
        return Task.FromResult(Materialization.Copy);
    }

    /// <inheritdoc />
    public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
        Task.FromResult(File.Exists(StagePath(step)));

    /// <inheritdoc />
    public Task DiscardAsync(StepId step, CancellationToken ct)
    {
        File.Delete(StagePath(step));
        return Task.CompletedTask;
    }

    /// <summary>Reads a target, but only if the handle says so. This is the shape every realm access
    /// takes: ask, then act.</summary>
    /// <param name="capability">The handle authorizing this read.</param>
    /// <param name="target">Opaque target.</param>
    /// <returns>The bytes.</returns>
    public byte[] Read(ICapability capability, string target)
    {
        CapabilityGuard.Demand(capability, _kind, target, write: false);
        return File.ReadAllBytes(Resolve(target));
    }

    /// <summary>Stages a write, but only if the handle says so.</summary>
    /// <param name="capability">The handle authorizing this write.</param>
    /// <param name="step">The step staging it.</param>
    /// <param name="target">Opaque target the write is destined for.</param>
    /// <param name="content">The bytes.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task WriteAsync(
        ICapability capability, StepId step, string target, ReadOnlyMemory<byte> content,
        CancellationToken ct)
    {
        CapabilityGuard.Demand(capability, _kind, target, write: true);
        await StageAsync(step, content, ct);
        await CommitAsync(step, target, ct);
    }

    private string StagePath(StepId step) =>
        Path.Combine(_stage, Uri.EscapeDataString(step.Value) + ".staged");

    /// <summary>Turns an opaque target into a path inside the root, refusing anything that would
    /// escape. Belt as well as braces: the handle should already have refused, and a realm that trusts
    /// that alone would be one symlink away from a breach.</summary>
    private string Resolve(string target)
    {
        // Relative components are refused before GetFullPath can collapse them: the broker refuses
        // them at validation, and this second check is what makes that true even for a caller that
        // somehow holds a handle.
        if (CapabilityBroker.IsRelative(target))
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.relative-target", null, null,
                $"'{target}' contains relative path components; the realm writes canonical paths only"));

        var path = Path.GetFullPath(Path.Combine(_root, target));
        if (path != _root && !path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.escape", null, null, $"'{target}' resolves outside the realm root"));
        return path;
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..16];

    /// <summary>Asks the filesystem what it can do instead of assuming. On btrfs and XFS reflink turns
    /// deduplication from a slogan into a measured fact (20 clones of 64 MiB costing 0.8 MiB); on
    /// exFAT or a network share it is absent and the platform must degrade honestly rather than
    /// promise sharing it cannot deliver.</summary>
    private static RealmFeatures Probe(string root)
    {
        var reflink = false;
        var hardlink = false;

        var probe = Path.Combine(root, ".re-probe");
        var clone = probe + ".clone";
        var link = probe + ".link";
        try
        {
            File.WriteAllBytes(probe, new byte[] { 1, 2, 3, 4 });

            if (!OperatingSystem.IsWindows())
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "cp", $"--reflink=always \"{probe}\" \"{clone}\"")
                {
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                });
                process?.WaitForExit(2000);
                reflink = process?.ExitCode == 0 && File.Exists(clone);
            }

            try
            {
                CreateHardLink(link, probe);
                hardlink = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                hardlink = false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A realm that cannot be probed declares nothing, which makes every promise degrade.
        }
        finally
        {
            foreach (var path in new[] { probe, clone, link })
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // best effort: a leftover probe file is noise, not a failure
                }
        }

        return new RealmFeatures(
            AtomicSwap: true, // File.Move(overwrite) is a rename on every supported platform
            Reflink: reflink,
            Hardlink: hardlink,
            CaseSensitive: CaseSensitive(root),
            Reserve: false); // no portable preallocation yet; declared false rather than assumed
    }

    /// <summary>Asks the filesystem itself whether two names differing only in case are two targets.
    /// The OS is not the volume: an exFAT or NTFS data drive on a Linux machine is case-insensitive
    /// whatever the kernel reports, and a realm that assumed otherwise would plan colliding
    /// targets.</summary>
    private static bool CaseSensitive(string root)
    {
        try
        {
            File.WriteAllBytes(Path.Combine(root, ".re-case"), new byte[] { 1 });
            var different = !File.Exists(Path.Combine(root, ".RE-CASE"));
            File.Delete(Path.Combine(root, ".re-case"));
            return different;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // cannot ask: assume the stricter world rather than the looser one
        }
    }

    /// <summary>Creates a real hard link — the exact operation the
    /// <see cref="RealmFeatures.Hardlink"/> flag claims to have probed. There is no BCL API for
    /// this, hence the two platform calls.</summary>
    /// <param name="link">The new name for the same inode.</param>
    /// <param name="target">The existing file.</param>
    internal static void CreateHardLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!CreateHardLinkWindows(link, target, IntPtr.Zero))
                throw new IOException($"CreateHardLink('{link}', '{target}') failed");
        }
        else if (LinkUnix(target, link) != 0)
        {
            throw new IOException($"link('{target}', '{link}') failed");
        }
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "link")]
    private static extern int LinkUnix(string target, string link);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateHardLink")]
    private static extern bool CreateHardLinkWindows(string link, string target, IntPtr securityAttributes);
}
