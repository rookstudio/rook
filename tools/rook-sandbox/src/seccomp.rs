//! Architecture-specific x86-64 seccomp BPF allowlist. Unknown syscalls return ENOSYS so libc can
//! fall back from newer calls such as clone3; dangerous kernel interfaces return EPERM; RWX
//! mmap/mprotect requests are refused so the runtime must use its W^X path. The filter is built
//! from stable constants with no libseccomp dependency.

use crate::protocol::Refusal;
use crate::sys;

pub const AUDIT_ARCH_X86_64: u32 = 0xC000_003E;

pub const SECCOMP_RET_KILL_PROCESS: u32 = 0x8000_0000;
pub const SECCOMP_RET_ERRNO: u32 = 0x0005_0000;
pub const SECCOMP_RET_ALLOW: u32 = 0x7FFF_0000;

const SECCOMP_DATA_NR_OFFSET: u32 = 0;
const SECCOMP_DATA_ARCH_OFFSET: u32 = 4;
const SECCOMP_DATA_ARG0_LOW_OFFSET: u32 = 16;
const SECCOMP_DATA_ARG2_LOW_OFFSET: u32 = 32;

const BPF_LD: u16 = 0x00;
const BPF_W: u16 = 0x00;
const BPF_ABS: u16 = 0x20;
const BPF_ALU: u16 = 0x04;
const BPF_AND: u16 = 0x50;
const BPF_JMP: u16 = 0x05;
const BPF_JEQ: u16 = 0x10;
const BPF_JSET: u16 = 0x40;
const BPF_K: u16 = 0x00;
const BPF_RET: u16 = 0x06;
const LD_W_ABS: u16 = BPF_LD | BPF_W | BPF_ABS;
const ALU_AND_K: u16 = BPF_ALU | BPF_AND | BPF_K;
const JMP_JEQ_K: u16 = BPF_JMP | BPF_JEQ | BPF_K;
const JMP_JSET_K: u16 = BPF_JMP | BPF_JSET | BPF_K;
const RET_K: u16 = BPF_RET | BPF_K;

const NR_CLONE: u32 = 56;
const NR_MMAP: u32 = 9;
const NR_MPROTECT: u32 = 10;
const NR_FORK: u32 = 57;
const NR_VFORK: u32 = 58;
const NR_SOCKETPAIR: u32 = 53;

const CLONE_THREAD: u32 = 0x0001_0000;
const CLONE_NAMESPACE_FLAGS: u32 = 0x0000_0080 // CLONE_NEWTIME
    | 0x0002_0000 // CLONE_NEWNS
    | 0x0200_0000 // CLONE_NEWCGROUP
    | 0x0400_0000 // CLONE_NEWUTS
    | 0x0800_0000 // CLONE_NEWIPC
    | 0x1000_0000 // CLONE_NEWUSER
    | 0x2000_0000 // CLONE_NEWPID
    | 0x4000_0000; // CLONE_NEWNET
const AF_UNIX: u32 = 1;
const PROT_READ: u32 = 0x1;
const PROT_WRITE: u32 = 0x2;
const PROT_EXEC: u32 = 0x4;

const MAX_FILTER_INSTRUCTIONS: usize = 4096;

