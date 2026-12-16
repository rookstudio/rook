using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Re.Platform.Local.Sandbox;

/// <summary>Reads the real host controls without mutating anything. The captured snapshot is
/// evidence for availability only; an executor must still establish and verify confinement when a
/// process is actually started.</summary>
internal static class LinuxSandboxHostProbe
{
    internal const string OsReleasePath = "/proc/sys/kernel/osrelease";
    internal const string ProcSelfCgroupPath = "/proc/self/cgroup";
    internal const string CgroupV2MountPath = "/sys/fs/cgroup";
    internal const string MaxUserNamespacesPath = "/proc/sys/user/max_user_namespaces";
    internal const string UnprivilegedUsernsClonePath =
        "/proc/sys/kernel/unprivileged_userns_clone";
    internal const string AppArmorEnabledPath = "/sys/module/apparmor/parameters/enabled";
    internal const string AppArmorCurrentPath = "/proc/self/attr/current";
    internal const string AppArmorRestrictUsernsPath =
        "/proc/sys/kernel/apparmor_restrict_unprivileged_userns";

    private const int ReadLimitBytes = 16 * 1024;

    internal static LinuxSandboxHostSnapshot Capture()
    {
        var isLinux = OperatingSystem.IsLinux();
        var osArchitecture = RuntimeInformation.OSArchitecture;
        var processArchitecture = RuntimeInformation.ProcessArchitecture;
        if (!isLinux)
        {
            return new LinuxSandboxHostSnapshot(
                false,
                osArchitecture,
                processArchitecture,
                null,
                new LandlockSnapshot(null, null),
                SeccompMode.Unavailable,
                new UserNamespaceSnapshot(false, null, false, null),
                new AppArmorSnapshot(false, null, false, false),
                new CgroupV2Snapshot(
                    false, null, ImmutableArray<string>.Empty, false, false, "not Linux"));
        }

        var x64 = osArchitecture == Architecture.X64 &&
            processArchitecture == Architecture.X64;
        var kernelRelease = TryReadSmall(OsReleasePath)?.Trim();
        var landlock = x64
            ? LinuxSandboxNative.LandlockAbi()
            : new LandlockSnapshot(null, null);
        var seccomp = x64
            ? LinuxSandboxNative.GetSeccompMode()
            : SeccompMode.Unavailable;
        return new LinuxSandboxHostSnapshot(
            true,
            osArchitecture,
            processArchitecture,
            kernelRelease,
            landlock,
            seccomp,
            CaptureUserNamespaces(),
            CaptureAppArmor(),
            CaptureCgroups());
    }

    private static UserNamespaceSnapshot CaptureUserNamespaces()
    {
        var maxText = TryReadSmall(MaxUserNamespacesPath);
        long? max = null;
        if (maxText is not null &&
            long.TryParse(
                maxText.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsed) &&
            parsed >= 0)
            max = parsed;

        var cloneText = TryReadSmall(UnprivilegedUsernsClonePath);
        bool? cloneEnabled = cloneText is not null
            ? LinuxSandboxProbe.ParseSysctlBool(cloneText)
            : null;
        return new UserNamespaceSnapshot(
            maxText is not null,
            max,
            cloneText is not null,
            cloneEnabled);
    }

    private static AppArmorSnapshot CaptureAppArmor()
    {
        var enabledText = TryReadSmall(AppArmorEnabledPath);
        var enabled = enabledText is not null &&
            (LinuxSandboxProbe.ParseSysctlBool(enabledText) ?? true);
        var currentProfile = LinuxSandboxProbe.NormalizeAppArmorProfile(
            TryReadSmall(AppArmorCurrentPath));
        var restrictText = TryReadSmall(AppArmorRestrictUsernsPath);
        var restrictionUnreadable = false;
        var restrict = false;
        if (restrictText is not null)
        {
            var parsed = LinuxSandboxProbe.ParseSysctlBool(restrictText);
            if (parsed is null)
                restrictionUnreadable = true;
            else
                restrict = parsed.Value;
        }

        return new AppArmorSnapshot(enabled, currentProfile, restrict, restrictionUnreadable);
    }

    private static CgroupV2Snapshot CaptureCgroups()
    {
        var procText = TryReadSmall(ProcSelfCgroupPath);
        if (!LinuxSandboxProbe.TryParseCgroupV2Path(procText, out var currentPath) ||
            currentPath is null)
            return new CgroupV2Snapshot(
                false, null, ImmutableArray<string>.Empty, false, false,
                "unified cgroup v2 path unavailable");

        var resolved = ResolveCgroupPath(currentPath);
        if (!Directory.Exists(resolved) ||
            TryReadSmall(Path.Combine(resolved, "cgroup.controllers")) is null)
        {
            return new CgroupV2Snapshot(
                false, currentPath, ImmutableArray<string>.Empty, false, false,
                "cgroup v2 controllers unavailable");
        }

        // A systemd DelegateSubgroup service puts the launcher in a leaf subgroup while the
        // delegated parent owns controllers and has no direct processes. Prefer the nearest
        // writable, empty-process ancestor that exposes controllers; never walk through a
        // non-writable or populated cgroup. Without such a parent, keep the current path so
        // the probe reports the typed controller/delegation refusal as before.
        var candidatePath = currentPath;
        var candidateResolved = resolved;
        var cursor = currentPath;
        while (true)
        {
            if (IsDelegatedParent(cursor, out var controllers) && controllers.Length > 0)
            {
                candidatePath = cursor;
                candidateResolved = ResolveCgroupPath(cursor);
                break;
            }
            if (cursor == "/")
                break;
            var slash = cursor.LastIndexOf('/');
            cursor = slash <= 0 ? "/" : cursor[..slash];
        }

        var available = LinuxSandboxProbe.ParseControllers(
            TryReadSmall(Path.Combine(candidateResolved, "cgroup.controllers")));
        var directoryWritable = LinuxSandboxNative.IsWritable(candidateResolved);
        var subtreeWritable = LinuxSandboxNative.IsWritable(
            Path.Combine(candidateResolved, "cgroup.subtree_control"));
        return new CgroupV2Snapshot(
            true, candidatePath, available, directoryWritable, subtreeWritable, null);
    }

    private static bool IsDelegatedParent(
        string path,
        out ImmutableArray<string> controllers)
    {
        controllers = ImmutableArray<string>.Empty;
        var resolved = ResolveCgroupPath(path);
        if (!Directory.Exists(resolved) ||
            !LinuxSandboxNative.IsWritable(resolved) ||
            !LinuxSandboxNative.IsWritable(Path.Combine(resolved, "cgroup.subtree_control")))
            return false;

        var text = TryReadSmall(Path.Combine(resolved, "cgroup.controllers"));
        if (text is null)
            return false;
        controllers = LinuxSandboxProbe.ParseControllers(text);
        if (controllers.IsEmpty)
            return false;

        var procs = TryReadSmall(Path.Combine(resolved, "cgroup.procs"));
        return procs is not null && string.IsNullOrWhiteSpace(procs);
    }

    private static string ResolveCgroupPath(string currentPath) =>
        currentPath == "/"
            ? CgroupV2MountPath
            : Path.Combine(CgroupV2MountPath, currentPath.TrimStart('/'));

    private static string? TryReadSmall(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 1,
                FileOptions.None);
            var buffer = new byte[ReadLimitBytes];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = stream.Read(buffer, total, buffer.Length - total);
                if (read == 0)
                    break;
                total += read;
            }

            if (total == buffer.Length && stream.ReadByte() != -1)
                return null;
            return Encoding.UTF8.GetString(buffer, 0, total);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            return null;
        }
    }
}
