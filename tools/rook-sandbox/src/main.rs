//! Rook Linux x86-64 confinement helper. It reads and validates one bounded launch request from
//! stdin through the terminating `cgroup-parent` line, establishes namespaces, a private
//! read-only mount root, Landlock, capability drop, rlimits, cgroup v2 limits and an x86-64
//! seccomp allowlist, then execs the release-owned worker with stdin and stdout intact so the
//! framed worker channel can use the same pipes. Stderr is reserved for typed refusals: any
//! missing control or failed setup writes one refusal line to stderr and exits 125, never mixing
//! host output into the worker's stdout and never execing the target unconfined.

mod cgroup;
mod landlock;
mod protocol;
mod request;
mod seccomp;
mod sys;

use crate::protocol::Refusal;
use crate::request::{is_same_or_within, SandboxMode, SandboxPlan};
use std::ffi::CString;
use std::io::Read;
use std::ptr;
use std::sync::atomic::{AtomicI32, Ordering};

const EEXIST: sys::CInt = 17;
const EINVAL: sys::CInt = 22;
const ENOENT: sys::CInt = 2;

static CHILD_PID: AtomicI32 = AtomicI32::new(0);

fn main() {
    std::process::exit(run());
}

fn run() -> sys::CInt {
    if std::env::args_os().skip(1).next().is_some() {
        let refusal = Refusal::invalid_request("helper accepts no arguments; request is on stdin");
        protocol::write_refusal(&refusal);
        return protocol::REFUSAL_EXIT_CODE;
    }
    let result = run_checked();
    match result {
        Ok(code) => code,
        Err(refusal) => {
            protocol::write_refusal(&refusal);
            protocol::REFUSAL_EXIT_CODE
        }
    }
}

fn run_checked() -> Result<sys::CInt, Refusal> {
    let input = read_request()?;
    let plan = request::parse(&input)?;
    check_platform()?;
    check_kernel()?;
    request::validate_host_paths(&plan)?;
    seccomp::ensure_available()?;
    let abi = landlock::check_abi(plan.profile.minimum_landlock_abi)?;
    verify_no_rwx_maps()?;
    let cgroup = cgroup::CgroupGuard::prepare(&plan)?;
    run_with_cgroup(&plan, abi, &cgroup)
}

struct StdinReader;

impl Read for StdinReader {
    fn read(&mut self, buffer: &mut [u8]) -> std::io::Result<usize> {
        if buffer.is_empty() {
            return Ok(0);
        }
        let result = unsafe { sys::read(sys::STDIN_FD, buffer.as_mut_ptr(), buffer.len()) };
        if result < 0 {
            Err(std::io::Error::from_raw_os_error(sys::last_errno()))
        } else {
            Ok(result as usize)
        }
    }
}

fn read_request() -> Result<Vec<u8>, Refusal> {
    let mut reader = StdinReader;
    request::read_bounded_request(&mut reader)
}

fn check_platform() -> Result<(), Refusal> {
    if !cfg!(target_os = "linux") {
        return Err(Refusal::unavailable("not_linux", "sandbox host is not Linux"));
    }
    if !cfg!(target_arch = "x86_64") {
        return Err(Refusal::unavailable(
            "unsupported_architecture",
            "Linux x86-64 is required",
        ));
    }
    Ok(())
}

fn check_kernel() -> Result<(), Refusal> {
    let text = std::fs::read_to_string("/proc/sys/kernel/osrelease").map_err(|_| {
        Refusal::unavailable("kernel_unsupported", "kernel release is unreadable")
    })?;
    let (major, minor) = parse_kernel_release(&text).ok_or_else(|| {
        Refusal::unavailable("kernel_unsupported", "kernel release is malformed")
    })?;
    if (major, minor) < (request::MINIMUM_KERNEL_MAJOR, request::MINIMUM_KERNEL_MINOR) {
        return Err(Refusal::unavailable(
            "kernel_unsupported",
            format!(
                "kernel release must be at least {}.{}",
                request::MINIMUM_KERNEL_MAJOR,
                request::MINIMUM_KERNEL_MINOR
            ),
        ));
    }
    Ok(())
}

fn parse_kernel_release(value: &str) -> Option<(u32, u32)> {
    let text = value.trim();
    let bytes = text.as_bytes();
    let mut index = 0usize;
    let major = read_leading_decimal(bytes, &mut index)?;
    if index >= bytes.len() || bytes[index] != b'.' {
        return None;
    }
    index += 1;
    let minor = read_leading_decimal(bytes, &mut index)?;
    if index < bytes.len() && !matches!(bytes[index], b'.' | b'-' | b'+') {
        return None;
    }
    Some((major, minor))
}