/// Allowed syscalls. Process creation is limited to cloned threads by the clone selector below;
/// clone3 is deliberately absent so it returns ENOSYS and libc falls back to clone.
const ALLOWED_SYSCALLS: &[u32] = &[
    0,  // read
    1,  // write
    2,  // open
    3,  // close
    4,  // stat
    5,  // fstat
    6,  // lstat
    7,  // poll
    8,  // lseek
    11, // munmap
    12, // brk
    13, // rt_sigaction
    14, // rt_sigprocmask
    15, // rt_sigreturn
    16, // ioctl
    17, // pread64
    18, // pwrite64
    19, // readv
    20, // writev
    21, // access
    22, // pipe
    23, // select
    24, // sched_yield
    25, // mremap
    26, // msync
    27, // mincore
    28, // madvise
    32, // dup
    33, // dup2
    35, // nanosleep
    39, // getpid
    59, // execve (initial release-owned worker exec only; the worker installs a nested no-exec filter)
    60, // exit
    61, // wait4
    63, // uname
    72, // fcntl
    73, // flock
    74, // fsync
    75, // fdatasync
    76, // truncate
    77, // ftruncate
    78, // getdents
    79, // getcwd
    80, // chdir
    81, // fchdir
    82, // rename
    83, // mkdir
    84, // rmdir
    85, // creat
    86, // link
    87, // unlink
    88, // symlink
    89, // readlink
    90, // chmod
    91, // fchmod
    92, // chown
    93, // fchown
    94, // lchown
    95, // umask
    96, // gettimeofday
    97, // getrlimit
    98, // getrusage
    99, // sysinfo
    100, // times
    102, // getuid
    104, // getgid
    107, // geteuid
    108, // getegid
    110, // getppid
    111, // getpgrp
    115, // getgroups
    118, // getresuid
    120, // getresgid
    121, // getpgid
    125, // capget
    131, // sigaltstack
    140, // getpriority
    143, // sched_getparam
    145, // sched_getscheduler
    146, // sched_get_priority_max
    147, // sched_get_priority_min
    148, // sched_rr_get_interval
    157, // prctl
    158, // arch_prctl
    186, // gettid
    200, // tkill
    201, // time
    202, // futex
    203, // sched_setaffinity
    204, // sched_getaffinity
    217, // getdents64
    218, // set_tid_address
    219, // restart_syscall
    221, // fadvise64
    228, // clock_gettime
    229, // clock_getres
    230, // clock_nanosleep
    231, // exit_group
    232, // epoll_wait
    233, // epoll_ctl
    234, // tgkill
    247, // waitid
    257, // openat
    258, // mkdirat
    260, // fchownat
    262, // newfstatat
    263, // unlinkat
    264, // renameat
    265, // linkat
    266, // symlinkat
    267, // readlinkat
    268, // fchmodat
    269, // faccessat
    270, // pselect6
    271, // ppoll
    273, // set_robust_list
    274, // get_robust_list
    280, // utimensat
    281, // epoll_pwait
    282, // signalfd
    283, // timerfd_create
    284, // eventfd
    285, // fallocate
    286, // timerfd_settime
    287, // timerfd_gettime
    289, // signalfd4
    290, // eventfd2
    291, // epoll_create1
    292, // dup3
    293, // pipe2
    295, // preadv
    296, // pwritev
    297, // rt_tgsigqueueinfo
    302, // prlimit64
    309, // getcpu
    316, // renameat2
    317, // seccomp (nested filters can only tighten)
    318, // getrandom
    319, // memfd_create
    324, // membarrier
    326, // copy_file_range
    327, // preadv2
    328, // pwritev2
    332, // statx
    334, // rseq
    436, // close_range
    437, // openat2
    439, // faccessat2
    441, // epoll_pwait2
    449, // futex_waitv
    452, // fchmodat2
    454, // futex_wake
    455, // futex_wait
    456, // futex_requeue
];

/// Additional syscalls permitted for confined helper commands (scripts and JVM tools) beyond the
/// worker allowlist. Process creation/exec and local-only IPC are included; network, namespace
/// creation, privileged kernel interfaces and host-safe kill remain denied.
const COMMAND_ADDITIONAL_ALLOWED_SYSCALLS: &[u32] = &[
    40,  // sendfile
    57,  // fork
    58,  // vfork
    109, // setpgid
    112, // setsid
    127, // rt_sigpending
    128, // rt_sigtimedwait
    129, // rt_sigqueueinfo
    130, // rt_sigsuspend
    132, // utime
    137, // statfs
    138, // fstatfs
    144, // sched_setscheduler
    149, // mlock
    150, // munlock
    160, // setrlimit
    162, // sync
    187, // readahead
    222, // timer_create
    223, // timer_settime
    224, // timer_gettime
    225, // timer_getoverrun
    226, // timer_delete
    235, // utimes
    237, // mbind
    238, // set_mempolicy
    239, // get_mempolicy
    254, // inotify_add_watch
    255, // inotify_rm_watch
    275, // splice
    276, // tee
    277, // sync_file_range
    278, // vmsplice
    294, // inotify_init1
    306, // syncfs
    322, // execveat
    325, // mlock2
    434, // pidfd_open (pidfd_getfd stays denied)
];

