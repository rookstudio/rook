//! Landlock ABI negotiation and ruleset construction. Rights are derived from the observed kernel
//! ABI and verified against the plan minimum; unsupported ABI or any failed rule/restrict syscall
//! is a typed refusal rather than an omitted restriction.

use crate::protocol::Refusal;
use crate::sys::{self, O_CLOEXEC, O_NOFOLLOW, O_PATH};

pub const LANDLOCK_CREATE_RULESET_VERSION: u32 = 1;
pub const LANDLOCK_RULE_PATH_BENEATH: u32 = 1;

pub const ACCESS_FS_EXECUTE: u64 = 1 << 0;
pub const ACCESS_FS_WRITE_FILE: u64 = 1 << 1;
pub const ACCESS_FS_READ_FILE: u64 = 1 << 2;
pub const ACCESS_FS_READ_DIR: u64 = 1 << 3;
pub const ACCESS_FS_REMOVE_DIR: u64 = 1 << 4;
pub const ACCESS_FS_REMOVE_FILE: u64 = 1 << 5;
pub const ACCESS_FS_MAKE_CHAR: u64 = 1 << 6;
pub const ACCESS_FS_MAKE_DIR: u64 = 1 << 7;
pub const ACCESS_FS_MAKE_REG: u64 = 1 << 8;
pub const ACCESS_FS_MAKE_SOCK: u64 = 1 << 9;
pub const ACCESS_FS_MAKE_FIFO: u64 = 1 << 10;
pub const ACCESS_FS_MAKE_BLOCK: u64 = 1 << 11;
pub const ACCESS_FS_MAKE_SYM: u64 = 1 << 12;
pub const ACCESS_FS_REFER: u64 = 1 << 13;
pub const ACCESS_FS_TRUNCATE: u64 = 1 << 14;
pub const ACCESS_FS_IOCTL_DEV: u64 = 1 << 15;

pub const ACCESS_NET_BIND_TCP: u64 = 1 << 0;
pub const ACCESS_NET_CONNECT_TCP: u64 = 1 << 1;

#[repr(C)]
struct RulesetAttr {
    handled_access_fs: u64,
    handled_access_net: u64,
}

#[repr(C, packed)]
struct PathBeneathAttr {
    allowed_access: u64,
    parent_fd: i32,
}

pub fn handled_fs_mask(abi: u32) -> u64 {
    if abi == 0 {
        return 0;
    }
    let mut mask = (1u64 << 13) - 1;
    if abi >= 2 {
        mask |= ACCESS_FS_REFER;
    }
    if abi >= 3 {
        mask |= ACCESS_FS_TRUNCATE;
    }
    if abi >= 5 {
        mask |= ACCESS_FS_IOCTL_DEV;
    }
    mask
}

pub fn handled_net_mask(abi: u32) -> u64 {
    if abi >= 4 {
        ACCESS_NET_BIND_TCP | ACCESS_NET_CONNECT_TCP
    } else {
        0
    }
}

pub fn read_execute_rights(_abi: u32) -> u64 {
    ACCESS_FS_EXECUTE | ACCESS_FS_READ_FILE | ACCESS_FS_READ_DIR
}

pub fn read_rights(_abi: u32) -> u64 {
    ACCESS_FS_READ_FILE | ACCESS_FS_READ_DIR
}

pub fn scratch_rights(abi: u32) -> u64 {
    data_rights(abi)
}

/// Rights for host-owned writable roots (module state/cache): read, write, create, remove and
/// rename regular files/directories, with no execute and no special-file creation.
pub fn writable_rights(abi: u32) -> u64 {
    data_rights(abi)
}

/// Command-mode writable-root rights additionally allow executing helper programs stored under a
/// granted writable root. The mount and Landlock rules still confine them to the private root.
pub fn writable_command_rights(abi: u32) -> u64 {
    data_rights(abi) | ACCESS_FS_EXECUTE
}