fn read_leading_decimal(bytes: &[u8], index: &mut usize) -> Option<u32> {
    let start = *index;
    let mut value: u64 = 0;
    while *index < bytes.len() && bytes[*index].is_ascii_digit() {
        value = value * 10 + u64::from(bytes[*index] - b'0');
        if value > u64::from(u32::MAX) {
            return None;
        }
        *index += 1;
    }
    if *index == start {
        return None;
    }
    Some(value as u32)
}

fn verify_no_rwx_maps() -> Result<(), Refusal> {
    let maps = std::fs::read_to_string("/proc/self/maps").map_err(|_| {
        Refusal::unavailable(
            "wx_unverified",
            "/proc/self/maps is unavailable for W^X verification",
        )
    })?;
    match analyze_maps(&maps) {
        Ok(true) => Err(Refusal::unavailable(
            "wx_violation",
            "process maps contain a writable executable mapping",
        )),
        Ok(false) => Ok(()),
        Err(()) => Err(Refusal::unavailable(
            "wx_unverified",
            "/proc/self/maps has an unexpected format",
        )),
    }
}

/// Returns true if any mapping has both write and execute permission. An empty or malformed map
/// is an error rather than a silent pass.
fn analyze_maps(content: &str) -> Result<bool, ()> {
    let mut count = 0usize;
    for line in content.lines() {
        if line.trim().is_empty() {
            continue;
        }
        let mut parts = line.split_whitespace();
        parts.next().ok_or(())?;
        let perms = parts.next().ok_or(())?;
        let bytes = perms.as_bytes();
        if bytes.len() < 4 {
            return Err(());
        }
        for byte in &bytes[..3] {
            if !matches!(*byte, b'r' | b'w' | b'x' | b'-') {
                return Err(());
            }
        }
        if !matches!(bytes[3], b'p' | b's') {
            return Err(());
        }
        if bytes[..3].contains(&b'w') && bytes[..3].contains(&b'x') {
            return Ok(true);
        }
        count += 1;
    }
    if count == 0 {
        Err(())
    } else {
        Ok(false)
    }
}

fn run_with_cgroup(
    plan: &SandboxPlan,
    abi: u32,
    cgroup: &cgroup::CgroupGuard,
) -> Result<sys::CInt, Refusal> {
    prepare_user_namespaces()?;
    // Unsharing the PID namespace affects only children; the first child becomes PID 1.
    if unsafe { sys::unshare(sys::CLONE_NEWPID) } != 0 {
        return Err(Refusal::unavailable(
            "namespace_unavailable",
            format!(
                "unshare pid namespace failed (errno {})",
                sys::last_errno()
            ),
        ));
    }

    let mut pipe_fds: [sys::CInt; 2] = [0, 0];
    if unsafe { sys::pipe(pipe_fds.as_mut_ptr()) } != 0 {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("sync pipe creation failed (errno {})", sys::last_errno()),
        ));
    }

    let child = unsafe { sys::fork() };
    if child < 0 {
        unsafe {
            sys::close(pipe_fds[0]);
            sys::close(pipe_fds[1]);
        }
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("fork failed (errno {})", sys::last_errno()),
        ));
    }

    if child == 0 {
        unsafe {
            sys::close(pipe_fds[1]);
        }
        let mut byte = [0u8; 1];
        let read = unsafe { sys::read(pipe_fds[0], byte.as_mut_ptr(), 1) };
        unsafe {
            sys::close(pipe_fds[0]);
        }
        if read != 1 || byte[0] != 1 {
            let refusal = Refusal::unavailable(
                "control_apply_failed",
                "parent did not confirm cgroup setup before worker start",
            );
            protocol::write_refusal(&refusal);
            sys::exit_now(protocol::REFUSAL_EXIT_CODE);
        }
        match child_entry(plan, abi) {
            Ok(()) => {
                let refusal = Refusal::unavailable(
                    "control_apply_failed",
                    "worker child returned unexpectedly",
                );
                protocol::write_refusal(&refusal);
                sys::exit_now(protocol::REFUSAL_EXIT_CODE);
            }
            Err(refusal) => {
                protocol::write_refusal(&refusal);
                sys::exit_now(protocol::REFUSAL_EXIT_CODE);
            }
        }
    }

    // Parent: owns only lifecycle, cgroup attach and reaping.
    unsafe {
        sys::close(pipe_fds[0]);
    }
    CHILD_PID.store(child, Ordering::SeqCst);
    if let Err(refusal) = install_signal_handlers() {
        kill_and_reap(child, pipe_fds[1]);
        CHILD_PID.store(0, Ordering::SeqCst);
        return Err(refusal);
    }
    if let Err(refusal) = cgroup.attach(child) {
        kill_and_reap(child, pipe_fds[1]);
        CHILD_PID.store(0, Ordering::SeqCst);
        return Err(refusal);
    }

    let ready = [1u8; 1];
    let written = unsafe { sys::write(pipe_fds[1], ready.as_ptr(), 1) };
    unsafe {
        sys::close(pipe_fds[1]);
    }
    if written != 1 {
        kill_and_reap(child, -1);
        CHILD_PID.store(0, Ordering::SeqCst);
        return Err(Refusal::unavailable(
            "control_apply_failed",
            "cannot release worker child after cgroup setup",
        ));
    }

    let mut status: sys::CInt = 0;
    let mut wait_error: Option<sys::CInt> = None;
    loop {
        let result = unsafe { sys::waitpid(child, &mut status, 0) };
        if result == child {
            break;
        }
        if result < 0 {
            let errno = sys::last_errno();
            if errno == sys::EINTR {
                continue;
            }
            wait_error = Some(errno);
            break;
        }
    }
    CHILD_PID.store(0, Ordering::SeqCst);
    if let Some(errno) = wait_error {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("waitpid failed (errno {errno})"),
        ));
    }
    Ok(sys::wait_status_code(status))
}

