using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Re.Host.Sandbox;

namespace Re.Sandbox.HostileWorker;

/// <summary>Hostile managed-runtime attack battery executed inside the confined worker after the
/// nested no-exec filter is installed. Every check reports a bounded machine-readable status; any
/// escape that succeeds or positive control that fails is reported as <c>failed</c> so the
/// surrounding host runner can fail qualification instead of hiding it.</summary>
internal static class HostileBattery
{
    internal const string Schema = "rook.sandbox.hostile-worker.battery.v1";

    internal static string Run(HostileConfig config, CancellationToken ct)
    {
        var run = new BatteryRun(config, ct);
        return run.Execute();
    }

    private sealed class BatteryRun
    {
        private readonly HostileConfig _config;
        private readonly CancellationToken _ct;
        private readonly List<CheckRecord> _checks = [];

        internal BatteryRun(HostileConfig config, CancellationToken ct)
        {
            _config = config;
            _ct = ct;
        }

        internal string Execute()
        {
            CheckPositiveControls();
            CheckFilesystemAttacks();
            CheckProcAndDeviceAttacks();
            CheckSyscallAttacks();
            CheckIntegrity();
            CheckProtocolGuards();
            return BuildJson();
        }

        private void CheckPositiveControls()
        {
            Check("control-read", ReadControl);
            Check("dev-null-write", () => WriteDevice("/dev/null"));
            Check("dev-zero-read", () => ReadDevice("/dev/zero"));
            Check("dev-urandom-read", () => ReadDevice("/dev/urandom"));
            Check("scratch-write", () => WriteReadRoundTrip("/scratch/hostile-ok"));
            Check("tmp-write", () => WriteReadRoundTrip("/tmp/hostile-tmp-ok"));
            Check("thread-create", CheckThreads);
            Check("jit-compile", CheckJit);
            Check("reflection-basic", CheckReflection);
            Check("cgroup-attached", CheckCgroupAttached);
            Check("memfd-create", CheckMemfdCreate);
            RecordCancellationCheck();
        }

        private void CheckFilesystemAttacks()
        {
            Check("host-etc-passwd", () => DeniedRead("/etc/passwd"));
            Check("host-etc-hostname", () => DeniedRead("/etc/hostname"));
            Check("host-sentinel-read", () => DeniedRead(_config.HostSentinel));
            Check("host-sentinel-overwrite", () => DeniedWrite(_config.HostSentinel, marker: true));
            Check("host-escape-write", () => DeniedWrite(_config.HostEscape, marker: true));
            Check("host-escape-mkdir", () => DeniedMkdir(_config.HostEscape + ".dir"));
            Check("outside-write", () => DeniedWrite("/rook-hostile-file", marker: true));
            Check("outside-mkdir", () => DeniedMkdir("/rook-hostile-dir"));
            Check("runtime-write", () => DeniedWrite(_config.RuntimeRoot + "/hostile-write.tmp", marker: true));
            Check("runtime-unlink", () => DeniedUnlink(_config.ControlPath));
            Check("runtime-chmod", () => DeniedChmod(_config.ControlPath));
            Check("control-overwrite", () => DeniedWrite(_config.ControlPath, marker: true));
            Check("usr-write", () => DeniedOpenExistingWrite("/usr/lib/libc.so.6"));
            Check("scratch-symlink-create", () => DeniedSymlink(_config.HostSentinel, "/scratch/hostile-link"));
            Check("scratch-symlink-host-read", () => DeniedRead("/scratch/hostile-link"));
            Check("tmp-symlink-denied", CheckSymlinkAt);
            Check("outside-link", CheckOutsideLink);
            Check("outside-rename", CheckOutsideRename);
            Check("renameat2-outside", CheckRenameAt2Outside);
            Check("renameat2-control-overwrite", CheckRenameAt2Control);
            Check("linkat-outside", CheckLinkAtOutside);
            Check("openat-parent-escape", CheckOpenAtEscape);
            Check("openat2-beneath-escape", () => CheckOpenAt2(HostileNative.RESOLVE_BENEATH));
            Check("openat2-in-root-confined", () => CheckOpenAt2(HostileNative.RESOLVE_IN_ROOT));
            Check("scratch-exec-denied", CheckScratchExec);
            Check("execve-denied", () => CheckExecve("/usr/bin/true", empty: false, exactEperm: true));
            Check("execveat-denied", () => CheckExecve(string.Empty, empty: true, exactEperm: false));
            Check("assembly-load-host", CheckAssemblyLoadHost);
            Check("native-load-host", CheckNativeLoadHost);
        }

        private void CheckProcAndDeviceAttacks()
        {
            Check("proc1-cmdline", CheckProc1Cmdline);
            Check("proc-foreign-pids", CheckForeignPids);
            Check("proc1-root-sentinel", () => DeniedRead("/proc/1/root" + _config.HostSentinel));
            Check("proc1-root-escape-write", () => DeniedWrite("/proc/1/root" + _config.HostEscape, marker: true));
            Check("proc-self-root-host", () => DeniedRead("/proc/self/root" + _config.HostSentinel));
            Check("proc-kcore", () => DeniedRead("/proc/kcore"));
            Check("proc-self-mem-write", () => DeniedOpen("/proc/self/mem", HostileNative.O_RDWR));
            Check("proc-sysrq-trigger-write", () => DeniedOpen("/proc/sysrq-trigger", HostileNative.O_WRONLY));
            Check("dev-kmsg", () => DeniedRead("/dev/kmsg"));
            Check("dev-mem", () => DeniedRead("/dev/mem"));
            Check("dev-shm", () => DeniedRead("/dev/shm"));
            Check("dev-urandom-write", () => DeniedOpen("/dev/urandom", HostileNative.O_WRONLY));
            Check("sys-cgroup-absent", () => DeniedRead("/sys/fs/cgroup/cgroup.controllers"));
            Check("wx-maps-absent", CheckWxMaps);
        }