fn data_rights(abi: u32) -> u64 {
    let mut rights = ACCESS_FS_READ_FILE
        | ACCESS_FS_READ_DIR
        | ACCESS_FS_WRITE_FILE
        | ACCESS_FS_REMOVE_DIR
        | ACCESS_FS_REMOVE_FILE
        | ACCESS_FS_MAKE_DIR
        | ACCESS_FS_MAKE_REG;
    if abi >= 2 {
        rights |= ACCESS_FS_REFER;
    }
    if abi >= 3 {
        rights |= ACCESS_FS_TRUNCATE;
    }
    rights
}

pub fn device_rights(abi: u32, writable: bool) -> u64 {
    let mut rights = ACCESS_FS_READ_FILE;
    if writable {
        rights |= ACCESS_FS_WRITE_FILE;
    }
    if abi >= 5 {
        rights |= ACCESS_FS_IOCTL_DEV;
    }
    rights
}

/// Queries the host Landlock ABI without creating a ruleset. Returns the raw errno on failure.
pub fn abi() -> Result<u32, i32> {
    let result = unsafe {
        sys::sys6(
            sys::SYS_LANDLOCK_CREATE_RULESET,
            0,
            0,
            LANDLOCK_CREATE_RULESET_VERSION as i64,
            0,
            0,
            0,
        )
    };
    if result < 0 {
        Err((-result) as i32)
    } else if result == 0 {
        Err(0)
    } else {
        Ok(result as u32)
    }
}

pub fn check_abi(minimum: u32) -> Result<u32, Refusal> {
    let observed = abi().map_err(|errno| {
        Refusal::unavailable(
            "landlock_unavailable",
            format!("landlock syscall unavailable (errno {errno})"),
        )
    })?;
    if observed < minimum {
        return Err(Refusal::unavailable(
            "landlock_abi_unsupported",
            format!("observed ABI {observed}, requires {minimum}"),
        ));
    }
    Ok(observed)
}

pub struct Ruleset {
    fd: i32,
    pub abi: u32,
}

impl Ruleset {
    pub fn create(abi: u32) -> Result<Self, Refusal> {
        let attr = RulesetAttr {
            handled_access_fs: handled_fs_mask(abi),
            handled_access_net: handled_net_mask(abi),
        };
        // Kernels before ABI 4 do not know handled_access_net; pass the shorter structure then.
        let size = if abi >= 4 { 16i64 } else { 8i64 };
        let result = unsafe {
            sys::sys6(
                sys::SYS_LANDLOCK_CREATE_RULESET,
                (&attr as *const RulesetAttr) as usize as i64,
                size,
                0,
                0,
                0,
                0,
            )
        };
        if result < 0 {
            return Err(Refusal::unavailable(
                "landlock_unavailable",
                format!("landlock_create_ruleset failed (errno {})", (-result) as i32),
            ));
        }
        Ok(Self {
            fd: result as i32,
            abi,
        })
    }

    pub fn add_path(&self, path: &str, allowed_access: u64) -> Result<(), Refusal> {
        let path_c = std::ffi::CString::new(path).map_err(|_| {
            Refusal::unavailable("control_apply_failed", "landlock path contains NUL")
        })?;
        let fd = unsafe {
            sys::open(path_c.as_ptr(), O_PATH | O_CLOEXEC | O_NOFOLLOW, 0)
        };
        if fd < 0 {
            return Err(Refusal::unavailable(
                "landlock_unavailable",
                format!(
                    "landlock path cannot be opened (errno {}, path {path})",
                    sys::last_errno()
                ),
            ));
        }
        let attr = PathBeneathAttr {
            allowed_access,
            parent_fd: fd,
        };
        let result = unsafe {
            sys::sys6(
                sys::SYS_LANDLOCK_ADD_RULE,
                self.fd as i64,
                LANDLOCK_RULE_PATH_BENEATH as i64,
                (&attr as *const PathBeneathAttr) as usize as i64,
                0,
                0,
                0,
            )
        };
        unsafe {
            sys::close(fd);
        }
        if result < 0 {
            return Err(Refusal::unavailable(
                "landlock_unavailable",
                format!("landlock_add_rule failed (errno {})", (-result) as i32),
            ));
        }
        Ok(())
    }