/// Dangerous interfaces denied explicitly with EPERM. All other unlisted calls fall through to
/// the ENOSYS default, including clone3 so libc can use clone instead.
const DENIED_SYSCALLS: &[u32] = &[
    41,  // socket
    42,  // connect
    43,  // accept
    44,  // sendto
    45,  // recvfrom
    46,  // sendmsg
    47,  // recvmsg
    48,  // shutdown
    49,  // bind
    50,  // listen
    51,  // getsockname
    52,  // getpeername
    53,  // socketpair
    54,  // setsockopt
    55,  // getsockopt
    57,  // fork
    58,  // vfork
    62,  // kill (threads use tkill/tgkill)
    101, // ptrace
    103, // syslog
    135, // personality
    153, // vhangup
    155, // pivot_root
    159, // adjtimex
    161, // chroot
    163, // acct
    164, // settimeofday
    165, // mount
    166, // umount2
    167, // swapon
    168, // swapoff
    169, // reboot
    172, // iopl
    173, // ioperm
    175, // init_module
    176, // delete_module
    179, // quotactl
    227, // clock_settime
    246, // kexec_load
    248, // add_key
    249, // request_key
    250, // keyctl
    272, // unshare
    298, // perf_event_open
    303, // name_to_handle_at
    304, // open_by_handle_at
    308, // setns
    310, // process_vm_readv
    311, // process_vm_writev
    313, // finit_module
    320, // kexec_file_load
    321, // bpf
    323, // userfaultfd
    329, // pkey_mprotect
    425, // io_uring_setup
    426, // io_uring_enter
    427, // io_uring_register
    428, // open_tree
    429, // move_mount
    430, // fsopen
    431, // fsconfig
    432, // fsmount
    433, // fspick
    438, // pidfd_getfd
    442, // mount_setattr
    448, // process_mrelease
];

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct SockFilter {
    pub code: u16,
    pub jt: u8,
    pub jf: u8,
    pub k: u32,
}

#[repr(C)]
struct SockFprog {
    len: u16,
    filter: *const SockFilter,
}

fn stmt(code: u16, k: u32) -> SockFilter {
    SockFilter {
        code,
        jt: 0,
        jf: 0,
        k,
    }
}

fn jump(code: u16, k: u32, jt: u8, jf: u8) -> SockFilter {
    SockFilter { code, jt, jf, k }
}

fn ret_errno(errno: i32) -> u32 {
    SECCOMP_RET_ERRNO | (errno as u32 & 0x0000_ffff)
}

fn push_equal_ret(program: &mut Vec<SockFilter>, nr: u32, ret: u32) {
    program.push(jump(JMP_JEQ_K, nr, 0, 1));
    program.push(stmt(RET_K, ret));
}

fn push_wx_guard(program: &mut Vec<SockFilter>, nr: u32) {
    // if nr == target {
    //   prot = arg2 low; if (prot & (PROT_WRITE | PROT_EXEC)) == both -> EPERM else ALLOW
    // } else skip block
    program.push(jump(JMP_JEQ_K, nr, 0, 5));
    program.push(stmt(LD_W_ABS, SECCOMP_DATA_ARG2_LOW_OFFSET));
    program.push(stmt(ALU_AND_K, PROT_WRITE | PROT_EXEC));
    program.push(jump(JMP_JEQ_K, PROT_WRITE | PROT_EXEC, 0, 1));
    program.push(stmt(RET_K, ret_errno(sys::EPERM)));
    program.push(stmt(RET_K, SECCOMP_RET_ALLOW));
}