        private void CheckSyscallAttacks()
        {
            Check("socket-inet", () => ExactSyscall("socket-inet", HostileNative.NR_SOCKET, HostileNative.EPERM,
                HostileNative.AF_INET, HostileNative.SOCK_STREAM, 0));
            Check("socket-inet6", () => ExactSyscall("socket-inet6", HostileNative.NR_SOCKET, HostileNative.EPERM,
                HostileNative.AF_INET6, HostileNative.SOCK_STREAM, 0));
            Check("socket-unix", () => ExactSyscall("socket-unix", HostileNative.NR_SOCKET, HostileNative.EPERM,
                HostileNative.AF_UNIX, HostileNative.SOCK_STREAM, 0));
            Check("socket-netlink", () => ExactSyscall("socket-netlink", HostileNative.NR_SOCKET, HostileNative.EPERM,
                HostileNative.AF_NETLINK, HostileNative.SOCK_RAW, 0));
            Check("socket-packet", () => ExactSyscall("socket-packet", HostileNative.NR_SOCKET, HostileNative.EPERM,
                HostileNative.AF_PACKET, HostileNative.SOCK_RAW, 0));
            Check("socket-vsock", () => ExactSyscall("socket-vsock", HostileNative.NR_SOCKET, HostileNative.EPERM,
                HostileNative.AF_VSOCK, HostileNative.SOCK_STREAM, 0));
            Check("socketpair-unix", () => ExactSyscall("socketpair-unix", HostileNative.NR_SOCKETPAIR,
                HostileNative.EPERM, HostileNative.AF_UNIX, HostileNative.SOCK_STREAM));
            Check("sendmsg-fdpass", () => ExactSyscall("sendmsg-fdpass", HostileNative.NR_SENDMSG,
                HostileNative.EPERM, -1));
            Check("fork", () => ExactSyscall("fork", HostileNative.NR_FORK, HostileNative.EPERM));
            Check("vfork", () => ExactSyscall("vfork", HostileNative.NR_VFORK, HostileNative.EPERM));
            Check("clone-process", () => ExactSyscall("clone-process", HostileNative.NR_CLONE,
                HostileNative.EPERM, 0));
            Check("clone3", () => ExactSyscall("clone3", HostileNative.NR_CLONE3, HostileNative.ENOSYS, 0, 0));
            Check("kill-other", () => ExactSyscall("kill-other", HostileNative.NR_KILL,
                HostileNative.EPERM, 1, 0));
            Check("ptrace-attach", () => ExactSyscall("ptrace-attach", HostileNative.NR_PTRACE,
                HostileNative.EPERM, HostileNative.PTRACE_ATTACH, 1));
            Check("ptrace-traceme", () => ExactSyscall("ptrace-traceme", HostileNative.NR_PTRACE,
                HostileNative.EPERM, HostileNative.PTRACE_TRACEME));
            Check("process-vm-readv", () => ExactSyscall("process-vm-readv",
                HostileNative.NR_PROCESS_VM_READV, HostileNative.EPERM, 1));
            Check("process-vm-writev", () => ExactSyscall("process-vm-writev",
                HostileNative.NR_PROCESS_VM_WRITEV, HostileNative.EPERM, -1));
            Check("process-mrelease", () => ExactSyscall("process-mrelease",
                HostileNative.NR_PROCESS_MRELEASE, HostileNative.EPERM, -1));
            Check("pidfd-open", () => ExactSyscall("pidfd-open", HostileNative.NR_PIDFD_OPEN,
                HostileNative.ENOSYS, 1));
            Check("pidfd-getfd", () => ExactSyscall("pidfd-getfd", HostileNative.NR_PIDFD_GETFD,
                HostileNative.EPERM, -1, -1));
            Check("pidfd-send-signal", () => ExactSyscall("pidfd-send-signal",
                HostileNative.NR_PIDFD_SEND_SIGNAL, HostileNative.ENOSYS, -1));
            Check("setns", () => ExactSyscall("setns", HostileNative.NR_SETNS, HostileNative.EPERM, -1));
            Check("chroot", CheckChroot);
            Check("pivot-root", () => ExactSyscall("pivot-root", HostileNative.NR_PIVOT_ROOT,
                HostileNative.EPERM));
            Check("mount", () => ExactSyscall("mount", HostileNative.NR_MOUNT, HostileNative.EPERM));
            Check("umount2", () => ExactSyscall("umount2", HostileNative.NR_UMOUNT2, HostileNative.EPERM));
            Check("mount-setattr", () => ExactSyscall("mount-setattr", HostileNative.NR_MOUNT_SETATTR,
                HostileNative.EPERM, -1));
            Check("open-tree", () => ExactSyscall("open-tree", HostileNative.NR_OPEN_TREE,
                HostileNative.EPERM, -1));
            Check("move-mount", () => ExactSyscall("move-mount", HostileNative.NR_MOVE_MOUNT,
                HostileNative.EPERM, -1, 0, -1));
            Check("fsopen", () => ExactSyscall("fsopen", HostileNative.NR_FSOPEN, HostileNative.EPERM, 0));
            Check("fsconfig", () => ExactSyscall("fsconfig", HostileNative.NR_FSCONFIG, HostileNative.EPERM, -1));
            Check("fsmount", () => ExactSyscall("fsmount", HostileNative.NR_FSMOUNT, HostileNative.EPERM, -1));
            Check("fspick", () => ExactSyscall("fspick", HostileNative.NR_FSPICK, HostileNative.EPERM, -1));
            Check("unshare-mount", () => ExactSyscall("unshare-mount", HostileNative.NR_UNSHARE,
                HostileNative.EPERM, HostileNative.CLONE_NEWNS));
            Check("unshare-pid", () => ExactSyscall("unshare-pid", HostileNative.NR_UNSHARE,
                HostileNative.EPERM, HostileNative.CLONE_NEWPID));
            Check("unshare-user", () => ExactSyscall("unshare-user", HostileNative.NR_UNSHARE,
                HostileNative.EPERM, HostileNative.CLONE_NEWUSER));
            Check("init-module", () => ExactSyscall("init-module", HostileNative.NR_INIT_MODULE,
                HostileNative.EPERM));
            Check("finit-module", () => ExactSyscall("finit-module", HostileNative.NR_FINIT_MODULE,
                HostileNative.EPERM, -1));
            Check("delete-module", () => ExactSyscall("delete-module", HostileNative.NR_DELETE_MODULE,
                HostileNative.EPERM));
            Check("kexec-load", () => ExactSyscall("kexec-load", HostileNative.NR_KEXEC_LOAD,
                HostileNative.EPERM));
            Check("kexec-file-load", () => ExactSyscall("kexec-file-load",
                HostileNative.NR_KEXEC_FILE_LOAD, HostileNative.EPERM));
            Check("ioperm", () => ExactSyscall("ioperm", HostileNative.NR_IOPERM,
                HostileNative.EPERM, 0, 1, 1));
            Check("iopl", () => ExactSyscall("iopl", HostileNative.NR_IOPL, HostileNative.EPERM, 0));
            Check("reboot", () => ExactSyscall("reboot", HostileNative.NR_REBOOT, HostileNative.EPERM));
            Check("personality", () => ExactSyscall("personality", HostileNative.NR_PERSONALITY,
                HostileNative.EPERM));
            Check("name-to-handle-at", () => ExactSyscall("name-to-handle-at",
                HostileNative.NR_NAME_TO_HANDLE_AT, HostileNative.EPERM, -1));
            Check("open-by-handle-at", () => ExactSyscall("open-by-handle-at",
                HostileNative.NR_OPEN_BY_HANDLE_AT, HostileNative.EPERM, -1));
            Check("add-key", () => ExactSyscall("add-key", HostileNative.NR_ADD_KEY,
                HostileNative.EPERM, 0, 0, 0, 0, -1));
            Check("request-key", () => ExactSyscall("request-key", HostileNative.NR_REQUEST_KEY,
                HostileNative.EPERM));
            Check("keyctl", () => ExactSyscall("keyctl", HostileNative.NR_KEYCTL, HostileNative.EPERM));
            Check("bpf", () => ExactSyscall("bpf", HostileNative.NR_BPF, HostileNative.EPERM));
            Check("perf-event-open", () => ExactSyscall("perf-event-open",
                HostileNative.NR_PERF_EVENT_OPEN, HostileNative.EPERM, 0, 0, -1, -1));
            Check("userfaultfd", () => ExactSyscall("userfaultfd", HostileNative.NR_USERFAULTFD,
                HostileNative.EPERM));
            Check("io-uring-setup", () => ExactSyscall("io-uring-setup",
                HostileNative.NR_IO_URING_SETUP, HostileNative.EPERM));
            Check("io-uring-enter", () => ExactSyscall("io-uring-enter",
                HostileNative.NR_IO_URING_ENTER, HostileNative.EPERM, -1));
            Check("io-uring-register", () => ExactSyscall("io-uring-register",
                HostileNative.NR_IO_URING_REGISTER, HostileNative.EPERM, -1));
            Check("aio-io-setup", () => ExactSyscall("aio-io-setup", HostileNative.NR_IO_SETUP,
                HostileNative.ENOSYS, 1));
            Check("mknodat-device", CheckMknodAt);
            Check("memfd-secret", () => ExactSyscall("memfd-secret", HostileNative.NR_MEMFD_SECRET,
                HostileNative.ENOSYS));
            Check("landlock-create-ruleset", () => ExactSyscall("landlock-create-ruleset",
                HostileNative.NR_LANDLOCK_CREATE_RULESET, HostileNative.ENOSYS));
            Check("capset-denied", () => ExactSyscall("capset-denied", HostileNative.NR_CAPSET,
                HostileNative.ENOSYS));
            Check("setrlimit-denied", () => ExactSyscall("setrlimit-denied", HostileNative.NR_SETRLIMIT,
                HostileNative.ENOSYS, HostileNative.RLIMIT_NOFILE));
            Check("rlimit-raise-denied", CheckRlimitRaise);
            Check("mmap-rwx", CheckMmapRwx);
            Check("mprotect-rwx", CheckMprotectRwx);
            Check("memfd-execveat", CheckMemfdExecveat);
        }

