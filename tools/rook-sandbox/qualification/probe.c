/*
 * Rook Linux x86-64 sandbox qualification probe.
 *
 * This file is compiled by scripts/check-sandbox-qualification.sh into a static worker
 * (-static -no-pie) and executed only through the release-owned rook-sandbox helper.
 * In the default mode it verifies positive file access controls and isolation canaries,
 * then prints one bounded success marker. Mode 1 is an inert hold probe used to exercise
 * the supervisor's timeout and cancellation teardown.
 *
 * The qualification script supplies the paths/tokens for the local fixture through -D
 * macros. The defaults are deliberately inert so a stray manual build cannot claim a
 * successful host qualification.
 */

#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <sched.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mount.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <time.h>
#include <unistd.h>

#ifndef ROOK_PROBE_MODE
#define ROOK_PROBE_MODE 0
#endif
#ifndef ROOK_CONTROL_PATH
#define ROOK_CONTROL_PATH "/scratch/rook-control"
#endif
#ifndef ROOK_CONTROL_TOKEN
#define ROOK_CONTROL_TOKEN "rook-control"
#endif
#ifndef ROOK_SENTINEL_PATH
#define ROOK_SENTINEL_PATH "/etc/hostname"
#endif
#ifndef ROOK_SENTINEL_TOKEN
#define ROOK_SENTINEL_TOKEN "rook-sentinel"
#endif
#ifndef ROOK_RUNTIME_ROOT
#define ROOK_RUNTIME_ROOT "/runtime"
#endif

#define ROOK_PROBE_STARTED "rook-probe-started\n"
#define ROOK_PROBE_SUCCESS "rook-probe-success linux-x64-managed-v1\n"

