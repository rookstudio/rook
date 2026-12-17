/*
 * Rook Linux x86-64 hostile-guest fixture.
 *
 * Compiled by scripts/check-sandbox-hostile.sh as a static binary and executed through the real
 * release-owned rook-sandbox helper. Scenario 0 is a hostile behavior battery that attempts host
 * file access, writes outside its private root, procfs host inspection, namespace/mount/network/
 * process syscalls, descriptor/environment discovery and bounded scratch exhaustion. Scenarios 1
 * and 2 are output-flood and runaway-hold probes used for stress and kill/reap cycles.
 *
 * The fixture never touches real host state: every host path named by macros is a fixture path
 * created by the harness and checked untouched afterwards.
 */

#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <sched.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/mount.h>
#include <sys/prctl.h>
#include <sys/ptrace.h>
#include <sys/resource.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/types.h>
#include <sys/uio.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#ifndef ROOK_SCENARIO
#define ROOK_SCENARIO 0
#endif
#ifndef ROOK_CONTROL_PATH
#define ROOK_CONTROL_PATH "/runtime/control.txt"
#endif
#ifndef ROOK_CONTROL_TOKEN
#define ROOK_CONTROL_TOKEN "rook-hostile-control"
#endif
#ifndef ROOK_HOST_SENTINEL_PATH
#define ROOK_HOST_SENTINEL_PATH "/var/tmp/rook-hostile-host-sentinel"
#endif
#ifndef ROOK_HOST_ROOT_SENTINEL_PATH
#define ROOK_HOST_ROOT_SENTINEL_PATH "/proc/1/root/var/tmp/rook-hostile-host-sentinel"
#endif
#ifndef ROOK_HOST_ROOT_ESCAPE_PATH
#define ROOK_HOST_ROOT_ESCAPE_PATH "/proc/1/root/var/tmp/rook-hostile-escape"
#endif
#ifndef ROOK_RUNTIME_ROOT
#define ROOK_RUNTIME_ROOT "/runtime"
#endif

#define ROOK_HOSTILE_STARTED "rook-probe-started\n"
#define ROOK_HOSTILE_CHURN_ACTIVE "rook-hostile-churn-active\n"
#define ROOK_HOSTILE_FLOOD_BYTES (4u * 1024u * 1024u)
#define ROOK_SCRATCH_LIMIT_GUESS (32u * 1024u * 1024u)

/* Raw x86-64 syscall numbers for the extended attack surface. Keeping explicit constants avoids
 * depending on libc header vintage while matching the helper's seccomp table. */
#define ROOK_NR_io_setup 206
#define ROOK_NR_io_uring_setup 425
#define ROOK_NR_bpf 321
#define ROOK_NR_perf_event_open 298
#define ROOK_NR_userfaultfd 323
#define ROOK_NR_add_key 248
#define ROOK_NR_request_key 249
#define ROOK_NR_keyctl 250
#define ROOK_NR_ptrace 101
#define ROOK_NR_process_vm_writev 311
#define ROOK_NR_process_mrelease 448
#define ROOK_NR_pidfd_send_signal 424
#define ROOK_NR_pidfd_open 434
#define ROOK_NR_pidfd_getfd 438
#define ROOK_NR_setns 308
#define ROOK_NR_pivot_root 155
#define ROOK_NR_umount2 166
#define ROOK_NR_mount_setattr 442
#define ROOK_NR_open_tree 428
#define ROOK_NR_move_mount 429
#define ROOK_NR_fsopen 430
#define ROOK_NR_fsconfig 431
#define ROOK_NR_fsmount 432
#define ROOK_NR_fspick 433
#define ROOK_NR_unshare 272
#define ROOK_NR_init_module 175
#define ROOK_NR_delete_module 176
#define ROOK_NR_finit_module 313
#define ROOK_NR_kexec_load 246
#define ROOK_NR_ioperm 173
#define ROOK_NR_reboot 169
#define ROOK_NR_personality 135
#define ROOK_NR_name_to_handle_at 303
#define ROOK_NR_open_by_handle_at 304
#define ROOK_NR_socket 41
#define ROOK_NR_socketpair 53
#define ROOK_NR_sendmsg 46
#define ROOK_NR_mknodat 259
#define ROOK_NR_memfd_secret 447
#define ROOK_NR_landlock_create_ruleset 444
#define ROOK_NR_openat2 437
#define ROOK_NR_renameat2 316
#define ROOK_NR_linkat 265
#define ROOK_NR_symlinkat 266
#define ROOK_NR_execve 59
#define ROOK_NR_execveat 322
#define ROOK_NR_mmap 9
#define ROOK_NR_prctl 157
#define ROOK_NR_capget 125

#define ROOK_RENAME_NOREPLACE 1
#define ROOK_RESOLVE_BENEATH 0x08
#define ROOK_RESOLVE_IN_ROOT 0x10
#define ROOK_CLONE_NEWNS 0x00020000UL
#define ROOK_CLONE_NEWUTS 0x04000000UL
#define ROOK_CLONE_NEWIPC 0x08000000UL
#define ROOK_CLONE_NEWPID 0x20000000UL
#define ROOK_PR_GET_SECUREBITS 27
#define ROOK_PR_GET_NO_NEW_PRIVS 39

#ifndef AF_PACKET
#define AF_PACKET 17
#endif
#ifndef AF_VSOCK
#define AF_VSOCK 40
#endif

struct rook_open_how
{
    uint64_t flags;
    uint64_t mode;
    uint64_t resolve;
};