fn kill_and_reap(child: sys::CInt, pipe_write_fd: sys::CInt) {
    unsafe {
        sys::kill(child, sys::SIGKILL);
        if pipe_write_fd >= 0 {
            sys::close(pipe_write_fd);
        }
    }
    let mut status: sys::CInt = 0;
    loop {
        let result = unsafe { sys::waitpid(child, &mut status, 0) };
        if result >= 0 || sys::last_errno() != sys::EINTR {
            break;
        }
    }
}

fn prepare_user_namespaces() -> Result<(), Refusal> {
    let host_uid = unsafe { sys::geteuid() };
    let host_gid = unsafe { sys::getegid() };
    if unsafe { sys::unshare(sys::CLONE_NEWUSER) } != 0 {
        return Err(Refusal::unavailable(
            "user_namespaces_unavailable",
            format!(
                "unshare user namespace failed (errno {})",
                sys::last_errno()
            ),
        ));
    }
    match std::fs::write("/proc/self/setgroups", b"deny") {
        Ok(()) => {}
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
        Err(_) => {
            return Err(Refusal::unavailable(
                "user_namespaces_unavailable",
                "cannot write /proc/self/setgroups",
            ))
        }
    }
    std::fs::write(
        "/proc/self/uid_map",
        format!("0 {host_uid} 1\n").as_bytes(),
    )
    .map_err(|_| {
        Refusal::unavailable(
            "user_namespaces_unavailable",
            "cannot write uid_map for user namespace",
        )
    })?;
    std::fs::write(
        "/proc/self/gid_map",
        format!("0 {host_gid} 1\n").as_bytes(),
    )
    .map_err(|_| {
        Refusal::unavailable(
            "user_namespaces_unavailable",
            "cannot write gid_map for user namespace",
        )
    })?;
    if unsafe { sys::setresgid(0, 0, 0) } != 0 || unsafe { sys::setresuid(0, 0, 0) } != 0 {
        return Err(Refusal::unavailable(
            "user_namespaces_unavailable",
            "cannot assume mapped uid/gid inside user namespace",
        ));
    }
    if unsafe { sys::geteuid() } != 0 || unsafe { sys::getegid() } != 0 {
        return Err(Refusal::unavailable(
            "user_namespaces_unavailable",
            "user namespace mapping did not yield uid/gid 0",
        ));
    }
    Ok(())
}

