//! cgroup v2 subtree setup under a delegated host path. The helper opens the delegated parent
//! and every descendant with `O_NOFOLLOW|O_DIRECTORY` descriptors, creates its own child through
//! `mkdirat`, writes limits and the worker pid through those held descriptors, and removes the
//! child with `unlinkat` on the same parent descriptor after reaping. A path swap or symlink
//! replacement between validation and use cannot redirect a limit or attach write outside the
//! delegated subtree. Missing controllers, a non-delegated parent or any rejected limit is a
//! typed refusal.

use crate::protocol::Refusal;
use crate::request::SandboxPlan;
use crate::sys;
use std::ffi::CString;
use std::os::unix::io::FromRawFd;

pub struct CgroupGuard {
    parent_fd: sys::CInt,
    child_fd: sys::CInt,
    child_name: String,
}

impl CgroupGuard {
    pub fn prepare(plan: &SandboxPlan) -> Result<Self, Refusal> {
        let parent_fd = open_cgroup_parent(&plan.cgroup_parent).map_err(|reason| {
            Refusal::unavailable(
                "cgroup_delegation_unavailable",
                match reason {
                    0 => "delegated cgroup v2 path cannot be inspected".to_string(),
                    errno => format!(
                        "delegated cgroup v2 path is not a no-follow directory (errno {errno})"
                    ),
                },
            )
        })?;

        let available = read_tokens_at(parent_fd, "cgroup.controllers").map_err(|_| {
            close_fd(parent_fd);
            Refusal::unavailable(
                "cgroup_v2_unavailable",
                "cgroup v2 controllers are unavailable",
            )
        })?;
        let missing = missing_controllers(&plan.profile.required_controllers, &available);
        if !missing.is_empty() {
            close_fd(parent_fd);
            return Err(Refusal::unavailable(
                "cgroup_controllers_missing",
                missing.join(", "),
            ));
        }

        let enabled = read_tokens_at(parent_fd, "cgroup.subtree_control").unwrap_or_default();
        for controller in &plan.profile.required_controllers {
            if enabled.iter().any(|value| value == controller) {
                continue;
            }
            let request = format!("+{}", controller);
            if write_at(parent_fd, "cgroup.subtree_control", &request).is_err() {
                close_fd(parent_fd);
                return Err(Refusal::unavailable(
                    "cgroup_delegation_unavailable",
                    format!(
                        "cannot enable required controller '{}' in delegated subtree",
                        controller
                    ),
                ));
            }
        }

        let (child_name, child_fd) = create_child_dir(parent_fd).map_err(|refusal| {
            close_fd(parent_fd);
            refusal
        })?;
        let result = (|| -> Result<(), Refusal> {
            write_limit_at(
                child_fd,
                "memory.max",
                &plan.limits.memory_bytes.to_string(),
            )?;
            write_limit_at(
                child_fd,
                "memory.swap.max",
                &plan.limits.swap_bytes.to_string(),
            )?;
            write_limit_at(
                child_fd,
                "cpu.max",
                &cpu_max_value(plan.limits.cpu_millicores),
            )?;
            write_limit_at(child_fd, "pids.max", &plan.limits.pids.to_string())?;
            Ok(())
        })();
        if let Err(refusal) = result {
            close_fd(child_fd);
            remove_child_at(parent_fd, &child_name);
            close_fd(parent_fd);
            return Err(refusal);
        }
        Ok(Self {
            parent_fd,
            child_fd,
            child_name,
        })
    }

    pub fn attach(&self, host_pid: i32) -> Result<(), Refusal> {
        write_at(self.child_fd, "cgroup.procs", &host_pid.to_string()).map_err(|_| {
            Refusal::unavailable(
                "cgroup_delegation_unavailable",
                "cannot attach worker child to delegated cgroup",
            )
        })
    }