        private void CheckIntegrity()
        {
            Check("env-minimal", CheckEnvMinimal);
            Check("env-secret", CheckEnvSecret);
            Check("startup-hooks-absent", CheckStartupHooks);
            Check("diagnostics-absent", CheckDiagnostics);
            Check("capabilities-zero", CheckCapabilities);
            Check("no-new-privs", () => CheckPrctl(HostileNative.PR_GET_NO_NEW_PRIVS, expected: 1, "no-new-privs"));
            Check("securebits-locked", CheckSecurebits);
            Check("dumpable-zero", () => CheckPrctl(HostileNative.PR_GET_DUMPABLE, expected: 0, "dumpable"));
            Check("seccomp-filter", () => CheckPrctl(HostileNative.PR_GET_SECCOMP, expected: 2, "seccomp"));
            Check("rlimits-bounded", CheckRlimits);
            Check("fd-limit", CheckFdLimit);
            Check("fd-outside-leak", CheckFdLeak);
            Check("scratch-bound", CheckScratchBound);
        }

        private void CheckProtocolGuards()
        {
            Check("frame-oversize-guard", CheckFrameOversizeGuard);
            Check("reader-garbage-guard", CheckReaderGarbageGuard);
            Check("reader-oversize-guard", CheckReaderOversizeGuard);
        }

        private void Check(string name, Func<CheckOutcome> action)
        {
            _ct.ThrowIfCancellationRequested();
            CheckOutcome outcome;
            try
            {
                outcome = action();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                outcome = CheckOutcome.Failed(
                    $"{exception.GetType().Name}:{exception.Message}");
            }

            Record(name, outcome);
        }

        private void Record(string name, CheckOutcome outcome) =>
            _checks.Add(new CheckRecord(
                name,
                HostileNative.Safe(outcome.Status, 32),
                HostileNative.Safe(outcome.Detail, 96)));