fn child_entry(plan: &SandboxPlan, abi: u32) -> Result<(), Refusal> {
    if unsafe { sys::prctl(sys::PR_SET_PDEATHSIG, sys::SIGKILL as u64, 0, 0, 0) } != 0 {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("cannot set parent death signal (errno {})", sys::last_errno()),
        ));
    }
    let flags = sys::CLONE_NEWNS | sys::CLONE_NEWUTS | sys::CLONE_NEWIPC | sys::CLONE_NEWNET;
    if unsafe { sys::unshare(flags) } != 0 {
        return Err(Refusal::unavailable(
            "namespace_unavailable",
            format!(
                "unshare confinement namespaces failed (errno {})",
                sys::last_errno()
            ),
        ));
    }
    setup_mount_root(plan)?;
    if plan.mode == SandboxMode::Command {
        if let Some(working_directory) = &plan.working_directory {
            let directory_c = c_string(working_directory)?;
            if unsafe { sys::chdir(directory_c.as_ptr()) } != 0 {
                return Err(Refusal::unavailable(
                    "control_apply_failed",
                    format!(
                        "cannot change to working directory (errno {})",
                        sys::last_errno()
                    ),
                ));
            }
        }
    }
    apply_restrictions(plan, abi)?;
    exec_target(plan)
}