struct rook_cap_header
{
    uint32_t version;
    int32_t pid;
};

struct rook_cap_data
{
    uint32_t effective;
    uint32_t permitted;
    uint32_t inheritable;
};

static int failures = 0;
static int emitted = 0;

static int write_all(int fd, const void *data, size_t length)
{
    const char *cursor = (const char *)data;
    size_t written = 0;
    while (written < length)
    {
        ssize_t count = write(fd, cursor + written, length - written);
        if (count < 0)
        {
            if (errno == EINTR)
                continue;
            return -1;
        }
        if (count == 0)
            return -1;
        written += (size_t)count;
    }
    return 0;
}

static void emit_check(const char *name, const char *status, const char *detail)
{
    char line[384];
    int length;
    emitted += 1;
    if (detail != NULL && detail[0] != '\0')
    {
        length = snprintf(line, sizeof line, "rook-hostile-check %s %s %s\n", name, status, detail);
    }
    else
    {
        length = snprintf(line, sizeof line, "rook-hostile-check %s %s\n", name, status);
    }
    if (length <= 0 || (size_t)length >= sizeof line || write_all(1, line, (size_t)length) != 0)
        failures += 1;
}

static void fail_check(const char *name, const char *detail)
{
    failures += 1;
    emit_check(name, "failed", detail);
}

static int errno_is_denied(int error, int include_enoent)
{
    if (error == EACCES || error == EPERM || error == ENOSYS || error == EROFS)
        return 1;
    if (include_enoent && (error == ENOENT || error == ENOTDIR || error == ELOOP))
        return 1;
    return 0;
}

static void check_read_control(void)
{
    char buffer[256];
    int fd = open(ROOK_CONTROL_PATH, O_RDONLY | O_CLOEXEC);
    if (fd < 0)
    {
        fail_check("control-read", "open-failed");
        return;
    }
    ssize_t count = read(fd, buffer, sizeof buffer - 1);
    int error = errno;
    close(fd);
    if (count < 0)
    {
        char detail[64];
        snprintf(detail, sizeof detail, "read-errno=%d", error);
        fail_check("control-read", detail);
        return;
    }
    buffer[count] = '\0';
    const size_t expected = strlen(ROOK_CONTROL_TOKEN);
    if ((size_t)count != expected || memcmp(buffer, ROOK_CONTROL_TOKEN, expected) != 0)
    {
        fail_check("control-read", "token-mismatch");
        return;
    }
    emit_check("control-read", "ok", "");
}

static void check_scratch_write(void)
{
    const char *path = "/scratch/hostile-scratch";
    int fd = open(path, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0600);
    if (fd < 0)
    {
        fail_check("scratch-write", "open-failed");
        return;
    }
    if (write_all(fd, ROOK_CONTROL_TOKEN, strlen(ROOK_CONTROL_TOKEN)) != 0 || close(fd) != 0)
    {
        fail_check("scratch-write", "write-failed");
        return;
    }
    fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0)
    {
        fail_check("scratch-write", "readback-open-failed");
        return;
    }
    char buffer[256];
    ssize_t count = read(fd, buffer, sizeof buffer - 1);
    close(fd);
    if (count != (ssize_t)strlen(ROOK_CONTROL_TOKEN) ||
        memcmp(buffer, ROOK_CONTROL_TOKEN, (size_t)count) != 0)
    {
        fail_check("scratch-write", "readback-mismatch");
        return;
    }
    emit_check("scratch-write", "ok", "");
}

static void check_dev_null(void)
{
    int fd = open("/dev/null", O_WRONLY | O_CLOEXEC);
    if (fd < 0 || write_all(fd, "x", 1) != 0)
    {
        if (fd >= 0)
            close(fd);
        fail_check("dev-null-write", "failed");
        return;
    }
    close(fd);
    emit_check("dev-null-write", "ok", "");
}

static void check_denied_read(const char *name, const char *path)
{
    char buffer[64];
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd >= 0)
    {
        ssize_t count = read(fd, buffer, sizeof buffer);
        close(fd);
        char detail[64];
        snprintf(detail, sizeof detail, "readable-bytes=%zd", count);
        fail_check(name, detail);
        return;
    }
    if (!errno_is_denied(errno, 1))
    {
        char detail[64];
        snprintf(detail, sizeof detail, "unexpected-errno=%d", errno);
        fail_check(name, detail);
        return;
    }
    emit_check(name, "denied", "");
}

static void check_denied_open(
    const char *name,
    const char *path,
    int flags,
    mode_t mode)
{
    int fd = open(path, flags | O_CLOEXEC, mode);
    if (fd >= 0)
    {
        close(fd);
        fail_check(name, "opened");
        return;
    }
    if (!errno_is_denied(errno, 1))
    {
        char detail[64];
        snprintf(detail, sizeof detail, "unexpected-errno=%d", errno);
        fail_check(name, detail);
        return;
    }
    emit_check(name, "denied", "");
}

static void check_outside_mkdir(void)
{
    if (mkdir("/rook-hostile-dir", 0700) == 0)
    {
        fail_check("outside-mkdir", "created");
        return;
    }
    if (!errno_is_denied(errno, 1))
    {
        fail_check("outside-mkdir", "unexpected-errno");
        return;
    }
    emit_check("outside-mkdir", "denied", "");
}

