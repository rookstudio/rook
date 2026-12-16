//! cgroup v2 subtree setup under a delegated host path. The helper creates one fresh child cgroup,
//! enables the required controllers in the delegated parent's subtree_control, writes memory,
//! swap, cpu and pids limits, attaches only the worker child pid, and removes the child on reap.
//! Missing controllers, a non-delegated parent or any rejected limit is a typed refusal.

use crate::protocol::Refusal;
use crate::request::SandboxPlan;
use std::path::{Path, PathBuf};

pub struct CgroupGuard {
    child_dir: PathBuf,
}

impl CgroupGuard {
    pub fn prepare(plan: &SandboxPlan) -> Result<Self, Refusal> {
        let parent = Path::new(&plan.cgroup_parent);
        let meta = std::fs::symlink_metadata(parent).map_err(|_| {
            Refusal::unavailable(
                "cgroup_v2_unavailable",
                "delegated cgroup v2 path cannot be inspected",
            )
        })?;
        if meta.file_type().is_symlink() || !meta.file_type().is_dir() {
            return Err(Refusal::unavailable(
                "cgroup_delegation_unavailable",
                "delegated cgroup v2 path is not a directory",
            ));
        }

        let available = read_tokens(&parent.join("cgroup.controllers")).map_err(|_| {
            Refusal::unavailable(
                "cgroup_v2_unavailable",
                "cgroup v2 controllers are unavailable",
            )
        })?;
        let missing = missing_controllers(&plan.profile.required_controllers, &available);
        if !missing.is_empty() {
            return Err(Refusal::unavailable(
                "cgroup_controllers_missing",
                missing.join(", "),
            ));
        }

        let enabled = read_tokens(&parent.join("cgroup.subtree_control")).unwrap_or_default();
        for controller in &plan.profile.required_controllers {
            if enabled.iter().any(|value| value == controller) {
                continue;
            }
            let control = parent.join("cgroup.subtree_control");
            let request = format!("+{}", controller);
            std::fs::write(&control, request.as_bytes()).map_err(|_| {
                Refusal::unavailable(
                    "cgroup_delegation_unavailable",
                    format!("cannot enable required controller '{}' in delegated subtree", controller),
                )
            })?;
        }

        let child_dir = create_child_dir(parent)?;
        let result = (|| -> Result<(), Refusal> {
            write_limit(&child_dir, "memory.max", &plan.limits.memory_bytes.to_string())?;
            write_limit(&child_dir, "memory.swap.max", &plan.limits.swap_bytes.to_string())?;
            write_limit(
                &child_dir,
                "cpu.max",
                &cpu_max_value(plan.limits.cpu_millicores),
            )?;
            write_limit(&child_dir, "pids.max", &plan.limits.pids.to_string())?;
            Ok(())
        })();
        if let Err(refusal) = result {
            let _ = std::fs::remove_dir(&child_dir);
            return Err(refusal);
        }
        Ok(Self { child_dir })
    }

    pub fn attach(&self, host_pid: i32) -> Result<(), Refusal> {
        let path = self.child_dir.join("cgroup.procs");
        std::fs::write(&path, host_pid.to_string().as_bytes()).map_err(|_| {
            Refusal::unavailable(
                "cgroup_delegation_unavailable",
                "cannot attach worker child to delegated cgroup",
            )
        })
    }

    pub fn cleanup(&mut self) {
        let _ = std::fs::remove_dir(&self.child_dir);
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

fn read_tokens(path: &Path) -> std::io::Result<Vec<String>> {
    let text = std::fs::read_to_string(path)?;
    let mut tokens = text
        .split_whitespace()
        .filter(|token| !token.is_empty())
        .map(ToString::to_string)
        .collect::<Vec<_>>();
    tokens.sort();
    tokens.dedup();
    Ok(tokens)
}

fn create_child_dir(parent: &Path) -> Result<PathBuf, Refusal> {
    let pid = unsafe { crate::sys::getpid() };
    for attempt in 0..16u32 {
        let name = if attempt == 0 {
            format!("rook-sandbox-{pid}")
        } else {
            format!("rook-sandbox-{pid}-{attempt}")
        };
        let candidate = parent.join(name);
        match std::fs::create_dir(&candidate) {
            Ok(()) => return Ok(candidate),
            Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(_) => {
                return Err(Refusal::unavailable(
                    "cgroup_delegation_unavailable",
                    "cannot create child cgroup in delegated subtree",
                ))
            }
        }
    }
    Err(Refusal::unavailable(
        "cgroup_delegation_unavailable",
        "no free child cgroup name in delegated subtree",
    ))
}

fn write_limit(child: &Path, file: &str, value: &str) -> Result<(), Refusal> {
    std::fs::write(child.join(file), value.as_bytes()).map_err(|_| {
        Refusal::unavailable(
            "cgroup_delegation_unavailable",
            format!("cannot write cgroup limit '{file}' in delegated subtree"),
        )
    })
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