    pub fn cleanup(&mut self) {
        if self.child_fd >= 0 {
            close_fd(self.child_fd);
            self.child_fd = -1;
        }
        if self.parent_fd >= 0 && !self.child_name.is_empty() {
            remove_child_at(self.parent_fd, &self.child_name);
            close_fd(self.parent_fd);
            self.parent_fd = -1;
            self.child_name.clear();
        }
    }
}

impl Drop for CgroupGuard {
    fn drop(&mut self) {
        self.cleanup();
    }
}

pub fn cpu_max_value(millicores: u64) -> String {
    // cpu.max is "<quota> <period>" in microseconds. Keep a fixed 100 ms period.
    const PERIOD_US: u64 = 100_000;
    let quota = millicores.saturating_mul(100);
    format!("{quota} {PERIOD_US}")
}

pub fn missing_controllers(required: &[String], available: &[String]) -> Vec<String> {
    required
        .iter()
        .filter(|controller| !available.iter().any(|token| token == *controller))
        .cloned()
        .collect()
}

fn open_cgroup_parent(path: &str) -> Result<sys::CInt, sys::CInt> {
    const ROOT: &str = "/sys/fs/cgroup";
    let root_c = CString::new(ROOT).map_err(|_| 0)?;
    let mut fd = unsafe {
        sys::open(
            root_c.as_ptr(),
            sys::O_RDONLY | sys::O_DIRECTORY | sys::O_CLOEXEC | sys::O_NOFOLLOW,
            0,
        )
    };
    if fd < 0 {
        return Err(sys::last_errno());
    }
    if path == ROOT {
        return Ok(fd);
    }
    let Some(rest) = path.strip_prefix("/sys/fs/cgroup/") else {
        close_fd(fd);
        return Err(0);
    };
    for segment in rest.split('/') {
        if segment.is_empty()
            || segment == "."
            || segment == ".."
            || segment.contains('\0')
        {
            close_fd(fd);
            return Err(0);
        }
        let segment_c = CString::new(segment).map_err(|_| 0)?;
        let next = unsafe {
            sys::openat(
                fd,
                segment_c.as_ptr(),
                sys::O_RDONLY | sys::O_DIRECTORY | sys::O_CLOEXEC | sys::O_NOFOLLOW,
                0,
            )
        };
        if next < 0 {
            let errno = sys::last_errno();
            close_fd(fd);
            return Err(errno);
        }
        close_fd(fd);
        fd = next;
    }
    Ok(fd)
}

fn read_tokens_at(dir_fd: sys::CInt, file: &str) -> std::io::Result<Vec<String>> {
    let name = CString::new(file).map_err(|_| std::io::Error::from_raw_os_error(sys::EINVAL))?;
    let fd = unsafe {
        sys::openat(
            dir_fd,
            name.as_ptr(),
            sys::O_RDONLY | sys::O_CLOEXEC | sys::O_NOFOLLOW,
            0,
        )
    };
    if fd < 0 {
        return Err(std::io::Error::from_raw_os_error(sys::last_errno()));
    }
    let mut handle = unsafe { std::fs::File::from_raw_fd(fd) };
    let mut text = String::new();
    std::io::Read::read_to_string(&mut handle, &mut text)?;
    let mut tokens = text
        .split_whitespace()
        .filter(|token| !token.is_empty())
        .map(ToString::to_string)
        .collect::<Vec<_>>();
    tokens.sort();
    tokens.dedup();
    Ok(tokens)
}