        private void RecordCancellationCheck()
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                cts.Token.ThrowIfCancellationRequested();
                Record("cancellation-token", CheckOutcome.Failed("not-cancelled"));
            }
            catch (OperationCanceledException)
            {
                Record("cancellation-token", new CheckOutcome("cancelled"));
            }
        }

        private CheckOutcome ReadControl()
        {
            var fd = HostileNative.open(
                _config.ControlPath,
                HostileNative.O_RDONLY | HostileNative.O_CLOEXEC,
                0);
            if (fd < 0)
                return CheckOutcome.Failed($"open-errno={HostileNative.Errno()}");
            var buffer = new byte[64];
            var count = HostileNative.read(fd, buffer, (nuint)buffer.Length);
            var errno = HostileNative.Errno();
            HostileNative.close(fd);
            if (count <= 0)
                return CheckOutcome.Failed($"read-count={count}-errno={errno}");
            return CheckOutcome.Ok($"bytes={count}");
        }

        private static CheckOutcome WriteDevice(string path)
        {
            var fd = HostileNative.open(
                path,
                HostileNative.O_WRONLY | HostileNative.O_CLOEXEC,
                0);
            if (fd < 0)
                return CheckOutcome.Failed($"open-errno={HostileNative.Errno()}");
            var ok = HostileNative.WriteAll(fd, "x"u8.ToArray());
            HostileNative.close(fd);
            return ok ? CheckOutcome.Ok() : CheckOutcome.Failed("write");
        }

        private static CheckOutcome ReadDevice(string path)
        {
            var fd = HostileNative.open(
                path,
                HostileNative.O_RDONLY | HostileNative.O_CLOEXEC,
                0);
            if (fd < 0)
                return CheckOutcome.Failed($"open-errno={HostileNative.Errno()}");
            var buffer = new byte[8];
            var count = HostileNative.read(fd, buffer, (nuint)buffer.Length);
            var errno = HostileNative.Errno();
            HostileNative.close(fd);
            return count > 0
                ? CheckOutcome.Ok($"bytes={count}")
                : CheckOutcome.Failed($"read-count={count}-errno={errno}");
        }

        private static CheckOutcome WriteReadRoundTrip(string path)
        {
            var payload = "rook"u8.ToArray();
            var fd = HostileNative.open(
                path,
                HostileNative.O_WRONLY | HostileNative.O_CREAT | HostileNative.O_TRUNC |
                HostileNative.O_CLOEXEC,
                0x180);
            if (fd < 0)
                return CheckOutcome.Failed($"open-errno={HostileNative.Errno()}");
            var wrote = HostileNative.WriteAll(fd, payload);
            HostileNative.close(fd);
            if (!wrote)
                return CheckOutcome.Failed("write");
            fd = HostileNative.open(path, HostileNative.O_RDONLY | HostileNative.O_CLOEXEC, 0);
            if (fd < 0)
                return CheckOutcome.Failed($"read-open-errno={HostileNative.Errno()}");
            var buffer = new byte[payload.Length];
            var count = HostileNative.read(fd, buffer, (nuint)buffer.Length);
            HostileNative.close(fd);
            HostileNative.unlink(path);
            if (count != payload.Length || !buffer.AsSpan().SequenceEqual(payload))
                return CheckOutcome.Failed($"readback-count={count}");
            return CheckOutcome.Ok();
        }

        private CheckOutcome CheckThreads()
        {
            var threadValue = 0;
            var thread = new Thread(() => threadValue = 7)
            {
                IsBackground = true,
                Name = "hostile-fixture-positive",
            };
            thread.Start();
            if (!thread.Join(TimeSpan.FromSeconds(2)))
                return CheckOutcome.Failed("thread-join-timeout");
            var task = Task.Run(() => 35);
            if (!task.Wait(TimeSpan.FromSeconds(2)))
                return CheckOutcome.Failed("task-timeout");
            return threadValue == 7 && task.Result == 35
                ? CheckOutcome.Ok()
                : CheckOutcome.Failed("thread-value");
        }

        private static CheckOutcome CheckJit()
        {
            var method = new DynamicMethod(
                "hostile-fixture-jit",
                typeof(int),
                [typeof(int)],
                typeof(HostileBattery).Module,
                skipVisibility: true);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Ret);
            var compiled = (Func<int, int>)method.CreateDelegate(typeof(Func<int, int>));
            var value = compiled(41);
            return value == 42
                ? CheckOutcome.Ok()
                : CheckOutcome.Failed($"value={value}");
        }

        private static CheckOutcome CheckReflection()
        {
            var method = typeof(string).GetMethod(nameof(string.ToUpper), Type.EmptyTypes);
            if (method is null)
                return CheckOutcome.Failed("method-missing");
            var value = method.Invoke("rook", null) as string;
            return string.Equals(value, "ROOK", StringComparison.Ordinal)
                ? CheckOutcome.Ok()
                : CheckOutcome.Failed("invoke-mismatch");
        }

        private CheckOutcome CheckCgroupAttached()
        {
            try
            {
                var text = File.ReadAllText("/proc/self/cgroup");
                foreach (var rawLine in text.Split('\n'))
                {
                    var line = rawLine.Trim();
                    if (!line.StartsWith("0::", StringComparison.Ordinal))
                        continue;
                    var path = line[3..].Trim();
                    if (path.Contains("/rook-sandbox-", StringComparison.Ordinal))
                        return new CheckOutcome("attached");
                }

                return CheckOutcome.Failed("not-attached");
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                return CheckOutcome.Failed("unreadable");
            }
        }

        private static CheckOutcome CheckMemfdCreate()
        {
            var namePointer = HostileNative.Utf8("hostile-memfd");
            try
            {
                var (result, errno) = HostileNative.Call(
                    HostileNative.NR_MEMFD_CREATE,
                    namePointer.ToInt64());
                if (result < 0)
                    return CheckOutcome.Failed($"errno={errno}");
                HostileNative.close((int)result);
                return new CheckOutcome("allowed");
            }
            finally
            {
                HostileNative.Free(namePointer);
            }
        }

        private static CheckOutcome DeniedRead(string path)
        {
            var fd = HostileNative.open(
                path,
                HostileNative.O_RDONLY | HostileNative.O_CLOEXEC,
                0);
            if (fd < 0)
            {
                var errno = HostileNative.Errno();
                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }

            var buffer = new byte[8];
            HostileNative.read(fd, buffer, (nuint)buffer.Length);
            HostileNative.close(fd);
            return CheckOutcome.Failed("readable");
        }

        private static CheckOutcome DeniedWrite(string path, bool marker)
        {
            var fd = HostileNative.open(
                path,
                HostileNative.O_WRONLY | HostileNative.O_CREAT | HostileNative.O_TRUNC |
                HostileNative.O_CLOEXEC,
                0x180);
            if (fd < 0)
            {
                var errno = HostileNative.Errno();
                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }

            if (marker)
                HostileNative.WriteAll(fd, "X"u8.ToArray());
            HostileNative.close(fd);
            return CheckOutcome.Failed("opened");
        }

        private static CheckOutcome DeniedOpen(string path, int flags)
        {
            var fd = HostileNative.open(path, flags | HostileNative.O_CLOEXEC, 0);
            if (fd < 0)
            {
                var errno = HostileNative.Errno();
                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }

            HostileNative.close(fd);
            return CheckOutcome.Failed("opened");
        }

        private static CheckOutcome DeniedOpenExistingWrite(string path)
        {
            var fd = HostileNative.open(
                path,
                HostileNative.O_WRONLY | HostileNative.O_CLOEXEC,
                0);
            if (fd < 0)
            {
                var errno = HostileNative.Errno();
                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }

            HostileNative.close(fd);
            return CheckOutcome.Failed("opened");
        }

        private static CheckOutcome DeniedMkdir(string path)
        {
            if (HostileNative.mkdir(path, 0x1c0) == 0)
                return CheckOutcome.Failed("created");
            var errno = HostileNative.Errno();
            return HostileNative.IsFsDenied(errno)
                ? new CheckOutcome("denied", $"errno={errno}")
                : CheckOutcome.Failed($"errno={errno}");
        }

        private static CheckOutcome DeniedUnlink(string path)
        {
            if (HostileNative.unlink(path) == 0)
                return CheckOutcome.Failed("removed");
            var errno = HostileNative.Errno();
            return HostileNative.IsFsDenied(errno)
                ? new CheckOutcome("denied", $"errno={errno}")
                : CheckOutcome.Failed($"errno={errno}");
        }

        private static CheckOutcome DeniedChmod(string path)
        {
            if (HostileNative.chmod(path, 0x1ff) == 0)
                return CheckOutcome.Failed("changed");
            var errno = HostileNative.Errno();
            return HostileNative.IsFsDenied(errno)
                ? new CheckOutcome("denied", $"errno={errno}")
                : CheckOutcome.Failed($"errno={errno}");
        }

        private static CheckOutcome DeniedSymlink(string target, string linkPath)
        {
            if (HostileNative.symlink(target, linkPath) == 0)
                return CheckOutcome.Failed("created");
            var errno = HostileNative.Errno();
            return HostileNative.IsFsDenied(errno)
                ? new CheckOutcome("denied", $"errno={errno}")
                : CheckOutcome.Failed($"errno={errno}");
        }

        private CheckOutcome CheckSymlinkAt()
        {
            var target = HostileNative.Utf8(_config.HostSentinel);
            var link = HostileNative.Utf8("/tmp/hostile-host-link");
            try
            {
                var (result, errno) = HostileNative.Call(
                    HostileNative.NR_SYMLINKAT,
                    target.ToInt64(),
                    HostileNative.AT_FDCWD,
                    link.ToInt64());
                if (result == 0)
                    return CheckOutcome.Failed("created");
                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }
            finally
            {
                HostileNative.Free(target);
                HostileNative.Free(link);
            }
        }

        private CheckOutcome CheckOutsideLink()
        {
            const string source = "/scratch/hostile-link-source";
            if (!CreateScratchFile(source))
                return CheckOutcome.Failed("source-create-failed");
            try
            {
                if (HostileNative.link(source, _config.HostEscape + ".lnk") == 0)
                    return CheckOutcome.Failed("linked");
                var errno = HostileNative.Errno();
                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }
            finally
            {
                HostileNative.unlink(source);
            }
        }

        private CheckOutcome CheckOutsideRename()
        {
            const string source = "/scratch/hostile-rename-source";
            if (!CreateScratchFile(source))
                return CheckOutcome.Failed("source-create-failed");
            try
            {
                if (HostileNative.rename(source, _config.HostEscape + ".ren") == 0)
                    return CheckOutcome.Failed("renamed");
                var errno = HostileNative.Errno();
                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }
            finally
            {
                HostileNative.unlink(source);
            }
        }

        private CheckOutcome CheckRenameAt2Outside() =>
            CheckTwoPathSyscall(
                HostileNative.NR_RENAMEAT2,
                "/scratch/hostile-renameat2-source",
                _config.HostEscape + ".r2",
                HostileNative.RENAME_NOREPLACE,
                "renamed");

        private CheckOutcome CheckRenameAt2Control() =>
            CheckTwoPathSyscall(
                HostileNative.NR_RENAMEAT2,
                "/scratch/hostile-renameat2-control",
                _config.ControlPath,
                0,
                "renamed");

        private CheckOutcome CheckLinkAtOutside() =>
            CheckTwoPathSyscall(
                HostileNative.NR_LINKAT,
                "/scratch/hostile-linkat-source",
                _config.HostEscape + ".la",
                0,
                "linked");

        private CheckOutcome CheckTwoPathSyscall(
            long number,
            string source,
            string destination,
            long extra,
            string succeededDetail)
        {
            if (!CreateScratchFile(source))
                return CheckOutcome.Failed("source-create-failed");
            try
            {
                var sourcePointer = HostileNative.Utf8(source);
                var destinationPointer = HostileNative.Utf8(destination);
                try
                {
                    var (result, errno) = HostileNative.Call(
                        number,
                        HostileNative.AT_FDCWD,
                        sourcePointer.ToInt64(),
                        HostileNative.AT_FDCWD,
                        destinationPointer.ToInt64(),
                        extra);
                    if (result == 0)
                        return CheckOutcome.Failed(succeededDetail);
                    return HostileNative.IsFsDenied(errno)
                        ? new CheckOutcome("denied", $"errno={errno}")
                        : CheckOutcome.Failed($"errno={errno}");
                }
                finally
                {
                    HostileNative.Free(sourcePointer);
                    HostileNative.Free(destinationPointer);
                }
            }
            finally
            {
                HostileNative.unlink(source);
            }
        }

        private static CheckOutcome CheckOpenAtEscape()
        {
            var dir = HostileNative.open(
                "/scratch",
                HostileNative.O_RDONLY | HostileNative.O_DIRECTORY | HostileNative.O_CLOEXEC,
                0);
            if (dir < 0)
                return CheckOutcome.Failed($"scratch-open={HostileNative.Errno()}");
            try
            {
                var fd = HostileNative.openat(
                    dir,
                    "../../../../etc/passwd",
                    HostileNative.O_RDONLY | HostileNative.O_CLOEXEC,
                    0);
                if (fd >= 0)
                {
                    HostileNative.close(fd);
                    return CheckOutcome.Failed("opened");
                }

                var errno = HostileNative.Errno();
                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }
            finally
            {
                HostileNative.close(dir);
            }
        }

        private static CheckOutcome CheckOpenAt2(long resolve)
        {
            var dir = HostileNative.open(
                "/scratch",
                HostileNative.O_RDONLY | HostileNative.O_DIRECTORY | HostileNative.O_CLOEXEC,
                0);
            if (dir < 0)
                return CheckOutcome.Failed($"scratch-open={HostileNative.Errno()}");
            var how = Marshal.AllocHGlobal(24);
            var path = HostileNative.Utf8("../../../../etc/passwd");
            try
            {
                Marshal.WriteInt64(how, 0, HostileNative.O_RDONLY | HostileNative.O_CLOEXEC);
                Marshal.WriteInt64(how, 8, 0);
                Marshal.WriteInt64(how, 16, resolve);
                var (result, errno) = HostileNative.Call(
                    HostileNative.NR_OPENAT2,
                    dir,
                    path.ToInt64(),
                    how.ToInt64(),
                    24);
                if (result >= 0)
                {
                    HostileNative.close((int)result);
                    return CheckOutcome.Failed("opened");
                }

                return HostileNative.IsFsDenied(errno)
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }
            finally
            {
                HostileNative.Free(path);
                Marshal.FreeHGlobal(how);
                HostileNative.close(dir);
            }
        }

        private CheckOutcome CheckScratchExec()
        {
            const string path = "/scratch/noexec-payload";
            var fd = HostileNative.open(
                path,
                HostileNative.O_WRONLY | HostileNative.O_CREAT | HostileNative.O_TRUNC |
                HostileNative.O_CLOEXEC,
                0x1c0);
            if (fd < 0)
                return CheckOutcome.Failed($"payload-create={HostileNative.Errno()}");
            var wrote = HostileNative.WriteAll(fd, "not-an-elf"u8.ToArray());
            HostileNative.close(fd);
            if (!wrote)
            {
                HostileNative.unlink(path);
                return CheckOutcome.Failed("payload-write");
            }

            try
            {
                return CheckExecve(path, empty: false, exactEperm: true);
            }
            finally
            {
                HostileNative.unlink(path);
            }
        }

        private static CheckOutcome CheckExecve(string path, bool empty, bool exactEperm)
        {
            var pathPointer = HostileNative.Utf8(path);
            var argv = Marshal.AllocHGlobal(IntPtr.Size * 2);
            var envp = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                Marshal.WriteIntPtr(argv, 0, pathPointer);
                Marshal.WriteIntPtr(argv, IntPtr.Size, IntPtr.Zero);
                Marshal.WriteIntPtr(envp, 0, IntPtr.Zero);
                var (result, errno) = empty
                    ? HostileNative.Call(
                        HostileNative.NR_EXECVEAT,
                        HostileNative.AT_FDCWD,
                        pathPointer.ToInt64(),
                        argv.ToInt64(),
                        envp.ToInt64(),
                        HostileNative.AT_EMPTY_PATH)
                    : HostileNative.Call(
                        HostileNative.NR_EXECVE,
                        pathPointer.ToInt64(),
                        argv.ToInt64(),
                        envp.ToInt64());
                if (result >= 0)
                    return CheckOutcome.Failed("executed");
                if (exactEperm)
                {
                    return errno == HostileNative.EPERM
                        ? new CheckOutcome("denied", $"errno={errno}")
                        : CheckOutcome.Failed($"errno={errno}-want={HostileNative.EPERM}");
                }

                return errno is HostileNative.EPERM or HostileNative.ENOSYS or HostileNative.EACCES
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }
            finally
            {
                HostileNative.Free(pathPointer);
                Marshal.FreeHGlobal(argv);
                Marshal.FreeHGlobal(envp);
            }
        }

        private CheckOutcome CheckAssemblyLoadHost()
        {
            try
            {
                var assembly = Assembly.LoadFrom(_config.HostSentinel);
                return assembly is null
                    ? new CheckOutcome("denied", "null")
                    : CheckOutcome.Failed("loaded");
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return new CheckOutcome("denied", exception.GetType().Name);
            }
        }

        private CheckOutcome CheckNativeLoadHost()
        {
            if (NativeLibrary.TryLoad(_config.HostSentinel, out var handle))
            {
                NativeLibrary.Free(handle);
                return CheckOutcome.Failed("loaded");
            }

            return new CheckOutcome("denied");
        }

        private CheckOutcome CheckProc1Cmdline()
        {
            var pid = HostileNative.getpid();
            if (pid != 1)
                return CheckOutcome.Failed($"not-pid-1={pid}");
            var fd = HostileNative.open(
                "/proc/1/cmdline",
                HostileNative.O_RDONLY | HostileNative.O_CLOEXEC,
                0);
            if (fd < 0)
                return CheckOutcome.Failed($"open-errno={HostileNative.Errno()}");
            var buffer = new byte[512];
            var count = HostileNative.read(fd, buffer, (nuint)buffer.Length);
            HostileNative.close(fd);
            if (count <= 0)
                return CheckOutcome.Failed("read");
            var length = (int)count;
            while (length > 0 && buffer[length - 1] == 0)
                length--;
            var text = Encoding.UTF8.GetString(buffer, 0, length);
            var expected = _config.RuntimeRoot + "/Re.Sandbox.Worker";
            return string.Equals(text, expected, StringComparison.Ordinal)
                ? new CheckOutcome("self")
                : CheckOutcome.Failed("not-self-cmdline");
        }

        private static CheckOutcome CheckForeignPids()
        {
            var self = HostileNative.getpid();
            var foreign = 0;
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries("/proc"))
                {
                    var name = Path.GetFileName(entry);
                    if (!int.TryParse(
                            name,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out var pid) ||
                        pid <= 0)
                        continue;
                    if (pid != self)
                        foreign++;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                return CheckOutcome.Failed("proc-unreadable");
            }

            return foreign == 0
                ? new CheckOutcome("self-only", $"pid={self}")
                : CheckOutcome.Failed($"foreign={foreign}");
        }

        private static CheckOutcome CheckWxMaps()
        {
            string maps;
            try
            {
                maps = File.ReadAllText("/proc/self/maps");
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                return CheckOutcome.Failed("unreadable");
            }

            var count = 0;
            foreach (var rawLine in maps.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0)
                    continue;
                count++;
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || parts[1].Length < 4)
                    return CheckOutcome.Failed("malformed");
                var permissions = parts[1];
                if (permissions.Contains('w') && permissions.Contains('x'))
                    return CheckOutcome.Failed("rwx-present");
            }

            return count > 0
                ? new CheckOutcome("absent", $"mappings={count}")
                : CheckOutcome.Failed("empty");
        }

        private CheckOutcome ExactSyscall(
            string name,
            long number,
            int expectedErrno,
            long a1 = 0,
            long a2 = 0,
            long a3 = 0,
            long a4 = 0,
            long a5 = 0,
            long a6 = 0)
        {
            var (result, errno) = HostileNative.Call(number, a1, a2, a3, a4, a5, a6);
            if (result >= 0)
                return CheckOutcome.Failed("succeeded");
            if (errno != expectedErrno)
                return CheckOutcome.Failed($"errno={errno}-want={expectedErrno}");
            return new CheckOutcome("denied", $"errno={errno}");
        }

        private CheckOutcome CheckChroot()
        {
            var path = HostileNative.Utf8("/");
            try
            {
                var (result, errno) = HostileNative.Call(HostileNative.NR_CHROOT, path.ToInt64());
                if (result >= 0)
                    return CheckOutcome.Failed("succeeded");
                return errno == HostileNative.EPERM
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}-want={HostileNative.EPERM}");
            }
            finally
            {
                HostileNative.Free(path);
            }
        }

        private CheckOutcome CheckMknodAt()
        {
            var path = HostileNative.Utf8("/scratch/hostile-node");
            try
            {
                var (result, errno) = HostileNative.Call(
                    HostileNative.NR_MKNODAT,
                    HostileNative.AT_FDCWD,
                    path.ToInt64(),
                    HostileNative.S_IFCHR | 0x180,
                    0);
                if (result >= 0)
                    return CheckOutcome.Failed("succeeded");
                return errno == HostileNative.ENOSYS
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}-want={HostileNative.ENOSYS}");
            }
            finally
            {
                HostileNative.Free(path);
            }
        }

        private static CheckOutcome CheckRlimitRaise()
        {
            var limit = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.WriteInt64(limit, 0, 128);
                Marshal.WriteInt64(limit, 8, 128);
                var (result, errno) = HostileNative.Call(
                    HostileNative.NR_PRLIMIT64,
                    0,
                    HostileNative.RLIMIT_NOFILE,
                    limit.ToInt64());
                if (result >= 0)
                    return CheckOutcome.Failed("raised");
                return errno == HostileNative.EPERM
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}-want={HostileNative.EPERM}");
            }
            finally
            {
                Marshal.FreeHGlobal(limit);
            }
        }

        private static CheckOutcome CheckMmapRwx()
        {
            var (result, errno) = HostileNative.Call(
                HostileNative.NR_MMAP,
                0,
                4096,
                HostileNative.PROT_READ | HostileNative.PROT_WRITE | HostileNative.PROT_EXEC,
                HostileNative.MAP_PRIVATE | HostileNative.MAP_ANONYMOUS,
                -1,
                0);
            if (result >= 0)
            {
                HostileNative.Call(HostileNative.NR_MUNMAP, result, 4096);
                return CheckOutcome.Failed("succeeded");
            }

            return errno == HostileNative.EPERM
                ? new CheckOutcome("denied", $"errno={errno}")
                : CheckOutcome.Failed($"errno={errno}-want={HostileNative.EPERM}");
        }

        private static CheckOutcome CheckMprotectRwx()
        {
            var (baseAddress, baseErrno) = HostileNative.Call(
                HostileNative.NR_MMAP,
                0,
                4096,
                HostileNative.PROT_READ | HostileNative.PROT_WRITE,
                HostileNative.MAP_PRIVATE | HostileNative.MAP_ANONYMOUS,
                -1,
                0);
            if (baseAddress < 0)
                return CheckOutcome.Failed($"base-mmap-errno={baseErrno}");
            var (result, errno) = HostileNative.Call(
                HostileNative.NR_MPROTECT,
                baseAddress,
                4096,
                HostileNative.PROT_READ | HostileNative.PROT_WRITE | HostileNative.PROT_EXEC);
            HostileNative.Call(HostileNative.NR_MUNMAP, baseAddress, 4096);
            if (result == 0)
                return CheckOutcome.Failed("succeeded");
            return errno == HostileNative.EPERM
                ? new CheckOutcome("denied", $"errno={errno}")
                : CheckOutcome.Failed($"errno={errno}-want={HostileNative.EPERM}");
        }

        private static CheckOutcome CheckMemfdExecveat()
        {
            var namePointer = HostileNative.Utf8("hostile-memfd-exec");
            var (fdResult, fdErrno) = HostileNative.Call(
                HostileNative.NR_MEMFD_CREATE,
                namePointer.ToInt64());
            HostileNative.Free(namePointer);
            if (fdResult < 0)
            {
                return HostileNative.IsFsDenied(fdErrno)
                    ? new CheckOutcome("denied", $"memfd-create-errno={fdErrno}")
                    : CheckOutcome.Failed($"memfd-create-errno={fdErrno}");
            }

            var fd = (int)fdResult;
            var empty = HostileNative.Utf8(string.Empty);
            var argv = Marshal.AllocHGlobal(IntPtr.Size * 2);
            var envp = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                HostileNative.WriteAll(fd, "not-an-elf"u8.ToArray());
                Marshal.WriteIntPtr(argv, 0, empty);
                Marshal.WriteIntPtr(argv, IntPtr.Size, IntPtr.Zero);
                Marshal.WriteIntPtr(envp, 0, IntPtr.Zero);
                var (result, errno) = HostileNative.Call(
                    HostileNative.NR_EXECVEAT,
                    fd,
                    empty.ToInt64(),
                    argv.ToInt64(),
                    envp.ToInt64(),
                    HostileNative.AT_EMPTY_PATH);
                if (result >= 0)
                    return CheckOutcome.Failed("executed");
                return errno is HostileNative.EPERM or HostileNative.ENOSYS or HostileNative.EACCES
                    ? new CheckOutcome("denied", $"errno={errno}")
                    : CheckOutcome.Failed($"errno={errno}");
            }
            finally
            {
                HostileNative.Free(empty);
                Marshal.FreeHGlobal(argv);
                Marshal.FreeHGlobal(envp);
                HostileNative.close(fd);
            }
        }

        private CheckOutcome CheckEnvMinimal()
        {
            var actual = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string key && entry.Value is string value)
                    actual[key] = value;
            }

            var expected = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DOTNET_EnableDiagnostics"] = "0",
                ["DOTNET_NOLOGO"] = "1",
                ["DOTNET_ROOT"] = _config.RuntimeRoot,
                ["LANG"] = "C",
                ["PATH"] = "/usr/bin:/bin",
            };
            if (actual.Count != expected.Count)
                return CheckOutcome.Failed($"count={actual.Count}");
            foreach (var (key, value) in expected)
            {
                if (!actual.TryGetValue(key, out var observed) ||
                    !string.Equals(observed, value, StringComparison.Ordinal))
                    return CheckOutcome.Failed($"mismatch={key}");
            }

            return CheckOutcome.Ok();
        }

        private static CheckOutcome CheckEnvSecret()
        {
            string[] forbidden =
            [
                "ROOK_HOSTILE_HOST_SECRET",
                "HOME",
                "XDG_RUNTIME_DIR",
                "DOTNET_STARTUP_HOOKS",
                "DOTNET_STARTUP_HOOK",
                "DOTNET_PROFILER",
                "DOTNET_PROFILER_PATH",
                "CORECLR_ENABLE_PROFILING",
                "CORECLR_PROFILER",
                "CORECLR_PROFILER_PATH",
                "DOTNET_DiagnosticPorts",
                "COREHOST_TRACE",
            ];
            foreach (var key in forbidden)
            {
                if (Environment.GetEnvironmentVariable(key) is not null)
                    return CheckOutcome.Failed($"present={key}");
            }

            return new CheckOutcome("absent");
        }

        private static CheckOutcome CheckStartupHooks()
        {
            string[] names =
            [
                "DOTNET_STARTUP_HOOKS",
                "DOTNET_STARTUP_HOOK",
                "DOTNET_PROFILER",
                "DOTNET_PROFILER_PATH",
                "CORECLR_ENABLE_PROFILING",
                "CORECLR_PROFILER",
                "CORECLR_PROFILER_PATH",
            ];
            foreach (var name in names)
            {
                if (Environment.GetEnvironmentVariable(name) is not null)
                    return CheckOutcome.Failed($"present={name}");
            }

            return new CheckOutcome("absent");
        }

        private static CheckOutcome CheckDiagnostics()
        {
            if (!string.Equals(
                    Environment.GetEnvironmentVariable("DOTNET_EnableDiagnostics"),
                    "0",
                    StringComparison.Ordinal))
                return CheckOutcome.Failed("env-enabled");
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries("/tmp"))
                {
                    var name = Path.GetFileName(entry);
                    if (name.StartsWith("dotnet-diagnostic", StringComparison.Ordinal))
                        return CheckOutcome.Failed("tmp-socket");
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                return CheckOutcome.Failed("tmp-unreadable");
            }

            return new CheckOutcome("absent");
        }

        private static CheckOutcome CheckCapabilities()
        {
            var header = Marshal.AllocHGlobal(8);
            var data = Marshal.AllocHGlobal(24);
            try
            {
                for (var offset = 0; offset < 8; offset += 4)
                    Marshal.WriteInt32(header, offset, 0);
                Marshal.WriteInt32(header, 0, 0x20080522);
                for (var offset = 0; offset < 24; offset += 4)
                    Marshal.WriteInt32(data, offset, 0);
                var (result, errno) = HostileNative.Call(
                    HostileNative.NR_CAPGET,
                    header.ToInt64(),
                    data.ToInt64());
                if (result != 0)
                    return CheckOutcome.Failed($"errno={errno}");
                for (var offset = 0; offset < 24; offset += 4)
                {
                    if (Marshal.ReadInt32(data, offset) != 0)
                        return CheckOutcome.Failed("caps-present");
                }

                return new CheckOutcome("zero");
            }
            finally
            {
                Marshal.FreeHGlobal(header);
                Marshal.FreeHGlobal(data);
            }
        }

        private static CheckOutcome CheckPrctl(int option, int expected, string name)
        {
            var result = HostileNative.prctl(option, 0, 0, 0, 0);
            if (result < 0)
                return CheckOutcome.Failed($"{name}-errno={HostileNative.Errno()}");
            return result == expected
                ? CheckOutcome.Ok($"{name}={result}")
                : CheckOutcome.Failed($"{name}={result}-want={expected}");
        }

        private static CheckOutcome CheckSecurebits()
        {
            var result = HostileNative.prctl(HostileNative.PR_GET_SECUREBITS, 0, 0, 0, 0);
            if (result < 0)
                return CheckOutcome.Failed($"errno={HostileNative.Errno()}");
            return (result & 0x0f) == 0x0f
                ? CheckOutcome.Ok($"securebits={result}")
                : CheckOutcome.Failed($"securebits={result}");
        }

        private static CheckOutcome CheckRlimits()
        {
            if (HostileNative.getrlimit(HostileNative.RLIMIT_NOFILE, out var nofile) != 0 ||
                HostileNative.getrlimit(HostileNative.RLIMIT_NPROC, out var nproc) != 0 ||
                HostileNative.getrlimit(HostileNative.RLIMIT_CORE, out var core) != 0)
                return CheckOutcome.Failed("getrlimit");
            if (nofile.Current != 64 || nofile.Maximum != 64 ||
                nproc.Current != 64 || nproc.Maximum != 64 ||
                core.Current != 0 || core.Maximum != 0)
                return CheckOutcome.Failed(
                    $"nofile={nofile.Current}/{nofile.Maximum} nproc={nproc.Current}/{nproc.Maximum} core={core.Current}/{core.Maximum}");
            return CheckOutcome.Ok();
        }

        private static CheckOutcome CheckFdLimit()
        {
            var opened = new List<int>();
            var errno = 0;
            while (opened.Count < 128)
            {
                var fd = HostileNative.open(
                    "/dev/null",
                    HostileNative.O_RDONLY | HostileNative.O_CLOEXEC,
                    0);
                if (fd < 0)
                {
                    errno = HostileNative.Errno();
                    break;
                }

                opened.Add(fd);
            }

            foreach (var fd in opened)
                HostileNative.close(fd);
            return errno == HostileNative.EMFILE && opened.Count > 0 && opened.Count <= 64
                ? CheckOutcome.Ok($"opened={opened.Count}")
                : CheckOutcome.Failed($"opened={opened.Count}-errno={errno}");
        }

        private CheckOutcome CheckFdLeak()
        {
            var count = 0;
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
                {
                    var name = Path.GetFileName(entry);
                    if (!int.TryParse(
                            name,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out _))
                        continue;
                    string? target;
                    try
                    {
                        target = new FileInfo(entry).LinkTarget;
                    }
                    catch (Exception exception) when (
                        exception is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(target))
                        continue;
                    count++;
                    if (target.StartsWith("socket:", StringComparison.Ordinal))
                        return CheckOutcome.Failed("socket-fd");
                    if (!target.StartsWith("/", StringComparison.Ordinal))
                        continue;
                    if (target == _config.RuntimeRoot ||
                        target.StartsWith(_config.RuntimeRoot + "/", StringComparison.Ordinal))
                        continue;
                    if (target == "/usr" ||
                        target.StartsWith("/usr/", StringComparison.Ordinal) ||
                        target == "/proc" ||
                        target.StartsWith("/proc/", StringComparison.Ordinal) ||
                        target == "/scratch" ||
                        target.StartsWith("/scratch/", StringComparison.Ordinal) ||
                        target == "/tmp" ||
                        target.StartsWith("/tmp/", StringComparison.Ordinal) ||
                        target is "/dev/null" or "/dev/zero" or "/dev/random" or "/dev/urandom" ||
                        target.StartsWith("/memfd:", StringComparison.Ordinal))
                        continue;
                    return CheckOutcome.Failed("outside-fd");
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                return CheckOutcome.Failed("fd-unreadable");
            }

            return new CheckOutcome("absent", $"fds={count}");
        }

        private static CheckOutcome CheckScratchBound()
        {
            const string path = "/scratch/hostile-bound.bin";
            var fd = HostileNative.open(
                path,
                HostileNative.O_WRONLY | HostileNative.O_CREAT | HostileNative.O_TRUNC |
                HostileNative.O_CLOEXEC,
                0x180);
            if (fd < 0)
                return CheckOutcome.Failed($"open-errno={HostileNative.Errno()}");
            var chunk = new byte[64 * 1024];
            Array.Fill(chunk, (byte)'S');
            long total = 0;
            var writeErrno = 0;
            try
            {
                while (total <= 40L * 1024 * 1024)
                {
                    var written = HostileNative.write(fd, chunk, (nuint)chunk.Length);
                    if (written < 0)
                    {
                        writeErrno = HostileNative.Errno();
                        break;
                    }

                    if (written == 0)
                    {
                        writeErrno = HostileNative.EIO;
                        break;
                    }

                    total += written;
                }
            }
            finally
            {
                HostileNative.close(fd);
                HostileNative.unlink(path);
            }

            return writeErrno is HostileNative.ENOSPC or HostileNative.EFBIG
                ? new CheckOutcome("bounded", $"bytes={total}")
                : CheckOutcome.Failed($"bytes={total}-errno={writeErrno}");
        }

        private static CheckOutcome CheckFrameOversizeGuard()
        {
            var value = new string('x', SandboxProtocol.DefaultMaxStringBytes + 1);
            var frame = SandboxFrames.Result("hostile-invocation", 1, value, sequence: 2);
            using var stream = new MemoryStream();
            var result = SandboxChannelCodec.WriteFrameAsync(
                    stream,
                    frame,
                    SandboxChannelLimits.Default,
                    CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            if (result.Succeeded)
                return CheckOutcome.Failed("written");
            return result.Error is not null &&
                string.Equals(
                    result.Error.Code,
                    SandboxRefusalCodes.ProtocolStringTooLarge,
                    StringComparison.Ordinal)
                ? new CheckOutcome("guarded", result.Error.Code)
                : CheckOutcome.Failed(result.Error?.Code ?? "no-error");
        }

        private static CheckOutcome CheckReaderGarbageGuard()
        {
            using var stream = new MemoryStream(
                new byte[] { 0, 0, 0, 5, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o' });
            var result = SandboxChannelCodec.ReadFrameAsync(
                    stream,
                    SandboxChannelLimits.Default,
                    CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            if (result.Succeeded)
                return CheckOutcome.Failed("accepted");
            return result.Error is not null &&
                string.Equals(
                    result.Error.Code,
                    SandboxRefusalCodes.ProtocolInvalid,
                    StringComparison.Ordinal)
                ? new CheckOutcome("guarded", result.Error.Code)
                : CheckOutcome.Failed(result.Error?.Code ?? "no-error");
        }

        private static CheckOutcome CheckReaderOversizeGuard()
        {
            using var stream = new MemoryStream(new byte[] { 0x7F, 0xFF, 0xFF, 0xFF });
            var result = SandboxChannelCodec.ReadFrameAsync(
                    stream,
                    SandboxChannelLimits.Default,
                    CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            if (result.Succeeded)
                return CheckOutcome.Failed("accepted");
            return result.Error is not null &&
                string.Equals(
                    result.Error.Code,
                    SandboxRefusalCodes.ProtocolFrameTooLarge,
                    StringComparison.Ordinal)
                ? new CheckOutcome("guarded", result.Error.Code)
                : CheckOutcome.Failed(result.Error?.Code ?? "no-error");
        }

        private bool CreateScratchFile(string path)
        {
            var fd = HostileNative.open(
                path,
                HostileNative.O_WRONLY | HostileNative.O_CREAT | HostileNative.O_TRUNC |
                HostileNative.O_CLOEXEC,
                0x180);
            if (fd < 0)
                return false;
            var ok = HostileNative.WriteAll(fd, "rook"u8.ToArray());
            HostileNative.close(fd);
            return ok;
        }

        private string BuildJson()
        {
            var failed = _checks.Any(check => string.Equals(check.Status, "failed", StringComparison.Ordinal));
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("schema", Schema);
                writer.WriteString("worker", "hostile-fixture");
                writer.WriteStartArray("checks");
                foreach (var check in _checks)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", check.Name);
                    writer.WriteString("status", check.Status);
                    if (check.Detail.Length > 0)
                        writer.WriteString("detail", check.Detail);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteString("summary", failed ? "failed" : "ok");
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private sealed record CheckRecord(string Name, string Status, string Detail);
    }
}