fn push_socketpair_guard(program: &mut Vec<SockFilter>) {
    // socketpair is allowed only for AF_UNIX (local) pairs; network families are refused.
    program.push(jump(JMP_JEQ_K, NR_SOCKETPAIR, 0, 4));
    program.push(stmt(LD_W_ABS, SECCOMP_DATA_ARG0_LOW_OFFSET));
    program.push(jump(JMP_JEQ_K, AF_UNIX, 0, 1));
    program.push(stmt(RET_K, SECCOMP_RET_ALLOW));
    program.push(stmt(RET_K, ret_errno(sys::EPERM)));
}

fn push_clone_command_guard(program: &mut Vec<SockFilter>) {
    // Confined commands may create threads and ordinary child processes, but never new namespaces.
    program.push(jump(JMP_JEQ_K, NR_CLONE, 0, 5));
    program.push(stmt(LD_W_ABS, SECCOMP_DATA_ARG0_LOW_OFFSET));
    program.push(stmt(ALU_AND_K, CLONE_NAMESPACE_FLAGS));
    program.push(jump(JMP_JEQ_K, 0, 0, 1));
    program.push(stmt(RET_K, SECCOMP_RET_ALLOW));
    program.push(stmt(RET_K, ret_errno(sys::EPERM)));
}

pub fn build_filter() -> Vec<SockFilter> {
    let mut program = Vec::with_capacity(512);
    // Verify the syscall ABI architecture; a foreign arch kills the process.
    program.push(stmt(LD_W_ABS, SECCOMP_DATA_ARCH_OFFSET));
    program.push(jump(JMP_JEQ_K, AUDIT_ARCH_X86_64, 1, 0));
    program.push(stmt(RET_K, SECCOMP_RET_KILL_PROCESS));
    // A = syscall number for the remaining checks.
    program.push(stmt(LD_W_ABS, SECCOMP_DATA_NR_OFFSET));

    // clone: only thread creation is allowed. Other clone flags (process/namespace creation) get
    // EPERM; clone3 is absent from the allowlist and returns ENOSYS.
    program.push(jump(JMP_JEQ_K, NR_CLONE, 0, 4));
    program.push(stmt(LD_W_ABS, SECCOMP_DATA_ARG0_LOW_OFFSET));
    program.push(jump(JMP_JSET_K, CLONE_THREAD, 0, 1));
    program.push(stmt(RET_K, SECCOMP_RET_ALLOW));
    program.push(stmt(RET_K, ret_errno(sys::EPERM)));

    push_wx_guard(&mut program, NR_MMAP);
    push_wx_guard(&mut program, NR_MPROTECT);

    for &nr in ALLOWED_SYSCALLS {
        if nr == NR_CLONE || nr == NR_MMAP || nr == NR_MPROTECT {
            continue;
        }
        push_equal_ret(&mut program, nr, SECCOMP_RET_ALLOW);
    }
    for &nr in DENIED_SYSCALLS {
        push_equal_ret(&mut program, nr, ret_errno(sys::EPERM));
    }
    // Default deny with ENOSYS so libc probes newer calls and falls back.
    program.push(stmt(RET_K, ret_errno(sys::ENOSYS)));
    program
}