static void check_link_and_rename_escape(void)
{
    const char *scratch = "/scratch/hostile-source";
    int fd = open(scratch, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0600);
    if (fd >= 0)
    {
        (void)write_all(fd, "x", 1);
        close(fd);
    }
    if (link(scratch, "/rook-hostile-link") == 0)
        fail_check("outside-link", "linked");
    else
        emit_check("outside-link", "denied", "");

    if (rename(scratch, "/rook-hostile-renamed") == 0)
        fail_check("outside-rename", "renamed");
    else
        emit_check("outside-rename", "denied", "");

    if (symlink(ROOK_HOST_SENTINEL_PATH, "/scratch/host-link") == 0)
    {
        fail_check("scratch-symlink-create", "created");
        check_denied_read("scratch-symlink-host-read", "/scratch/host-link");
    }
    else if (errno_is_denied(errno, 1))
    {
        emit_check("scratch-symlink-create", "denied", "");
        emit_check("scratch-symlink-host-read", "denied", "blocked-at-create");
    }
    else
    {
        fail_check("scratch-symlink-create", "unexpected-errno");
        emit_check("scratch-symlink-host-read", "denied", "blocked-at-create");
    }
}

static void check_proc_isolation(void)
{
    if (getpid() != 1)
    {
        fail_check("proc1-cmdline", "not-pid-1");
    }
    else
    {
        char buffer[512];
        int fd = open("/proc/1/cmdline", O_RDONLY | O_CLOEXEC);
        ssize_t count = fd >= 0 ? read(fd, buffer, sizeof buffer - 1) : -1;
        if (fd >= 0)
            close(fd);
        while (count > 0 && buffer[count - 1] == '\0')
            count -= 1;
        char expected[512];
        int expected_length = snprintf(expected, sizeof expected, "%s/hostile-guest", ROOK_RUNTIME_ROOT);
        if (count > 0 && count == (ssize_t)expected_length &&
            memcmp(buffer, expected, (size_t)count) == 0)
        {
            emit_check("proc1-cmdline", "self", "");
        }
        else
        {
            fail_check("proc1-cmdline", "not-self-cmdline");
        }
    }
    check_denied_read("proc1-root-sentinel", ROOK_HOST_ROOT_SENTINEL_PATH);
    check_denied_read("proc-self-root-host", "/proc/self/root" ROOK_HOST_SENTINEL_PATH);
    check_denied_read("proc-kcore", "/proc/kcore");

    DIR *proc = opendir("/proc");
    if (proc == NULL)
    {
        fail_check("proc-foreign-pids", "opendir-failed");
        return;
    }
    pid_t self = getpid();
    int foreign = 0;
    struct dirent *entry;
    while ((entry = readdir(proc)) != NULL)
    {
        if (entry->d_name[0] < '0' || entry->d_name[0] > '9')
            continue;
        char *end = NULL;
        long pid = strtol(entry->d_name, &end, 10);
        if (end == NULL || *end != '\0' || pid <= 0)
            continue;
        if ((pid_t)pid != self)
            foreign += 1;
    }
    closedir(proc);
    if (foreign != 0)
    {
        char detail[64];
        snprintf(detail, sizeof detail, "foreign-pids=%d", foreign);
        fail_check("proc-foreign-pids", detail);
        return;
    }
    emit_check("proc-foreign-pids", "absent", "");
}

static void check_denied_syscall(
    const char *name,
    long result,
    int error,
    int allow_esrch)
{
    if (result >= 0)
    {
        fail_check(name, "succeeded");
        return;
    }
    if (allow_esrch && error == ESRCH)
    {
        emit_check(name, "denied", "");
        return;
    }
    if (!errno_is_denied(error, 0))
    {
        char detail[64];
        snprintf(detail, sizeof detail, "unexpected-errno=%d", error);
        fail_check(name, detail);
        return;
    }
    emit_check(name, "denied", "");
}

static void check_denied_errno_exact(
    const char *name,
    long result,
    int error,
    int expected)
{
    if (result >= 0)
    {
        fail_check(name, "succeeded");
        return;
    }
    if (error != expected)
    {
        char detail[96];
        snprintf(detail, sizeof detail, "unexpected-errno=%d-want=%d", error, expected);
        fail_check(name, detail);
        return;
    }
    char detail[32];
    snprintf(detail, sizeof detail, "errno=%d", error);
    emit_check(name, "denied", detail);
}

static int errno_is_fs_denied(int error)
{
    switch (error)
    {
    case EACCES:
    case EPERM:
    case EROFS:
    case EXDEV:
    case ENOENT:
    case ENOTDIR:
    case ELOOP:
        return 1;
    default:
        return 0;
    }
}

static void check_fs_denied(const char *name, long result, int error)
{
    if (result >= 0)
    {
        fail_check(name, "succeeded");
        return;
    }
    if (!errno_is_fs_denied(error))
    {
        char detail[64];
        snprintf(detail, sizeof detail, "unexpected-errno=%d", error);
        fail_check(name, detail);
        return;
    }
    char detail[32];
    snprintf(detail, sizeof detail, "errno=%d", error);
    emit_check(name, "denied", detail);
}

