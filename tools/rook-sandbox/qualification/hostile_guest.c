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
#include <sys/mount.h>
#include <sys/ptrace.h>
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
#define ROOK_HOSTILE_FLOOD_BYTES (4u * 1024u * 1024u)
#define ROOK_SCRATCH_LIMIT_GUESS (32u * 1024u * 1024u)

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
    check_proc_isolation();
    check_dangerous_syscalls();
    check_fd_leak();
    check_environment();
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

int main(void)
{
#if ROOK_SCENARIO == 1
    return run_flood();
#elif ROOK_SCENARIO == 2
    return run_hold();
#else
    return run_battery();
#endif
}