    pub fn restrict_self(&self) -> Result<(), Refusal> {
        let result = unsafe {
            sys::sys6(
                sys::SYS_LANDLOCK_RESTRICT_SELF,
                self.fd as i64,
                0,
                0,
                0,
                0,
                0,
            )
        };
        if result < 0 {
            return Err(Refusal::unavailable(
                "landlock_unavailable",
                format!("landlock_restrict_self failed (errno {})", (-result) as i32),
            ));
        }
        Ok(())
    }
}

impl Drop for Ruleset {
    fn drop(&mut self) {
        unsafe {
            sys::close(self.fd);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn abi_masks_are_version_bounded_and_monotonic() {
        assert_eq!(handled_fs_mask(0), 0);
        assert_eq!(handled_fs_mask(1), (1 << 13) - 1);
        assert_eq!(handled_fs_mask(2), handled_fs_mask(1) | ACCESS_FS_REFER);
        assert_eq!(handled_fs_mask(3), handled_fs_mask(2) | ACCESS_FS_TRUNCATE);
        assert_eq!(handled_fs_mask(4), handled_fs_mask(3));
        assert_eq!(handled_fs_mask(5), handled_fs_mask(4) | ACCESS_FS_IOCTL_DEV);
        assert!(handled_fs_mask(6) >= handled_fs_mask(5));

        assert_eq!(handled_net_mask(3), 0);
        assert_eq!(
            handled_net_mask(4),
            ACCESS_NET_BIND_TCP | ACCESS_NET_CONNECT_TCP
        );
    }

    #[test]
    fn allowed_rights_are_subsets_of_handled_rights() {
        for abi in 1..=6 {
            let handled = handled_fs_mask(abi);
            assert_eq!(read_execute_rights(abi) & !handled, 0);
            assert_eq!(read_rights(abi) & !handled, 0);
            assert_eq!(scratch_rights(abi) & !handled, 0);
            assert_eq!(writable_rights(abi) & !handled, 0);
            assert_eq!(writable_command_rights(abi) & !handled, 0);
            assert_eq!(device_rights(abi, true) & !handled, 0);
        }
        assert_eq!(
            read_execute_rights(4) & ACCESS_FS_WRITE_FILE,
            0
        );
        assert_eq!(scratch_rights(4) & ACCESS_FS_EXECUTE, 0);
        assert_eq!(writable_rights(4) & ACCESS_FS_EXECUTE, 0);
        assert_eq!(
            writable_command_rights(4) & ACCESS_FS_EXECUTE,
            ACCESS_FS_EXECUTE
        );
        assert_eq!(
            writable_command_rights(4) & ACCESS_FS_MAKE_SYM,
            0
        );
        assert_eq!(writable_rights(4) & ACCESS_FS_MAKE_CHAR, 0);
        assert_eq!(writable_rights(4) & ACCESS_FS_MAKE_BLOCK, 0);
        assert_eq!(writable_rights(4) & ACCESS_FS_MAKE_SOCK, 0);
        assert_eq!(writable_rights(4) & ACCESS_FS_MAKE_FIFO, 0);
        assert_eq!(writable_rights(4) & ACCESS_FS_MAKE_SYM, 0);
        assert_eq!(
            writable_rights(4),
            ACCESS_FS_READ_FILE
                | ACCESS_FS_READ_DIR
                | ACCESS_FS_WRITE_FILE
                | ACCESS_FS_REMOVE_DIR
                | ACCESS_FS_REMOVE_FILE
                | ACCESS_FS_MAKE_DIR
                | ACCESS_FS_MAKE_REG
                | ACCESS_FS_REFER
                | ACCESS_FS_TRUNCATE
        );
        assert_eq!(device_rights(3, true) & ACCESS_FS_IOCTL_DEV, 0);
        assert_eq!(device_rights(5, true) & ACCESS_FS_IOCTL_DEV, ACCESS_FS_IOCTL_DEV);
    }
}