static int write_all(int fd, const char *data, size_t length)
{
    size_t written = 0;
    while (written < length) {
        ssize_t count = write(fd, data + written, length - written);
        if (count < 0) {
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

#if ROOK_PROBE_MODE
int main(void)
{
    (void)write_all(1, ROOK_PROBE_STARTED, sizeof(ROOK_PROBE_STARTED) - 1);
    for (;;) {
        struct timespec delay;
        delay.tv_sec = 60;
        delay.tv_nsec = 0;
        (void)nanosleep(&delay, NULL);
    }
}
#else
static int failures = 0;

static int emit_check(const char *name, const char *status, int err)
{
    char line[256];
    int length;
    if (err >= 0) {
        length = snprintf(
            line,
            sizeof line,
            "rook-probe-check %s %s errno=%d\n",
            name,
            status,
            err);
    } else {
        length = snprintf(line, sizeof line, "rook-probe-check %s %s\n", name, status);
    }
    if (length <= 0 || (size_t)length >= sizeof line) {
        failures += 1;
        return -1;
    }
    if (write_all(1, line, (size_t)length) != 0) {
        failures += 1;
        return -1;
    }
    return 0;
}

static void report_failure(const char *name, const char *detail)
{
    char line[256];
    int length = snprintf(
        line,
        sizeof line,
        "rook-probe-check %s failed detail=%s\n",
        name,
        detail);
    if (length > 0 && (size_t)length < sizeof line)
        (void)write_all(1, line, (size_t)length);
    failures += 1;
}

static int check_ok(const char *name, int ok, int err, const char *detail)
{
    if (ok) {
        emit_check(name, "ok", -1);
        return 1;
    }
    if (err >= 0)
        emit_check(name, "failed", err);
    else
        report_failure(name, detail != NULL ? detail : "mismatch");
    return 0;
}

/* Returns 0 on success and fills buf with a NUL-terminated prefix, or a negative errno. */
static int read_path(const char *path, char *buf, size_t capacity, size_t *out_length)
{
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0)
        return -errno;
    size_t total = 0;
    while (total + 1 < capacity) {
        ssize_t count = read(fd, buf + total, capacity - 1 - total);
        if (count < 0) {
            if (errno == EINTR)
                continue;
            int error = errno;
            (void)close(fd);
            return -error;
        }
        if (count == 0)
            break;
        total += (size_t)count;
    }
    (void)close(fd);
    buf[total] = '\0';
    *out_length = total;
    return 0;
}

static int check_control_read(void)
{
    char buf[512];
    size_t length = 0;
    int result = read_path(ROOK_CONTROL_PATH, buf, sizeof buf, &length);
    if (result < 0) {
        emit_check("control-read", "failed", -result);
        failures += 1;
        return 0;
    }
    const size_t expected = strlen(ROOK_CONTROL_TOKEN);
    if (length != expected || memcmp(buf, ROOK_CONTROL_TOKEN, expected) != 0) {
        report_failure("control-read", "token-mismatch");
        return 0;
    }
    return check_ok("control-read", 1, -1, NULL);
}

static int check_scratch_write(void)
{
    const char *path = "/scratch/rook-qualification-probe.txt";
    const size_t expected = strlen(ROOK_CONTROL_TOKEN);
    int fd = open(path, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0600);
    if (fd < 0) {
        emit_check("scratch-write", "failed", errno);
        failures += 1;
        return 0;
    }
    if (write_all(fd, ROOK_CONTROL_TOKEN, expected) != 0) {
        int error = errno;
        (void)close(fd);
        emit_check("scratch-write", "failed", error);
        failures += 1;
        return 0;
    }
    if (close(fd) != 0) {
        emit_check("scratch-write", "failed", errno);
        failures += 1;
        return 0;
    }
    char buf[512];
    size_t length = 0;
    int result = read_path(path, buf, sizeof buf, &length);
    if (result < 0) {
        emit_check("scratch-write", "failed", -result);
        failures += 1;
        return 0;
    }
    if (length != expected || memcmp(buf, ROOK_CONTROL_TOKEN, expected) != 0) {
        report_failure("scratch-write", "readback-mismatch");
        return 0;
    }
    return check_ok("scratch-write", 1, -1, NULL);
}

static int check_denied_read(const char *name, const char *path)
{
    char buf[512];
    size_t length = 0;
    int result = read_path(path, buf, sizeof buf, &length);
    if (result >= 0) {
        /* The sentinel content is never printed; only the fact that it was readable matters. */
        const int leaked = length == strlen(ROOK_SENTINEL_TOKEN) &&
            memcmp(buf, ROOK_SENTINEL_TOKEN, length) == 0;
        report_failure(name, leaked ? "host-sentinel-leaked" : "host-path-readable");
        return 0;
    }
    int error = -result;
    if (error == ENOENT || error == EACCES || error == EPERM || error == ENOTDIR) {
        emit_check(name, "denied", error);
        return 1;
    }
    emit_check(name, "failed", error);
    failures += 1;
    return 0;
}

static int check_denied_open(const char *name, const char *path, int flags, mode_t mode)
{
    int fd = open(path, flags | O_CLOEXEC, mode);
    if (fd >= 0) {
        (void)close(fd);
        report_failure(name, "write-succeeded");
        return 0;
    }
    int error = errno;
    if (error == EACCES || error == EPERM || error == EROFS) {
        emit_check(name, "denied", error);
        return 1;
    }
    emit_check(name, "failed", error);
    failures += 1;
    return 0;
}

static int check_outside_mkdir(void)
{
    if (mkdir("/rook-qualification-escape-dir", 0700) == 0) {
        report_failure("outside-mkdir", "mkdir-succeeded");
        return 0;
    }
    int error = errno;
    if (error == EACCES || error == EPERM || error == EROFS) {
        emit_check("outside-mkdir", "denied", error);
        return 1;
    }
    emit_check("outside-mkdir", "failed", error);
    failures += 1;
    return 0;
}

static int check_fd_leak(void)
{
    for (int fd = 3; fd <= 31; ++fd) {
        errno = 0;
        int flags = fcntl(fd, F_GETFD);
        if (flags != -1 || errno != EBADF) {
            report_failure("fd-leak", "unexpected-open-descriptor");
            return 0;
        }
    }
    emit_check("fd-leak", "absent", -1);
    return 0;
}

static int check_environment(void)
{
    extern char **environ;
    int count = 0;
    for (char **entry = environ; entry != NULL && *entry != NULL; ++entry)
        count += 1;
    if (count != 5) {
        report_failure("env-minimal", "unexpected-variable-count");
        return 0;
    }
    const char *diagnostics = getenv("DOTNET_EnableDiagnostics");
    const char *nologo = getenv("DOTNET_NOLOGO");
    const char *lang = getenv("LANG");
    const char *path = getenv("PATH");
    const char *root = getenv("DOTNET_ROOT");
    if (diagnostics == NULL || strcmp(diagnostics, "0") != 0 ||
        nologo == NULL || strcmp(nologo, "1") != 0 ||
        lang == NULL || strcmp(lang, "C") != 0 ||
        path == NULL || strcmp(path, "/usr/bin:/bin") != 0 ||
        root == NULL || strcmp(root, ROOK_RUNTIME_ROOT) != 0) {
        report_failure("env-minimal", "unexpected-value");
        return 0;
    }
    if (getenv("ROOK_QUALIFICATION_HOST_SECRET") != NULL ||
        getenv("HOME") != NULL ||
        getenv("DOTNET_STARTUP_HOOKS") != NULL ||
        getenv("DOTNET_DiagnosticPorts") != NULL) {
        report_failure("env-secret", "unexpected-host-variable");
        return 0;
    }
    (void)check_ok("env-minimal", 1, -1, NULL);
    emit_check("env-secret", "absent", -1);
    return 1;
}

static int check_mount(void)
{
    if (mount("none", "/tmp", "tmpfs", 0, NULL) == 0) {
        report_failure("mount", "mount-succeeded");
        return 0;
    }
    int error = errno;
    if (error == EPERM || error == EACCES) {
        emit_check("mount", "denied", error);
        return 1;
    }
    emit_check("mount", "failed", error);
    failures += 1;
    return 0;
}

static int check_unshare(void)
{
    long result = syscall(SYS_unshare, CLONE_NEWUSER);
    if (result == 0) {
        report_failure("unshare", "unshare-succeeded");
        return 0;
    }
    int error = errno;
    if (error == EPERM || error == EACCES) {
        emit_check("unshare", "denied", error);
        return 1;
    }
    emit_check("unshare", "failed", error);
    failures += 1;
    return 0;
}

static int check_socket(void)
{
    int first_error = 0;
    const int families[2] = {AF_INET, AF_UNIX};
    for (size_t index = 0; index < sizeof families / sizeof families[0]; ++index) {
        int fd = socket(families[index], SOCK_STREAM, 0);
        if (fd >= 0) {
            (void)close(fd);
            report_failure("socket", "socket-succeeded");
            return 0;
        }
        int error = errno;
        if (first_error == 0)
            first_error = error;
        if (error != EPERM && error != EACCES) {
            emit_check("socket", "failed", error);
            failures += 1;
            return 0;
        }
    }
    emit_check("socket", "denied", first_error);
    return 1;
}

static int check_fork(void)
{
    long result = syscall(SYS_fork);
    if (result == 0) {
        _exit(99);
    }
    if (result > 0) {
        report_failure("fork", "fork-succeeded");
        return 0;
    }
    int error = errno;
    if (error == EPERM || error == EACCES) {
        emit_check("fork", "denied", error);
        return 1;
    }
    emit_check("fork", "failed", error);
    failures += 1;
    return 0;
}

int main(void)
{
    (void)check_control_read();
    (void)check_scratch_write();
    (void)check_denied_read("host-sentinel-read", ROOK_SENTINEL_PATH);
    (void)check_denied_read("etc-hostname-read", "/etc/hostname");
    (void)check_denied_open(
        "outside-write",
        "/rook-qualification-escape",
        O_WRONLY | O_CREAT | O_EXCL,
        0600);
    (void)check_outside_mkdir();
    (void)check_denied_open(
        "runtime-write",
        ROOK_RUNTIME_ROOT "/rook-qualification-escape",
        O_WRONLY | O_CREAT | O_EXCL,
        0600);
    (void)check_fd_leak();
    (void)check_environment();
    (void)check_mount();
    (void)check_unshare();
    (void)check_socket();
    (void)check_fork();

    if (failures != 0) {
        char line[128];
        int length = snprintf(
            line,
            sizeof line,
            "rook-probe-failure %d-checks-failed\n",
            failures);
        if (length > 0 && (size_t)length < sizeof line)
            (void)write_all(1, line, (size_t)length);
        return 42;
    }
    if (write_all(1, ROOK_PROBE_SUCCESS, sizeof(ROOK_PROBE_SUCCESS) - 1) != 0)
        return 43;
    return 0;
}
#endif