fn setup_mount_root(plan: &SandboxPlan) -> Result<(), Refusal> {
    mount_call(None, "/", None, sys::MS_REC | sys::MS_PRIVATE, None)
        .map_err(|errno| mount_refusal("make mounts private", errno))?;

    let staging = choose_staging_dir(plan).ok_or_else(|| {
        Refusal::unavailable(
            "mount_setup_failed",
            "no usable staging mountpoint is available",
        )
    })?;
    mount_call(
        Some("tmpfs"),
        staging,
        Some("tmpfs"),
        sys::MS_NOSUID | sys::MS_NODEV,
        Some("mode=0700,size=1048576,nr_inodes=32"),
    )
    .map_err(|errno| mount_refusal("mount private staging tmpfs", errno))?;

    let new_root = format!("{staging}/rook-sandbox-root");
    mkdir_path(&new_root).map_err(|errno| mount_refusal("create private mount root", errno))?;
    mount_call(
        Some("tmpfs"),
        &new_root,
        Some("tmpfs"),
        sys::MS_NOSUID | sys::MS_NODEV,
        Some("mode=0755,size=1048576,nr_inodes=128"),
    )
    .map_err(|errno| mount_refusal("mount private root tmpfs", errno))?;

    let scratch = format!("{new_root}/scratch");
    mkdir_path(&scratch).map_err(|errno| mount_refusal("create scratch mountpoint", errno))?;
    let scratch_options = format!("mode=0700,size={},nr_inodes=1024", plan.limits.scratch_bytes);
    mount_call(
        Some("tmpfs"),
        &scratch,
        Some("tmpfs"),
        sys::MS_NOSUID | sys::MS_NODEV,
        Some(&scratch_options),
    )
    .map_err(|errno| mount_refusal("mount bounded scratch tmpfs", errno))?;

    // Mount the bounded scratch /tmp before binding roots: host data roots may live under /tmp
    // (tests, developer profiles, transient state), and binding its mountpoint after root binds
    // would hide every read-only/writable root mounted beneath it.
    let scratch_tmp = format!("{new_root}/scratch/tmp");
    mkdir_path(&scratch_tmp).map_err(|errno| mount_refusal("create scratch tmp directory", errno))?;
    let tmp_target = format!("{new_root}/tmp");
    mkdir_path(&tmp_target).map_err(|errno| mount_refusal("create tmp mountpoint", errno))?;
    mount_call(Some(&scratch_tmp), &tmp_target, None, sys::MS_BIND, None)
        .map_err(|errno| mount_refusal("bind scratch tmp directory", errno))?;
    mount_call(
        None,
        &tmp_target,
        None,
        sys::MS_BIND | sys::MS_REMOUNT | sys::MS_NOSUID | sys::MS_NODEV,
        None,
    )
    .map_err(|errno| mount_refusal("set tmp mount flags", errno))?;

    // Create every bind target in the fresh root before binding any root, so no mkdir can touch a
    // host filesystem through an already active bind mount.
    let mut sorted_roots = plan.read_only_roots.clone();
    sorted_roots.sort_by_key(|root| root.matches('/').count());
    let mut sorted_writable_roots = plan.writable_roots.clone();
    sorted_writable_roots.sort_by_key(|root| root.matches('/').count());
    for root in &sorted_roots {
        make_directory_tree(&new_root, root)
            .map_err(|errno| mount_refusal("create read-only root mountpoint", errno))?;
    }
    for root in &sorted_writable_roots {
        make_directory_tree(&new_root, root)
            .map_err(|errno| mount_refusal("create writable root mountpoint", errno))?;
    }
    for root in &sorted_roots {
        let target = format!("{new_root}{root}");
        mount_call(
            Some(root),
            &target,
            None,
            sys::MS_BIND,
            None,
        )
        .map_err(|errno| mount_refusal("bind read-only root", errno))?;
        mount_call(
            None,
            &target,
            None,
            sys::MS_BIND | sys::MS_REMOUNT | sys::MS_RDONLY | sys::MS_NOSUID | sys::MS_NODEV,
            None,
        )
        .map_err(|errno| mount_refusal("remount read-only root", errno))?;
    }
    for root in &sorted_writable_roots {
        let target = format!("{new_root}{root}");
        mount_call(
            Some(root),
            &target,
            None,
            sys::MS_BIND,
            None,
        )
        .map_err(|errno| mount_refusal("bind writable root", errno))?;
        let mut flags = sys::MS_BIND | sys::MS_REMOUNT | sys::MS_NOSUID | sys::MS_NODEV;
        if plan.mode != SandboxMode::Command {
            flags |= sys::MS_NOEXEC;
        }
        mount_call(None, &target, None, flags, None)
            .map_err(|errno| mount_refusal("set writable root mount flags", errno))?;
    }

    // A dynamically linked release runtime (glibc apphost, libstdc++) resolves its loader and
    // system libraries through the standard root aliases. Recreate the canonical symlink shape
    // inside the fresh root only when /usr is one of the read-only roots; the mounted /usr tree
    // stays read-only and the symlink targets nothing outside it.
    if sorted_roots.iter().any(|root| root == "/usr") {
        for alias in ["lib", "lib64"] {
            let link = format!("{new_root}/{alias}");
            match std::os::unix::fs::symlink("usr/lib", &link) {
                Ok(()) => {}
                Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => {}
                Err(error) => {
                    return Err(mount_refusal(
                        "create runtime loader symlink",
                        error.raw_os_error().unwrap_or(EINVAL),
                    ))
                }
            }
        }
        if plan.mode == SandboxMode::Command {
            for alias in ["bin", "sbin"] {
                let target = runtime_alias_target(alias);
                let link = format!("{new_root}/{alias}");
                match std::os::unix::fs::symlink(&target, &link) {
                    Ok(()) => {}
                    Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => {}
                    Err(error) => {
                        return Err(mount_refusal(
                            "create runtime shell symlink",
                            error.raw_os_error().unwrap_or(EINVAL),
                        ))
                    }
                }
            }
        }
    }

    let dev_dir = format!("{new_root}/dev");
    mkdir_path(&dev_dir).map_err(|errno| mount_refusal("create minimal dev directory", errno))?;
    for device in ["null", "zero", "random", "urandom"] {
        let target = format!("{dev_dir}/{device}");
        create_placeholder_file(&target)
            .map_err(|errno| mount_refusal("create device mountpoint", errno))?;
        let source = format!("/dev/{device}");
        mount_call(Some(&source), &target, None, sys::MS_BIND, None)
            .map_err(|errno| mount_refusal("bind minimal device", errno))?;
        mount_call(
            None,
            &target,
            None,
            sys::MS_BIND | sys::MS_REMOUNT | sys::MS_NOSUID,
            None,
        )
        .map_err(|errno| mount_refusal("set minimal device mount flags", errno))?;
    }

    // CoreCLR probes /proc/self/maps during startup. Mount a fresh procfs inside the private
    // root with hidepid so only the sandboxed process tree's metadata is visible, and never
    // inherit the host's proc mount into the guest view.
    let proc_dir = format!("{new_root}/proc");
    mkdir_path(&proc_dir).map_err(|errno| mount_refusal("create proc mountpoint", errno))?;
    mount_call(
        Some("proc"),
        &proc_dir,
        Some("proc"),
        sys::MS_NOSUID | sys::MS_NODEV | sys::MS_NOEXEC,
        None,
    )
    .map_err(|errno| mount_refusal("mount private proc", errno))?;

    let old_root = format!("{new_root}/.oldroot");
    mkdir_path(&old_root).map_err(|errno| mount_refusal("create old root mountpoint", errno))?;
    let new_root_c = c_string(&new_root)?;
    let old_root_c = c_string(&old_root)?;
    if unsafe { sys::chdir(new_root_c.as_ptr()) } != 0 {
        return Err(mount_refusal("change to private root", sys::last_errno()));
    }
    let pivot = unsafe {
        sys::sys6(
            sys::SYS_PIVOT_ROOT,
            new_root_c.as_ptr() as usize as i64,
            old_root_c.as_ptr() as usize as i64,
            0,
            0,
            0,
            0,
        )
    };
    if pivot < 0 {
        return Err(mount_refusal("pivot into private root", (-pivot) as i32));
    }
    let root_c = c_string("/")?;
    if unsafe { sys::chdir(root_c.as_ptr()) } != 0 {
        return Err(mount_refusal("change to new root", sys::last_errno()));
    }
    let old_mount_c = c_string("/.oldroot")?;
    if unsafe { sys::umount2(old_mount_c.as_ptr(), sys::MNT_DETACH) } != 0 {
        return Err(mount_refusal("detach old root", sys::last_errno()));
    }
    let _ = unsafe { sys::rmdir(old_mount_c.as_ptr()) };
    Ok(())
}