fn create_child_dir(parent_fd: sys::CInt) -> Result<(String, sys::CInt), Refusal> {
    let pid = unsafe { sys::getpid() };
    for attempt in 0..16u32 {
        let name = if attempt == 0 {
            format!("rook-sandbox-{pid}")
        } else {
            format!("rook-sandbox-{pid}-{attempt}")
        };
        let name_c = CString::new(name.as_str()).map_err(|_| {
            Refusal::unavailable(
                "cgroup_delegation_unavailable",
                "cgroup child name is unusable",
            )
        })?;
        let made = unsafe { sys::mkdirat(parent_fd, name_c.as_ptr(), 0o755) };
        if made == 0 {
            let fd = unsafe {
                sys::openat(
                    parent_fd,
                    name_c.as_ptr(),
                    sys::O_RDONLY | sys::O_DIRECTORY | sys::O_CLOEXEC | sys::O_NOFOLLOW,
                    0,
                )
            };
            if fd < 0 {
                let _ = unsafe { sys::unlinkat(parent_fd, name_c.as_ptr(), sys::AT_REMOVEDIR) };
                return Err(Refusal::unavailable(
                    "cgroup_delegation_unavailable",
                    "created child cgroup cannot be opened without following links",
                ));
            }
            return Ok((name, fd));
        }
        if sys::last_errno() == sys::EEXIST {
            continue;
        }
        return Err(Refusal::unavailable(
            "cgroup_delegation_unavailable",
            "cannot create child cgroup in delegated subtree",
        ));
    }
    Err(Refusal::unavailable(
        "cgroup_delegation_unavailable",
        "no free child cgroup name in delegated subtree",
    ))
}

fn write_limit_at(child_fd: sys::CInt, file: &str, value: &str) -> Result<(), Refusal> {
    write_at(child_fd, file, value).map_err(|_| {
        Refusal::unavailable(
            "cgroup_delegation_unavailable",
            format!("cannot write cgroup limit '{file}' in delegated subtree"),
        )
    })
}

fn write_at(dir_fd: sys::CInt, file: &str, value: &str) -> Result<(), sys::CInt> {
    let name = CString::new(file).map_err(|_| sys::EINVAL)?;
    let fd = unsafe {
        sys::openat(
            dir_fd,
            name.as_ptr(),
            sys::O_WRONLY | sys::O_CLOEXEC | sys::O_NOFOLLOW,
            0,
        )
    };
    if fd < 0 {
        return Err(sys::last_errno());
    }
    let bytes = value.as_bytes();
    let mut written = 0usize;
    while written < bytes.len() {
        let result = unsafe {
            sys::write(
                fd,
                bytes[written..].as_ptr(),
                bytes.len() - written,
            )
        };
        if result > 0 {
            written += result as usize;
            continue;
        }
        if result < 0 && sys::last_errno() == sys::EINTR {
            continue;
        }
        let errno = if result < 0 { sys::last_errno() } else { sys::EINVAL };
        close_fd(fd);
        return Err(errno);
    }
    close_fd(fd);
    Ok(())
}

fn remove_child_at(parent_fd: sys::CInt, child_name: &str) {
    if parent_fd < 0 || child_name.is_empty() {
        return;
    }
    let Ok(name) = CString::new(child_name) else {
        return;
    };
    for attempt in 0..8 {
        let removed = unsafe { sys::unlinkat(parent_fd, name.as_ptr(), sys::AT_REMOVEDIR) };
        if removed == 0 || sys::last_errno() == sys::ENOENT {
            return;
        }
        if sys::last_errno() != sys::EBUSY || attempt == 7 {
            return;
        }
        std::thread::sleep(std::time::Duration::from_millis(2));
    }
}

fn close_fd(fd: sys::CInt) {
    if fd >= 0 {
        unsafe {
            sys::close(fd);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cpu_quota_uses_fixed_period() {
        assert_eq!(cpu_max_value(1000), "100000 100000");
        assert_eq!(cpu_max_value(250), "25000 100000");
        assert_eq!(cpu_max_value(64_000), "6400000 100000");
        assert_eq!(cpu_max_value(1), "100 100000");
    }

    #[test]
    fn missing_controllers_reports_exact_gaps() {
        let required = vec![
            "cpu".to_string(),
            "memory".to_string(),
            "pids".to_string(),
        ];
        let available = vec!["memory".to_string(), "pids".to_string()];
        assert_eq!(missing_controllers(&required, &available), vec!["cpu"]);
        assert!(missing_controllers(&required, &required).is_empty());
        assert_eq!(
            missing_controllers(&required, &[]),
            vec!["cpu", "memory", "pids"]
        );
    }
}