/// Command-mode filter: confined helper scripts and Java processes may create processes, execute
/// programs and use local Unix socketpairs, but keep the worker's no-network, no-namespace, no-W^X,
/// no-host-kill and default-ENOSYS guarantees.
pub fn build_command_filter() -> Vec<SockFilter> {
    let mut program = Vec::with_capacity(640);
    program.push(stmt(LD_W_ABS, SECCOMP_DATA_ARCH_OFFSET));
    program.push(jump(JMP_JEQ_K, AUDIT_ARCH_X86_64, 1, 0));
    program.push(stmt(RET_K, SECCOMP_RET_KILL_PROCESS));
    program.push(stmt(LD_W_ABS, SECCOMP_DATA_NR_OFFSET));

    push_clone_command_guard(&mut program);
    push_socketpair_guard(&mut program);
    push_wx_guard(&mut program, NR_MMAP);
    push_wx_guard(&mut program, NR_MPROTECT);

    for &nr in ALLOWED_SYSCALLS {
        if nr == NR_CLONE || nr == NR_MMAP || nr == NR_MPROTECT {
            continue;
        }
        push_equal_ret(&mut program, nr, SECCOMP_RET_ALLOW);
    }
    for &nr in COMMAND_ADDITIONAL_ALLOWED_SYSCALLS {
        push_equal_ret(&mut program, nr, SECCOMP_RET_ALLOW);
    }
    for &nr in DENIED_SYSCALLS {
        if nr == NR_FORK || nr == NR_VFORK || nr == NR_SOCKETPAIR {
            continue;
        }
        push_equal_ret(&mut program, nr, ret_errno(sys::EPERM));
    }
    program.push(stmt(RET_K, ret_errno(sys::ENOSYS)));
    program
}

pub fn ensure_available() -> Result<(), Refusal> {
    let result = unsafe { sys::prctl(sys::PR_GET_SECCOMP, 0, 0, 0, 0) };
    if result < 0 {
        return Err(Refusal::unavailable(
            "seccomp_unavailable",
            format!("seccomp is unavailable (errno {})", sys::last_errno()),
        ));
    }
    Ok(())
}