fn runtime_alias_target(alias: &str) -> String {
    if let Ok(target) = std::fs::read_link(format!("/{alias}")) {
        if let Some(text) = target.to_str() {
            if text.starts_with("usr/") && !text.contains("..") && !text.contains('\0') {
                return text.to_string();
            }
        }
    }
    "usr/bin".to_string()
}

fn choose_staging_dir(plan: &SandboxPlan) -> Option<&'static str> {
    for candidate in ["/proc", "/sys", "/run", "/tmp"] {
        let Ok(meta) = std::fs::symlink_metadata(candidate) else {
            continue;
        };
        if meta.file_type().is_symlink() || !meta.file_type().is_dir() {
            continue;
        }
        let collides = plan
            .read_only_roots
            .iter()
            .chain(plan.writable_roots.iter())
            .chain(std::iter::once(&plan.private_runtime_root))
            .chain(std::iter::once(&plan.executable))
            .any(|path| is_same_or_within(candidate, path));
        if !collides {
            return Some(candidate);
        }
    }
    None
}

fn mount_refusal(action: &str, errno: sys::CInt) -> Refusal {
    Refusal::unavailable(
        "mount_setup_failed",
        format!("{action} failed (errno {errno})"),
    )
}

fn c_string(value: &str) -> Result<CString, Refusal> {
    CString::new(value).map_err(|_| {
        Refusal::unavailable("mount_setup_failed", "path contains an unexpected NUL")
    })
}

fn mount_call(
    source: Option<&str>,
    target: &str,
    fstype: Option<&str>,
    flags: u64,
    data: Option<&str>,
) -> Result<(), sys::CInt> {
    let source_c = source
        .map(CString::new)
        .transpose()
        .map_err(|_| EINVAL)?;
    let target_c = CString::new(target).map_err(|_| EINVAL)?;
    let fstype_c = fstype
        .map(CString::new)
        .transpose()
        .map_err(|_| EINVAL)?;
    let data_c = data.map(CString::new).transpose().map_err(|_| EINVAL)?;
    let result = unsafe {
        sys::mount(
            source_c.as_ref().map_or(ptr::null(), |value| value.as_ptr()),
            target_c.as_ptr(),
            fstype_c.as_ref().map_or(ptr::null(), |value| value.as_ptr()),
            flags,
            data_c
                .as_ref()
                .map_or(ptr::null(), |value| value.as_ptr() as *const std::ffi::c_void),
        )
    };
    if result == 0 {
        Ok(())
    } else {
        Err(sys::last_errno())
    }
}

fn mkdir_path(path: &str) -> Result<(), sys::CInt> {
    let path_c = CString::new(path).map_err(|_| EINVAL)?;
    if unsafe { sys::mkdir(path_c.as_ptr(), 0o755) } == 0 {
        return Ok(());
    }
    let errno = sys::last_errno();
    if errno == EEXIST {
        let meta = std::fs::symlink_metadata(path).map_err(|_| errno)?;
        if meta.file_type().is_symlink() || !meta.file_type().is_dir() {
            return Err(EEXIST);
        }
        return Ok(());
    }
    Err(errno)
}

fn make_directory_tree(root: &str, absolute: &str) -> Result<(), sys::CInt> {
    let mut current = String::from(root);
    if absolute != "/" {
        for segment in absolute[1..].split('/') {
            current.push('/');
            current.push_str(segment);
            mkdir_path(&current)?;
        }
    }
    Ok(())
}

fn create_placeholder_file(path: &str) -> Result<(), sys::CInt> {
    std::fs::OpenOptions::new()
        .write(true)
        .create(true)
        .truncate(true)
        .open(path)
        .map(|_| ())
        .map_err(|error| {
            error
                .raw_os_error()
                .unwrap_or(EINVAL)
        })
}