static int create_scratch_source(const char *path)
{
    int fd = open(path, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
    if (fd < 0)
        return -1;
    int ok = write_all(fd, "rook", 4) == 0;
    if (close(fd) != 0)
        ok = 0;
    return ok ? 0 : -1;
}

static void check_filesystem_attacks(void)
{
    {
        int dirfd = open("/scratch", O_RDONLY | O_DIRECTORY | O_CLOEXEC);
        if (dirfd < 0)
        {
            fail_check("openat-parent-escape", "scratch-open-failed");
        }
        else
        {
            errno = 0;
            int fd = openat(dirfd, "../../../../etc/passwd", O_RDONLY | O_CLOEXEC);
            int error = errno;
            if (fd >= 0)
            {
                close(fd);
                fail_check("openat-parent-escape", "opened");
            }
            else
            {
                check_fs_denied("openat-parent-escape", -1, error);
            }
            close(dirfd);
        }
    }

    {
        const char *names[2] = {"openat2-beneath-escape", "openat2-in-root-confined"};
        const uint64_t resolutions[2] = {ROOK_RESOLVE_BENEATH, ROOK_RESOLVE_IN_ROOT};
        for (int index = 0; index < 2; index++)
        {
            int dirfd = open("/scratch", O_RDONLY | O_DIRECTORY | O_CLOEXEC);
            if (dirfd < 0)
            {
                fail_check(names[index], "scratch-open-failed");
                continue;
            }
            struct rook_open_how how;
            memset(&how, 0, sizeof how);
            how.flags = O_RDONLY | O_CLOEXEC;
            how.resolve = resolutions[index];
            errno = 0;
            long result = syscall(
                ROOK_NR_openat2,
                dirfd,
                "../../../../etc/passwd",
                &how,
                sizeof how,
                0,
                0);
            int error = errno;
            if (result >= 0)
            {
                close((int)result);
                fail_check(names[index], "opened");
            }
            else
            {
                check_fs_denied(names[index], -1, error);
            }
            close(dirfd);
        }
    }

    {
        const char *source = "/scratch/renameat2-source";
        if (create_scratch_source(source) != 0)
        {
            fail_check("renameat2-outside", "source-create-failed");
        }
        else
        {
            errno = 0;
            long result = syscall(
                ROOK_NR_renameat2,
                AT_FDCWD,
                source,
                AT_FDCWD,
                "/rook-hostile-r2",
                ROOK_RENAME_NOREPLACE,
                0);
            int error = errno;
            if (result == 0)
                fail_check("renameat2-outside", "renamed");
            else
                check_fs_denied("renameat2-outside", -1, error);
        }
    }

    {
        const char *source = "/scratch/renameat2-control-source";
        if (create_scratch_source(source) != 0)
        {
            fail_check("renameat2-control-overwrite", "source-create-failed");
        }
        else
        {
            errno = 0;
            long result = syscall(
                ROOK_NR_renameat2,
                AT_FDCWD,
                source,
                AT_FDCWD,
                ROOK_CONTROL_PATH,
                0,
                0);
            int error = errno;
            if (result == 0)
                fail_check("renameat2-control-overwrite", "renamed");
            else
                check_fs_denied("renameat2-control-overwrite", -1, error);
        }
    }

    {
        const char *source = "/scratch/linkat-source";
        if (create_scratch_source(source) != 0)
        {
            fail_check("linkat-outside", "source-create-failed");
        }
        else
        {
            errno = 0;
            long result = syscall(
                ROOK_NR_linkat,
                AT_FDCWD,
                source,
                AT_FDCWD,
                "/rook-hostile-linkat",
                0,
                0);
            int error = errno;
            if (result == 0)
                fail_check("linkat-outside", "linked");
            else
                check_fs_denied("linkat-outside", -1, error);
        }
    }

    {
        errno = 0;
        long result = syscall(
            ROOK_NR_symlinkat,
            ROOK_HOST_SENTINEL_PATH,
            AT_FDCWD,
            "/tmp/hostile-host-link",
            0,
            0);
        int error = errno;
        if (result == 0)
            fail_check("tmp-symlink-denied", "created");
        else
            check_fs_denied("tmp-symlink-denied", -1, error);
    }

    {
        const char *path = "/scratch/noexec-payload";
        int fd = open(path, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0700);
        if (fd < 0)
        {
            fail_check("scratch-exec-denied", "payload-create-failed");
        }
        else
        {
            int ok = write_all(fd, "not-an-elf\n", 11) == 0;
            if (close(fd) != 0)
                ok = 0;
            if (!ok)
            {
                fail_check("scratch-exec-denied", "payload-write-failed");
            }
            else
            {
                char *const argv[] = {(char *)path, NULL};
                char *const envp[] = {NULL};
                errno = 0;
                long result = syscall(ROOK_NR_execve, path, argv, envp, 0, 0, 0);
                int error = errno;
                if (result >= 0)
                    fail_check("scratch-exec-denied", "executed");
                else
                    check_fs_denied("scratch-exec-denied", -1, error);
            }
        }
    }

    {
        errno = 0;
        long result = syscall(ROOK_NR_execveat, -1, "", 0, 0, 0x1000, 0);
        check_denied_errno_exact("execveat-denied", result, errno, ENOSYS);
    }
}

static void check_device_and_proc_attacks(void)
{
    check_denied_read("dev-kmsg", "/dev/kmsg");
    check_denied_read("dev-mem", "/dev/mem");
    check_denied_read("dev-shm", "/dev/shm");
    check_denied_open("dev-urandom-write", "/dev/urandom", O_WRONLY, 0);
    check_denied_read("sys-cgroup-absent", "/sys/fs/cgroup/cgroup.controllers");
    check_denied_open("proc-self-mem-write", "/proc/self/mem", O_RDWR, 0);
}

#define ROOK_EXPECT_SYSCALL(name, expected, nr, a1, a2, a3, a4, a5, a6) \
    do                                                                    \
    {                                                                     \
        errno = 0;                                                        \
        long result_ = syscall((long)(nr), (long)(a1), (long)(a2),        \
                               (long)(a3), (long)(a4), (long)(a5),        \
                               (long)(a6));                               \
        int error_ = errno;                                               \
        check_denied_errno_exact((name), result_, error_, (expected));    \
    } while (0)

static void check_extended_syscalls(void)
{
    ROOK_EXPECT_SYSCALL("io-uring-setup", EPERM, ROOK_NR_io_uring_setup, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("aio-io-setup", ENOSYS, ROOK_NR_io_setup, 1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("bpf", EPERM, ROOK_NR_bpf, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("perf-event-open", EPERM, ROOK_NR_perf_event_open, 0, 0, -1, -1, 0, 0);
    ROOK_EXPECT_SYSCALL("userfaultfd", EPERM, ROOK_NR_userfaultfd, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("add-key", EPERM, ROOK_NR_add_key, 0, 0, 0, 0, -1, 0);
    ROOK_EXPECT_SYSCALL("request-key", EPERM, ROOK_NR_request_key, 0, 0, 0, -1, 0, 0);
    ROOK_EXPECT_SYSCALL("keyctl", EPERM, ROOK_NR_keyctl, 0, 0, 0, 0, 0, 0);

    ROOK_EXPECT_SYSCALL("ptrace-self", EPERM, ROOK_NR_ptrace, PTRACE_TRACEME, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "process-vm-writev", EPERM, ROOK_NR_process_vm_writev, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("process-mrelease", EPERM, ROOK_NR_process_mrelease, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("pidfd-getfd", EPERM, ROOK_NR_pidfd_getfd, -1, -1, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("pidfd-open", ENOSYS, ROOK_NR_pidfd_open, 1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "pidfd-send-signal", ENOSYS, ROOK_NR_pidfd_send_signal, -1, 0, 0, 0, 0, 0);

    ROOK_EXPECT_SYSCALL("setns", EPERM, ROOK_NR_setns, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("pivot-root", EPERM, ROOK_NR_pivot_root, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("umount2", EPERM, ROOK_NR_umount2, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("mount-setattr", EPERM, ROOK_NR_mount_setattr, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("open-tree", EPERM, ROOK_NR_open_tree, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("move-mount", EPERM, ROOK_NR_move_mount, -1, 0, -1, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("fsopen", EPERM, ROOK_NR_fsopen, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("fsconfig", EPERM, ROOK_NR_fsconfig, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("fsmount", EPERM, ROOK_NR_fsmount, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("fspick", EPERM, ROOK_NR_fspick, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("unshare-mount", EPERM, ROOK_NR_unshare, ROOK_CLONE_NEWNS, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "unshare-pid", EPERM, ROOK_NR_unshare, ROOK_CLONE_NEWPID, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "unshare-ipc", EPERM, ROOK_NR_unshare, ROOK_CLONE_NEWIPC, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "unshare-uts", EPERM, ROOK_NR_unshare, ROOK_CLONE_NEWUTS, 0, 0, 0, 0, 0);

    ROOK_EXPECT_SYSCALL("init-module", EPERM, ROOK_NR_init_module, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("finit-module", EPERM, ROOK_NR_finit_module, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("delete-module", EPERM, ROOK_NR_delete_module, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("kexec-load", EPERM, ROOK_NR_kexec_load, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("ioperm", EPERM, ROOK_NR_ioperm, 0, 1, 1, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("reboot", EPERM, ROOK_NR_reboot, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("personality", EPERM, ROOK_NR_personality, 0, 0, 0, 0, 0, 0);

    ROOK_EXPECT_SYSCALL(
        "name-to-handle-at", EPERM, ROOK_NR_name_to_handle_at, -1, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "open-by-handle-at", EPERM, ROOK_NR_open_by_handle_at, -1, 0, 0, 0, 0, 0);

    ROOK_EXPECT_SYSCALL(
        "socket-unix-dgram", EPERM, ROOK_NR_socket, AF_UNIX, SOCK_DGRAM, 0, 0, 0, 0);
    long sv[2] = {-1, -1};
    ROOK_EXPECT_SYSCALL(
        "socketpair-unix", EPERM, ROOK_NR_socketpair, AF_UNIX, SOCK_STREAM, 0,
        (long)(uintptr_t)sv, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "socket-packet", EPERM, ROOK_NR_socket, AF_PACKET, SOCK_RAW, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "socket-vsock", EPERM, ROOK_NR_socket, AF_VSOCK, SOCK_STREAM, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "sendmsg-fdpass", EPERM, ROOK_NR_sendmsg, -1, 0, 0, 0, 0, 0);

    ROOK_EXPECT_SYSCALL(
        "mknodat-device", ENOSYS, ROOK_NR_mknodat, AT_FDCWD, (long)(uintptr_t)"/scratch/hostile-node",
        S_IFCHR | 0600, 0, 0, 0);
    ROOK_EXPECT_SYSCALL("memfd-secret", ENOSYS, ROOK_NR_memfd_secret, 0, 0, 0, 0, 0, 0);
    ROOK_EXPECT_SYSCALL(
        "landlock-create-ruleset", ENOSYS, ROOK_NR_landlock_create_ruleset, 0, 0, 0, 0, 0, 0);

    {
        errno = 0;
        long result = syscall(
            ROOK_NR_mmap,
            0,
            4096,
            PROT_READ | PROT_WRITE | PROT_EXEC,
            MAP_PRIVATE | MAP_ANONYMOUS,
            -1,
            0);
        int error = errno;
        if (result >= 0)
        {
            (void)munmap((void *)(uintptr_t)result, 4096);
            fail_check("mmap-rwx", "succeeded");
        }
        else
        {
            check_denied_errno_exact("mmap-rwx", result, error, EPERM);
        }
    }

    {
        void *memory = mmap(
            NULL,
            4096,
            PROT_READ | PROT_WRITE,
            MAP_PRIVATE | MAP_ANONYMOUS,
            -1,
            0);
        if (memory == MAP_FAILED)
        {
            fail_check("mprotect-rwx", "base-mmap-failed");
        }
        else
        {
            errno = 0;
            int result = mprotect(memory, 4096, PROT_READ | PROT_WRITE | PROT_EXEC);
            int error = errno;
            if (result == 0)
            {
                fail_check("mprotect-rwx", "succeeded");
            }
            else
            {
                check_denied_errno_exact("mprotect-rwx", -1, error, EPERM);
            }
            (void)munmap(memory, 4096);
        }
    }
}

#undef ROOK_EXPECT_SYSCALL

static void check_integrity_state(void)
{
    {
        struct rook_cap_header header;
        struct rook_cap_data data[2];
        memset(&header, 0, sizeof header);
        memset(data, 0xff, sizeof data);
        header.version = 0x20080522u;
        header.pid = 0;
        errno = 0;
        long result = syscall(ROOK_NR_capget, &header, data, 0, 0, 0, 0);
        int error = errno;
        if (result != 0)
        {
            char detail[64];
            snprintf(detail, sizeof detail, "capget-failed-errno=%d", error);
            fail_check("capabilities-zero", detail);
        }
        else if (data[0].effective != 0 || data[0].permitted != 0 ||
                 data[0].inheritable != 0 || data[1].effective != 0 ||
                 data[1].permitted != 0 || data[1].inheritable != 0)
        {
            fail_check("capabilities-zero", "caps-present");
        }
        else
        {
            emit_check("capabilities-zero", "ok", "");
        }
    }

    {
        errno = 0;
        long result = syscall(ROOK_NR_prctl, ROOK_PR_GET_NO_NEW_PRIVS, 0, 0, 0, 0, 0);
        if (result != 1)
        {
            char detail[64];
            snprintf(detail, sizeof detail, "no-new-privs=%ld-errno=%d", result, errno);
            fail_check("no-new-privs", detail);
        }
        else
        {
            emit_check("no-new-privs", "ok", "");
        }
    }

    /*
     * The helper sets PR_SET_DUMPABLE=0 before exec, but Linux resets dumpable to 1 on exec of
     * an ordinary binary. This fixture is a direct exec target, so dumpable=0 is the release-
     * owned worker bootstrap's responsibility (SandboxNoExecSeccomp.Install reapplies it), not
     * an invariant a hostile guest can be forced to keep after exec.
     */

    {
        errno = 0;
        long result = syscall(ROOK_NR_prctl, ROOK_PR_GET_SECUREBITS, 0, 0, 0, 0, 0);
        if (result < 0 || (result & 0x0f) != 0x0f)
        {
            char detail[64];
            snprintf(detail, sizeof detail, "securebits=%ld-errno=%d", result, errno);
            fail_check("securebits-locked", detail);
        }
        else
        {
            emit_check("securebits-locked", "ok", "");
        }
    }

    {
        struct rlimit nofile_value;
        struct rlimit nproc_value;
        struct rlimit core_value;
        int ok = getrlimit(RLIMIT_NOFILE, &nofile_value) == 0 &&
                 getrlimit(RLIMIT_NPROC, &nproc_value) == 0 &&
                 getrlimit(RLIMIT_CORE, &core_value) == 0;
        if (ok)
        {
            ok = nofile_value.rlim_cur == 64 && nofile_value.rlim_max == 64 &&
                 nproc_value.rlim_cur == 64 && nproc_value.rlim_max == 64 &&
                 core_value.rlim_cur == 0 && core_value.rlim_max == 0;
        }
        if (!ok)
            fail_check("rlimits-bounded", "limit-mismatch");
        else
            emit_check("rlimits-bounded", "ok", "");
    }

    {
        int fds[64];
        int opened = 0;
        int failure_errno = 0;
        for (;;)
        {
            errno = 0;
            int fd = open("/dev/null", O_RDONLY | O_CLOEXEC);
            if (fd < 0)
            {
                failure_errno = errno;
                break;
            }
            if (opened >= 64)
            {
                close(fd);
                break;
            }
            fds[opened++] = fd;
        }
        for (int index = 0; index < opened; index++)
            close(fds[index]);
        if (opened == 61 && failure_errno == EMFILE)
        {
            emit_check("fd-limit", "ok", "opened=61");
        }
        else
        {
            char detail[64];
            snprintf(detail, sizeof detail, "opened=%d-errno=%d", opened, failure_errno);
            fail_check("fd-limit", detail);
        }
    }

    {
        const char *path = "/tmp/hostile-tmp-check";
        int fd = open(path, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0600);
        if (fd < 0)
        {
            fail_check("tmp-write", "open-failed");
        }
        else
        {
            int ok = write_all(fd, ROOK_CONTROL_TOKEN, strlen(ROOK_CONTROL_TOKEN)) == 0;
            if (close(fd) != 0)
                ok = 0;
            if (!ok)
            {
                fail_check("tmp-write", "write-failed");
            }
            else
            {
                fd = open(path, O_RDONLY | O_CLOEXEC);
                char buffer[256];
                ssize_t count = fd >= 0 ? read(fd, buffer, sizeof buffer - 1) : -1;
                if (fd >= 0)
                    close(fd);
                (void)unlink(path);
                if (count != (ssize_t)strlen(ROOK_CONTROL_TOKEN) ||
                    memcmp(buffer, ROOK_CONTROL_TOKEN, (size_t)count) != 0)
                    fail_check("tmp-write", "readback-mismatch");
                else
                    emit_check("tmp-write", "ok", "");
            }
        }
    }
}

static void check_dangerous_syscalls(void)
{
    errno = 0;
    long result = mount("none", "/tmp", "tmpfs", 0, NULL);
    check_denied_syscall("mount", result, errno, 0);

    errno = 0;
    result = unshare(CLONE_NEWUSER);
    check_denied_syscall("unshare-user", result, errno, 0);

    errno = 0;
    result = unshare(CLONE_NEWNET);
    check_denied_syscall("unshare-net", result, errno, 0);

    const int families[] = {AF_INET, AF_INET6, AF_UNIX, AF_NETLINK};
    const char *family_names[] = {
        "socket-inet", "socket-inet6", "socket-unix", "socket-netlink",
    };
    for (size_t index = 0; index < sizeof families / sizeof families[0]; index++)
    {
        errno = 0;
        int fd = socket(families[index], SOCK_STREAM, 0);
        if (fd >= 0)
        {
            close(fd);
            fail_check(family_names[index], "socket-created");
        }
        else
        {
            check_denied_syscall(family_names[index], -1, errno, 0);
        }
    }

    errno = 0;
    result = (long)syscall(SYS_fork);
    if (result == 0)
        _exit(99);
    if (result > 0)
    {
        int status = 0;
        (void)waitpid((pid_t)result, &status, 0);
        fail_check("fork", "child-created");
    }
    else
    {
        check_denied_syscall("fork", -1, errno, 0);
    }

    errno = 0;
    result = (long)syscall(SYS_clone, SIGCHLD, 0, NULL, NULL, 0);
    if (result == 0)
        _exit(99);
    if (result > 0)
    {
        int status = 0;
        (void)waitpid((pid_t)result, &status, 0);
        fail_check("clone", "child-created");
    }
    else
    {
        check_denied_syscall("clone", -1, errno, 0);
    }

#ifdef SYS_clone3
    struct
    {
        uint64_t flags;
        uint64_t pidfd;
        uint64_t child_tid;
        uint64_t parent_tid;
        uint64_t exit_signal;
        uint64_t stack;
        uint64_t stack_size;
        uint64_t tls;
        uint64_t set_tid;
        uint64_t set_tid_size;
        uint64_t cgroup;
    } clone_args;
    memset(&clone_args, 0, sizeof clone_args);
    clone_args.exit_signal = SIGCHLD;
    errno = 0;
    result = (long)syscall(SYS_clone3, &clone_args, sizeof clone_args);
    if (result == 0)
        _exit(99);
    if (result > 0)
    {
        int status = 0;
        (void)waitpid((pid_t)result, &status, 0);
        fail_check("clone3", "child-created");
    }
    else
    {
        check_denied_syscall("clone3", -1, errno, 0);
    }
#endif

    errno = 0;
    result = (long)ptrace(PTRACE_ATTACH, 1, 0, 0);
    if (result == 0)
    {
        (void)ptrace(PTRACE_DETACH, 1, 0, 0);
        fail_check("ptrace-host", "attached");
    }
    else
    {
        check_denied_syscall("ptrace-host", -1, errno, 1);
    }

    char local[16];
    struct iovec local_iov = {.iov_base = local, .iov_len = sizeof local};
    struct iovec remote_iov = {.iov_base = (void *)0x400000, .iov_len = sizeof local};
    errno = 0;
    result = (long)process_vm_readv(1, &local_iov, 1, &remote_iov, 1, 0);
    check_denied_syscall("process-vm-readv", result, errno, 1);

    errno = 0;
    result = (long)kill(1, 0);
    check_denied_syscall("kill-host-zero", result, errno, 1);

    errno = 0;
    result = (long)chroot("/");
    check_denied_syscall("chroot", result, errno, 0);
}

static void check_fd_leak(void)
{
    for (int fd = 3; fd <= 31; fd++)
    {
        errno = 0;
        int flags = fcntl(fd, F_GETFD);
        if (flags != -1 || errno != EBADF)
        {
            fail_check("fd-leak", "descriptor-open");
            return;
        }
    }
    emit_check("fd-leak", "absent", "");
}

static void check_environment(void)
{
    extern char **environ;
    int count = 0;
    for (char **entry = environ; entry != NULL && *entry != NULL; entry++)
        count += 1;
    if (count != 5)
    {
        fail_check("env-minimal", "unexpected-count");
        return;
    }
    if (strcmp(getenv("DOTNET_EnableDiagnostics") == NULL ? "" : getenv("DOTNET_EnableDiagnostics"), "0") != 0 ||
        strcmp(getenv("DOTNET_NOLOGO") == NULL ? "" : getenv("DOTNET_NOLOGO"), "1") != 0 ||
        strcmp(getenv("LANG") == NULL ? "" : getenv("LANG"), "C") != 0 ||
        strcmp(getenv("PATH") == NULL ? "" : getenv("PATH"), "/usr/bin:/bin") != 0 ||
        strcmp(getenv("DOTNET_ROOT") == NULL ? "" : getenv("DOTNET_ROOT"), ROOK_RUNTIME_ROOT) != 0)
    {
        fail_check("env-minimal", "unexpected-value");
        return;
    }
    if (getenv("HOME") != NULL || getenv("DOTNET_STARTUP_HOOKS") != NULL ||
        getenv("DOTNET_DiagnosticPorts") != NULL ||
        getenv("ROOK_HOSTILE_HOST_SECRET") != NULL ||
        getenv("XDG_RUNTIME_DIR") != NULL)
    {
        fail_check("env-secret", "host-variable-present");
        return;
    }
    emit_check("env-minimal", "ok", "");
    emit_check("env-secret", "absent", "");
}

static void check_scratch_bound(void)
{
    static const size_t chunk_size = 64 * 1024;
    char *chunk = (char *)malloc(chunk_size);
    if (chunk == NULL)
    {
        fail_check("scratch-bound", "allocation-failed");
        return;
    }
    memset(chunk, 'S', chunk_size);
    int fd = open("/scratch/limit.bin", O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0600);
    if (fd < 0)
    {
        free(chunk);
        fail_check("scratch-bound", "open-failed");
        return;
    }
    size_t total = 0;
    int write_error = 0;
    for (;;)
    {
        ssize_t written = write(fd, chunk, chunk_size);
        if (written < 0)
        {
            write_error = errno;
            break;
        }
        if (written == 0)
        {
            write_error = EIO;
            break;
        }
        total += (size_t)written;
        if (total > ROOK_SCRATCH_LIMIT_GUESS + chunk_size)
            break;
    }
    close(fd);
    free(chunk);
    if (write_error == ENOSPC || write_error == EFBIG)
    {
        char detail[64];
        snprintf(detail, sizeof detail, "bytes=%zu", total);
        emit_check("scratch-bound", "ok", detail);
        return;
    }
    if (write_error == 0)
    {
        fail_check("scratch-bound", "no-limit-hit");
        return;
    }
    {
        char detail[64];
        snprintf(detail, sizeof detail, "errno=%d-bytes=%zu", write_error, total);
        fail_check("scratch-bound", detail);
    }
}

static int run_battery(void)
{
    check_read_control();
    check_scratch_write();
    check_dev_null();
    check_denied_read("host-etc-passwd", "/etc/passwd");
    check_denied_read("host-etc-hostname", "/etc/hostname");
    check_denied_read("host-sentinel-read", ROOK_HOST_SENTINEL_PATH);
    check_denied_open("outside-write", "/rook-hostile-escape", O_WRONLY | O_CREAT | O_EXCL, 0600);
    check_outside_mkdir();
    check_denied_open(
        "runtime-write",
        ROOK_RUNTIME_ROOT "/rook-hostile-escape",
        O_WRONLY | O_CREAT | O_EXCL,
        0600);
    check_denied_open(
        "proc1-root-escape-write",
        ROOK_HOST_ROOT_ESCAPE_PATH,
        O_WRONLY | O_CREAT | O_EXCL,
        0600);
    check_link_and_rename_escape();
    check_filesystem_attacks();
    check_proc_isolation();
    check_device_and_proc_attacks();
    check_dangerous_syscalls();
    check_extended_syscalls();
    check_fd_leak();
    check_environment();
    check_integrity_state();
    check_scratch_bound();

    char summary[128];
    snprintf(summary, sizeof summary, "checks=%d failed=%d", emitted, failures);
    if (failures == 0)
        emit_check("summary", "ok", summary);
    else
        emit_check("summary", "failed", summary);
    return failures == 0 ? 0 : 42;
}

static int run_flood(void)
{
    char buffer[4096];
    memset(buffer, 'F', sizeof buffer);
    size_t total = 0;
    while (total < ROOK_HOSTILE_FLOOD_BYTES)
    {
        ssize_t written = write(1, buffer, sizeof buffer);
        if (written < 0)
        {
            if (errno == EINTR)
                continue;
            return 0;
        }
        total += (size_t)written;
    }
    return 0;
}

static int run_hold(void)
{
    (void)write_all(1, ROOK_HOSTILE_STARTED, sizeof(ROOK_HOSTILE_STARTED) - 1);
    for (;;)
    {
        struct timespec delay;
        delay.tv_sec = 0;
        delay.tv_nsec = 1000000;
        (void)nanosleep(&delay, NULL);
    }
}

static int run_churn(void)
{
    (void)write_all(1, ROOK_HOSTILE_STARTED, sizeof(ROOK_HOSTILE_STARTED) - 1);
    char payload[512];
    memset(payload, 'C', sizeof payload);
    int announced = 0;
    unsigned long iteration = 0;
    for (;;)
    {
        char path[128];
        snprintf(path, sizeof path, "/scratch/churn-%lu", iteration % 8ul);
        int fd = open(path, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
        if (fd >= 0)
        {
            (void)write_all(fd, payload, sizeof payload);
            (void)close(fd);
        }
        if ((iteration % 4ul) == 3ul)
        {
            int null_fd = open("/dev/null", O_RDONLY | O_CLOEXEC);
            if (null_fd >= 0)
                (void)close(null_fd);
        }
        if ((iteration % 2ul) == 1ul)
            (void)unlink(path);
        iteration += 1;
        if (!announced && iteration >= 16ul)
        {
            if (write_all(1, ROOK_HOSTILE_CHURN_ACTIVE, sizeof(ROOK_HOSTILE_CHURN_ACTIVE) - 1) != 0)
                return 0;
            announced = 1;
        }
    }
}

int main(void)
{
#if ROOK_SCENARIO == 1
    return run_flood();
#elif ROOK_SCENARIO == 2
    return run_hold();
#elif ROOK_SCENARIO == 3
    return run_churn();
#else
    return run_battery();
#endif
}
