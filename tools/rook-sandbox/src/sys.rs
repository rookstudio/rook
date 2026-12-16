//! Minimal raw Linux x86-64 libc/syscall bindings. No third-party crates are used so the helper
//! can be built offline and audited as a small static dependency surface.

#![allow(dead_code)]

use std::ffi::c_void;

pub type CInt = i32;
pub type CLong = i64;
pub type CChar = i8;

pub const STDIN_FD: CInt = 0;
pub const STDERR_FD: CInt = 2;

pub const O_RDONLY: CInt = 0;
pub const O_WRONLY: CInt = 1;
pub const O_CLOEXEC: CInt = 0x80000;
pub const O_DIRECTORY: CInt = 0x10000;
pub const O_NOFOLLOW: CInt = 0x20000;
pub const O_PATH: CInt = 0x200000;
pub const AT_REMOVEDIR: CInt = 0x200;

pub const MS_RDONLY: u64 = 1;
pub const MS_NOSUID: u64 = 2;
pub const MS_NODEV: u64 = 4;
pub const MS_NOEXEC: u64 = 8;
pub const MS_REMOUNT: u64 = 32;
pub const MS_BIND: u64 = 4096;
pub const MS_REC: u64 = 0x4000;
pub const MS_PRIVATE: u64 = 0x40000;
pub const MNT_DETACH: CInt = 2;

pub const CLONE_NEWNS: CInt = 0x0002_0000;
pub const CLONE_NEWUTS: CInt = 0x0400_0000;
pub const CLONE_NEWIPC: CInt = 0x0800_0000;
pub const CLONE_NEWUSER: CInt = 0x1000_0000;
pub const CLONE_NEWPID: CInt = 0x2000_0000;
pub const CLONE_NEWNET: CInt = 0x4000_0000;

pub const PR_SET_PDEATHSIG: CInt = 1;
pub const PR_SET_DUMPABLE: CInt = 4;
pub const PR_GET_SECCOMP: CInt = 21;
pub const PR_SET_SECCOMP: CInt = 22;
pub const PR_SET_SECUREBITS: CInt = 28;
pub const PR_SET_NO_NEW_PRIVS: CInt = 38;
pub const SECCOMP_MODE_FILTER: u64 = 2;
pub const SECUREBITS_LOCKED_NOROOT_NO_SETUID_FIXUP: u64 = 0x0000_000f;

pub const RLIMIT_CORE: CInt = 4;
pub const RLIMIT_NPROC: CInt = 6;
pub const RLIMIT_NOFILE: CInt = 7;

pub const SIGKILL: CInt = 9;
pub const SIGINT: CInt = 2;
pub const SIGHUP: CInt = 1;
pub const SIGTERM: CInt = 15;

pub const EPERM: CInt = 1;
pub const ENOENT: CInt = 2;
pub const EINTR: CInt = 4;
pub const EBUSY: CInt = 16;
pub const EEXIST: CInt = 17;
pub const EINVAL: CInt = 22;
pub const ENOSYS: CInt = 38;

pub const SYS_PIVOT_ROOT: CLong = 155;
pub const SYS_CAPSET: CLong = 126;
pub const SYS_CAPGET: CLong = 125;
pub const SYS_CLOSE_RANGE: CLong = 436;
pub const SYS_LANDLOCK_CREATE_RULESET: CLong = 444;
pub const SYS_LANDLOCK_ADD_RULE: CLong = 445;
pub const SYS_LANDLOCK_RESTRICT_SELF: CLong = 446;
pub const SYS_USERFAULTFD: CLong = 323;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct RLimit {
    pub rlim_cur: u64,
    pub rlim_max: u64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct CapHeader {
    pub version: u32,
    pub pid: i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct CapData {
    pub effective: u32,
    pub permitted: u32,
    pub inheritable: u32,
}

extern "C" {
    pub fn unshare(flags: CInt) -> CInt;
    pub fn fork() -> CInt;
    pub fn getpid() -> CInt;
    pub fn geteuid() -> u32;
    pub fn getegid() -> u32;
    pub fn waitpid(pid: CInt, status: *mut CInt, options: CInt) -> CInt;
    pub fn kill(pid: CInt, sig: CInt) -> CInt;
    pub fn _exit(status: CInt);
    pub fn execve(
        path: *const CChar,
        argv: *const *const CChar,
        envp: *const *const CChar,
    ) -> CInt;
    pub fn open(path: *const CChar, flags: CInt, mode: u32) -> CInt;
    pub fn openat(dirfd: CInt, path: *const CChar, flags: CInt, mode: u32) -> CInt;
    pub fn mkdirat(dirfd: CInt, path: *const CChar, mode: u32) -> CInt;
    pub fn unlinkat(dirfd: CInt, path: *const CChar, flags: CInt) -> CInt;
    pub fn close(fd: CInt) -> CInt;
    pub fn read(fd: CInt, buf: *mut u8, count: usize) -> isize;
    pub fn write(fd: CInt, buf: *const u8, count: usize) -> isize;
    pub fn dup2(oldfd: CInt, newfd: CInt) -> CInt;
    pub fn chdir(path: *const CChar) -> CInt;
    pub fn mkdir(path: *const CChar, mode: u32) -> CInt;
    pub fn rmdir(path: *const CChar) -> CInt;
    pub fn mount(
        source: *const CChar,
        target: *const CChar,
        fstype: *const CChar,
        flags: u64,
        data: *const c_void,
    ) -> CInt;
    pub fn umount2(target: *const CChar, flags: CInt) -> CInt;
    pub fn prctl(option: CInt, arg2: u64, arg3: u64, arg4: u64, arg5: u64) -> CInt;
    pub fn setrlimit(resource: CInt, rlim: *const RLimit) -> CInt;
    pub fn getrlimit(resource: CInt, rlim: *mut RLimit) -> CInt;
    pub fn umask(mask: u32) -> u32;
    pub fn setresuid(ruid: u32, euid: u32, suid: u32) -> CInt;
    pub fn setresgid(rgid: u32, egid: u32, sgid: u32) -> CInt;
    pub fn setgroups(size: usize, list: *const u32) -> CInt;
    pub fn pipe(fds: *mut CInt) -> CInt;
    pub fn signal(signum: CInt, handler: usize) -> usize;
    pub fn __errno_location() -> *mut CInt;
    pub fn syscall(number: CLong, ...) -> CLong;
}

pub fn last_errno() -> CInt {
    unsafe { *__errno_location() }
}

pub fn exit_now(code: CInt) -> ! {
    unsafe {
        _exit(code);
    }
    loop {}
}

/// Calls a raw syscall with six zero-filled arguments. Raw syscall wrappers return `-errno` on
/// failure rather than setting libc errno.
pub unsafe fn sys6(
    number: CLong,
    arg1: i64,
    arg2: i64,
    arg3: i64,
    arg4: i64,
    arg5: i64,
    arg6: i64,
) -> i64 {
    syscall(number, arg1, arg2, arg3, arg4, arg5, arg6)
}

pub fn errno_of_raw(result: i64) -> CInt {
    if result < 0 {
        (-result) as CInt
    } else {
        0
    }
}

/// WIFEXITED status 0..255 -> exit code; signal termination -> 128 + signal.
pub fn wait_status_code(status: CInt) -> CInt {
    let signal = status & 0x7f;
    if signal == 0 {
        (status >> 8) & 0xff
    } else {
        128 + signal
    }
}