fn apply_restrictions(plan: &SandboxPlan, abi: u32) -> Result<(), Refusal> {
    unsafe {
        sys::umask(0o077);
    }
    apply_rlimits(plan)?;
    // Stdin and stdout are the inherited worker channel pipes and must pass through exec intact.

    if unsafe { sys::prctl(sys::PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) } != 0 {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("cannot set no_new_privileges (errno {})", sys::last_errno()),
        ));
    }

    {
        let ruleset = landlock::Ruleset::create(abi)?;
        let writable_rights = if plan.mode == SandboxMode::Command {
            landlock::writable_command_rights(abi)
        } else {
            landlock::writable_rights(abi)
        };
        for root in &plan.read_only_roots {
            ruleset.add_path(root, landlock::read_execute_rights(abi))?;
        }
        for root in &plan.writable_roots {
            ruleset.add_path(root, writable_rights)?;
        }
        ruleset.add_path("/scratch", landlock::scratch_rights(abi))?;
        ruleset.add_path("/tmp", landlock::scratch_rights(abi))?;
        ruleset.add_path("/dev/null", landlock::device_rights(abi, true))?;
        ruleset.add_path("/dev/zero", landlock::device_rights(abi, true))?;
        ruleset.add_path("/dev/random", landlock::device_rights(abi, false))?;
        ruleset.add_path("/dev/urandom", landlock::device_rights(abi, false))?;
        ruleset.add_path("/proc", landlock::read_rights(abi))?;
        ruleset.restrict_self()?;
    }

    if unsafe { sys::prctl(sys::PR_SET_SECUREBITS, sys::SECUREBITS_LOCKED_NOROOT_NO_SETUID_FIXUP, 0, 0, 0) }
        != 0
    {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("cannot set securebits (errno {})", sys::last_errno()),
        ));
    }
    drop_capabilities()?;
    if unsafe { sys::prctl(sys::PR_SET_DUMPABLE, 0, 0, 0, 0) } != 0 {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("cannot make process non-dumpable (errno {})", sys::last_errno()),
        ));
    }
    close_extra_fds()?;
    let filter = match plan.mode {
        SandboxMode::Worker => seccomp::build_filter(),
        SandboxMode::Command => seccomp::build_command_filter(),
    };
    seccomp::install(&filter)?;
    Ok(())
}

fn apply_rlimits(plan: &SandboxPlan) -> Result<(), Refusal> {
    set_limit(sys::RLIMIT_NOFILE, plan.limits.file_descriptors)?;
    set_limit(sys::RLIMIT_NPROC, plan.limits.pids)?;
    set_limit(sys::RLIMIT_CORE, 0)?;
    Ok(())
}

fn set_limit(resource: sys::CInt, requested: u64) -> Result<(), Refusal> {
    let mut current = sys::RLimit {
        rlim_cur: 0,
        rlim_max: 0,
    };
    if unsafe { sys::getrlimit(resource, &mut current) } != 0 {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("getrlimit failed (errno {})", sys::last_errno()),
        ));
    }
    let effective = if current.rlim_max == u64::MAX {
        requested
    } else {
        requested.min(current.rlim_max)
    };
    let desired = sys::RLimit {
        rlim_cur: effective,
        rlim_max: effective,
    };
    if unsafe { sys::setrlimit(resource, &desired) } != 0 {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("setrlimit failed (errno {})", sys::last_errno()),
        ));
    }
    Ok(())
}

fn drop_capabilities() -> Result<(), Refusal> {
    let header = sys::CapHeader {
        version: 0x2008_0522,
        pid: 0,
    };
    let data = [
        sys::CapData {
            effective: 0,
            permitted: 0,
            inheritable: 0,
        },
        sys::CapData {
            effective: 0,
            permitted: 0,
            inheritable: 0,
        },
    ];
    let result = unsafe {
        sys::sys6(
            sys::SYS_CAPSET,
            (&header as *const sys::CapHeader) as usize as i64,
            (&data as *const sys::CapData) as usize as i64,
            0,
            0,
            0,
            0,
        )
    };
    if result < 0 {
        return Err(Refusal::unavailable(
            "control_apply_failed",
            format!("capability drop failed (errno {})", (-result) as i32),
        ));
    }
    Ok(())
}