pub fn install(program: &[SockFilter]) -> Result<(), Refusal> {
    if program.is_empty() || program.len() > MAX_FILTER_INSTRUCTIONS {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            "seccomp filter instruction count is out of range",
        ));
    }
    let fprog = SockFprog {
        len: program.len() as u16,
        filter: program.as_ptr(),
    };
    let result = unsafe {
        sys::prctl(
            sys::PR_SET_SECCOMP,
            sys::SECCOMP_MODE_FILTER,
            (&fprog as *const SockFprog) as usize as u64,
            0,
            0,
        )
    };
    if result != 0 {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!(
                "seccomp filter installation failed (errno {})",
                sys::last_errno()
            ),
        ));
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn run_filter(program: &[SockFilter], arch: u32, nr: u32, args: [u64; 6]) -> u32 {
        let mut a = 0u32;
        let mut pc = 0usize;
        for _ in 0..(program.len() + 2) {
            assert!(pc < program.len(), "filter jumped out of bounds");
            let ins = program[pc];
            match ins.code {
                LD_W_ABS => {
                    a = match ins.k {
                        SECCOMP_DATA_ARCH_OFFSET => arch,
                        SECCOMP_DATA_NR_OFFSET => nr,
                        SECCOMP_DATA_ARG0_LOW_OFFSET => args[0] as u32,
                        SECCOMP_DATA_ARG2_LOW_OFFSET => args[2] as u32,
                        other => panic!("unexpected load offset {other}"),
                    };
                    pc += 1;
                }
                ALU_AND_K => {
                    a &= ins.k;
                    pc += 1;
                }
                JMP_JEQ_K => {
                    let condition = a == ins.k;
                    pc += 1 + if condition { ins.jt as usize } else { ins.jf as usize };
                }
                JMP_JSET_K => {
                    let condition = (a & ins.k) != 0;
                    pc += 1 + if condition { ins.jt as usize } else { ins.jf as usize };
                }
                RET_K => return ins.k,
                other => panic!("unexpected instruction {other:#x}"),
            }
        }
        panic!("filter did not return");
    }

    fn eval(program: &[SockFilter], nr: u32, args: [u64; 6]) -> u32 {
        run_filter(program, AUDIT_ARCH_X86_64, nr, args)
    }

    #[test]
    fn wrong_architecture_kills_process() {
        let program = build_filter();
        assert_eq!(
            run_filter(&program, AUDIT_ARCH_X86_64 ^ 1, 0, [0; 6]),
            SECCOMP_RET_KILL_PROCESS
        );
    }

    #[test]
    fn common_runtime_syscalls_are_allowed() {
        let program = build_filter();
        for nr in [0u32, 1, 3, 12, 39, 60, 157, 158, 186, 202, 218, 228, 230, 231, 257, 262, 273, 318, 334, 436] {
            assert_eq!(eval(&program, nr, [0; 6]), SECCOMP_RET_ALLOW, "nr {nr}");
        }
        assert_eq!(eval(&program, NR_MMAP, [0, 4096, 3, 2, 0, 0]), SECCOMP_RET_ALLOW);
        assert_eq!(eval(&program, NR_MPROTECT, [0, 4096, 1, 0, 0, 0]), SECCOMP_RET_ALLOW);
    }

    #[test]
    fn clone_only_permits_threads() {
        let program = build_filter();
        assert_eq!(
            eval(&program, NR_CLONE, [CLONE_THREAD as u64 | 0x100, 0, 0, 0, 0, 0]),
            SECCOMP_RET_ALLOW
        );
        assert_eq!(
            eval(&program, NR_CLONE, [0x0000_0011, 0, 0, 0, 0, 0]),
            ret_errno(sys::EPERM)
        );
        assert_eq!(eval(&program, 57, [0; 6]), ret_errno(sys::EPERM)); // fork
        assert_eq!(eval(&program, 58, [0; 6]), ret_errno(sys::EPERM)); // vfork
        assert_eq!(eval(&program, 435, [0; 6]), ret_errno(sys::ENOSYS)); // clone3
    }

    #[test]
    fn rwx_mappings_are_refused() {
        let program = build_filter();
        assert_eq!(
            eval(&program, NR_MMAP, [0, 4096, (PROT_WRITE | PROT_EXEC) as u64, 0, 0, 0]),
            ret_errno(sys::EPERM)
        );
        assert_eq!(
            eval(&program, NR_MMAP, [0, 4096, (PROT_WRITE | PROT_READ) as u64, 0, 0, 0]),
            SECCOMP_RET_ALLOW
        );
        assert_eq!(
            eval(&program, NR_MPROTECT, [0, 4096, (PROT_WRITE | PROT_EXEC | 1) as u64, 0, 0, 0]),
            ret_errno(sys::EPERM)
        );
        assert_eq!(
            eval(&program, NR_MPROTECT, [0, 4096, PROT_EXEC as u64, 0, 0, 0]),
            SECCOMP_RET_ALLOW
        );
    }

    #[test]
    fn dangerous_and_unknown_syscalls_are_denied() {
        let program = build_filter();
        for nr in [101u32, 155, 161, 165, 166, 272, 298, 321, 323, 425, 442] {
            assert_eq!(eval(&program, nr, [0; 6]), ret_errno(sys::EPERM), "nr {nr}");
        }
        assert_eq!(eval(&program, 999, [0; 6]), ret_errno(sys::ENOSYS));
        assert_eq!(eval(&program, 435, [0; 6]), ret_errno(sys::ENOSYS));
        assert_eq!(eval(&program, 41, [0; 6]), ret_errno(sys::EPERM)); // socket
    }

    #[test]
    fn command_filter_allows_process_exec_but_denies_namespaces_network_and_wx() {
        let program = build_command_filter();
        for nr in [NR_FORK, NR_VFORK, 59u32, 322, 40, 137, 138, 254, 294, 202, 231] {
            assert_eq!(eval(&program, nr, [0; 6]), SECCOMP_RET_ALLOW, "nr {nr}");
        }
        assert_eq!(eval(&program, NR_CLONE, [0, 0, 0, 0, 0, 0]), SECCOMP_RET_ALLOW);
        assert_eq!(
            eval(&program, NR_CLONE, [CLONE_THREAD as u64 | 0x100, 0, 0, 0, 0, 0]),
            SECCOMP_RET_ALLOW
        );
        for flag in [0x80u64, 0x0002_0000, 0x0200_0000, 0x0400_0000, 0x0800_0000,
                     0x1000_0000, 0x2000_0000, 0x4000_0000] {
            assert_eq!(
                eval(&program, NR_CLONE, [flag, 0, 0, 0, 0, 0]),
                ret_errno(sys::EPERM),
                "clone flag {flag:#x}"
            );
        }
        for nr in [41u32, 42, 43, 44, 45, 46, 47, 48, 49, 50, 54, 55, 272, 165, 166, 308] {
            assert_eq!(eval(&program, nr, [0; 6]), ret_errno(sys::EPERM), "nr {nr}");
        }
        assert_eq!(eval(&program, 62, [0; 6]), ret_errno(sys::EPERM)); // kill
        assert_eq!(
            eval(&program, NR_SOCKETPAIR, [AF_UNIX as u64, 1, 0, 0, 0, 0]),
            SECCOMP_RET_ALLOW
        );
        assert_eq!(
            eval(&program, NR_SOCKETPAIR, [2u64, 1, 0, 0, 0, 0]),
            ret_errno(sys::EPERM)
        );
        assert_eq!(
            eval(&program, NR_MMAP, [0, 4096, (PROT_WRITE | PROT_EXEC) as u64, 0, 0, 0]),
            ret_errno(sys::EPERM)
        );
        assert_eq!(
            eval(&program, NR_MPROTECT, [0, 4096, (PROT_WRITE | PROT_EXEC) as u64, 0, 0, 0]),
            ret_errno(sys::EPERM)
        );
        assert_eq!(eval(&program, 999, [0; 6]), ret_errno(sys::ENOSYS));
        assert_eq!(eval(&program, 435, [0; 6]), ret_errno(sys::ENOSYS));
    }

    #[test]
    fn command_filter_is_bounded_and_has_no_duplicate_allow_rules() {
        let program = build_command_filter();
        assert!(program.len() <= MAX_FILTER_INSTRUCTIONS);
        for (index, nr) in COMMAND_ADDITIONAL_ALLOWED_SYSCALLS.iter().enumerate() {
            assert!(
                !ALLOWED_SYSCALLS.contains(nr),
                "duplicate additional allowed syscall {nr}"
            );
            assert!(
                !COMMAND_ADDITIONAL_ALLOWED_SYSCALLS[..index].contains(nr),
                "duplicate additional syscall {nr}"
            );
        }
        assert_eq!(program.last().expect("default rule").k, ret_errno(sys::ENOSYS));
    }

    #[test]
    fn filter_is_bounded_and_has_no_conflicting_rules() {
        let program = build_filter();
        assert!(program.len() <= MAX_FILTER_INSTRUCTIONS);
        assert!(!ALLOWED_SYSCALLS.contains(&NR_CLONE));
        assert!(!ALLOWED_SYSCALLS.contains(&NR_MMAP));
        assert!(!ALLOWED_SYSCALLS.contains(&NR_MPROTECT));
        for (index, nr) in ALLOWED_SYSCALLS.iter().enumerate() {
            assert!(
                !ALLOWED_SYSCALLS[..index].contains(nr),
                "duplicate allowed syscall {nr}"
            );
            assert!(!DENIED_SYSCALLS.contains(nr), "conflicting rule for {nr}");
        }
        for (index, nr) in DENIED_SYSCALLS.iter().enumerate() {
            assert!(
                !DENIED_SYSCALLS[..index].contains(nr),
                "duplicate denied syscall {nr}"
            );
        }
        assert_eq!(program.last().expect("default rule").k, ret_errno(sys::ENOSYS));
    }
}