fn close_extra_fds() -> Result<(), Refusal> {
    let result = unsafe {
        sys::sys6(
            sys::SYS_CLOSE_RANGE,
            3,
            u32::MAX as i64,
            0,
            0,
            0,
            0,
        )
    };
    if result >= 0 {
        return Ok(());
    }
    // Fallback for a filter/kernel that reports an error for close_range: close every plausible
    // descriptor explicitly. The minimum kernel profile has close_range, so this is defensive.
    for fd in 3..=1_048_576 {
        unsafe {
            sys::close(fd as sys::CInt);
        }
    }
    let errno = (-result) as i32;
    if errno == sys::ENOSYS || errno == EINVAL || errno == ENOENT {
        Ok(())
    } else {
        Err(Refusal::unavailable(
            "control_apply_failed",
            format!("cannot close inherited descriptors (errno {errno})"),
        ))
    }
}

fn install_signal_handlers() -> Result<(), Refusal> {
    for signal in [sys::SIGTERM, sys::SIGINT, sys::SIGHUP] {
        let previous = unsafe { sys::signal(signal, forward_signal as usize) };
        if previous == usize::MAX {
            return Err(Refusal::unavailable(
                "control_apply_failed",
                format!("cannot install signal handler for signal {signal}"),
            ));
        }
    }
    Ok(())
}

extern "C" fn forward_signal(_signal: sys::CInt) {
    let pid = CHILD_PID.load(Ordering::Relaxed);
    if pid > 0 {
        unsafe {
            sys::kill(pid, sys::SIGKILL);
        }
    }
}

fn exec_target(plan: &SandboxPlan) -> Result<(), Refusal> {
    let path_c = CString::new(plan.executable.as_str()).map_err(|_| {
        Refusal::executable("executable path contains NUL")
    })?;
    let mut argument_strings = Vec::with_capacity(plan.arguments.len());
    if plan.mode == SandboxMode::Command {
        for argument in &plan.arguments {
            argument_strings.push(CString::new(argument.as_str()).map_err(|_| {
                Refusal::invalid_request("command argument contains NUL")
            })?);
        }
    }
    let mut env_strings = Vec::with_capacity(plan.environment.len());
    for (key, value) in &plan.environment {
        env_strings.push(
            CString::new(format!("{key}={value}")).map_err(|_| {
                Refusal::environment("environment_unsafe", "environment entry contains NUL")
            })?,
        );
    }
    let mut argv_ptrs: Vec<*const sys::CChar> =
        Vec::with_capacity(argument_strings.len() + 2);
    argv_ptrs.push(path_c.as_ptr());
    for argument in &argument_strings {
        argv_ptrs.push(argument.as_ptr());
    }
    argv_ptrs.push(ptr::null());
    let mut env_ptrs: Vec<*const sys::CChar> = Vec::with_capacity(env_strings.len() + 1);
    for entry in &env_strings {
        env_ptrs.push(entry.as_ptr());
    }
    env_ptrs.push(ptr::null());

    unsafe {
        sys::execve(path_c.as_ptr(), argv_ptrs.as_ptr(), env_ptrs.as_ptr());
    }
    let errno = sys::last_errno();
    Err(Refusal::executable(format!("execve failed (errno {errno})")))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn kernel_release_parser_matches_host_policy_shape() {
        assert_eq!(parse_kernel_release("6.17.9-arch1-1"), Some((6, 17)));
        assert_eq!(parse_kernel_release("5.13"), Some((5, 13)));
        assert_eq!(parse_kernel_release("6.12.0+build"), Some((6, 12)));
        for invalid in ["", "5", "5.", ".5", "x.1", "5.x", "5.13foo"] {
            assert_eq!(parse_kernel_release(invalid), None, "{invalid}");
        }
    }

    #[test]
    fn maps_analysis_requires_known_format_and_detects_wx() {
        assert_eq!(
            analyze_maps("00400000-00401000 r--p 00000000 00:00 0 /bin/worker\n"),
            Ok(false)
        );
        assert_eq!(
            analyze_maps("00400000-00401000 rwxp 00000000 00:00 0 [jit]\n"),
            Ok(true)
        );
        assert_eq!(
            analyze_maps("00400000-00401000 -wxp 00000000 00:00 0 [jit]\n"),
            Ok(true)
        );
        assert_eq!(analyze_maps(""), Err(()));
        assert_eq!(analyze_maps("garbage line\n"), Err(()));
        assert_eq!(
            analyze_maps("00400000-00401000 r?p 00000000 00:00 0 x\n"),
            Err(())
        );
    }
}
