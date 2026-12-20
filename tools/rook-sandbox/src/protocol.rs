//! Stable helper refusal protocol. The helper writes one bounded line to stderr and exits with
//! `REFUSAL_EXIT_CODE` for every failure before it execs the worker. Nothing here is guest output.

use std::io::Write;

pub const REFUSAL_EXIT_CODE: i32 = 125;
pub const REFUSAL_PREFIX: &str = "rook-sandbox-refusal ";

pub const CODE_UNAVAILABLE: &str = "sandbox.unavailable";
pub const CODE_PROFILE_INVALID: &str = "sandbox.profile.invalid";
pub const CODE_PLAN_EXECUTABLE: &str = "sandbox.plan.executable";
pub const CODE_PLAN_ROOT: &str = "sandbox.plan.root";
pub const CODE_PLAN_RUNTIME: &str = "sandbox.plan.runtime";
pub const CODE_PLAN_ENVIRONMENT: &str = "sandbox.plan.environment";
pub const CODE_PLAN_INVALID: &str = "sandbox.plan.invalid";

pub const MAX_DETAIL_BYTES: usize = 512;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Refusal {
    pub code: &'static str,
    pub reason: &'static str,
    pub detail: String,
}

impl Refusal {
    pub fn unavailable(reason: &'static str, detail: impl Into<String>) -> Self {
        Self {
            code: CODE_UNAVAILABLE,
            reason,
            detail: detail.into(),
        }
    }

    pub fn profile(reason: &'static str, detail: impl Into<String>) -> Self {
        Self {
            code: CODE_PROFILE_INVALID,
            reason,
            detail: detail.into(),
        }
    }

    pub fn executable(detail: impl Into<String>) -> Self {
        Self {
            code: CODE_PLAN_EXECUTABLE,
            reason: "executable_invalid",
            detail: detail.into(),
        }
    }

    pub fn root(detail: impl Into<String>) -> Self {
        Self {
            code: CODE_PLAN_ROOT,
            reason: "read_only_root_invalid",
            detail: detail.into(),
        }
    }

    pub fn writable_root(detail: impl Into<String>) -> Self {
        Self {
            code: CODE_PLAN_ROOT,
            reason: "writable_root_invalid",
            detail: detail.into(),
        }
    }

    pub fn runtime(detail: impl Into<String>) -> Self {
        Self {
            code: CODE_PLAN_RUNTIME,
            reason: "private_runtime_invalid",
            detail: detail.into(),
        }
    }

    pub fn environment(reason: &'static str, detail: impl Into<String>) -> Self {
        Self {
            code: CODE_PLAN_ENVIRONMENT,
            reason,
            detail: detail.into(),
        }
    }

    pub fn invalid_request(detail: impl Into<String>) -> Self {
        Self {
            code: CODE_PLAN_INVALID,
            reason: "helper_invalid_request",
            detail: detail.into(),
        }
    }

    pub fn line(&self) -> String {
        format!(
            "{}{} {} {}",
            REFUSAL_PREFIX,
            self.code,
            self.reason,
            sanitize_detail(&self.detail)
        )
    }
}

fn sanitize_detail(detail: &str) -> String {
    let mut out = String::new();
    for ch in detail.chars() {
        let replacement = if ch < ' ' || ch == '\u{7f}' {
            ' '
        } else {
            ch
        };
        if out.len() + replacement.len_utf8() > MAX_DETAIL_BYTES {
            break;
        }
        out.push(replacement);
    }
    out.trim().to_string()
}

pub fn write_refusal(refusal: &Refusal) {
    let line = format!("{}\n", refusal.line());
    let bytes = line.as_bytes();
    let mut written = 0usize;
    while written < bytes.len() {
        match unsafe { crate::sys::write(crate::sys::STDERR_FD, bytes[written..].as_ptr(), bytes.len() - written) } {
            n if n > 0 => written += n as usize,
            _ => break,
        }
    }
}

pub fn write_refusal_with<W: Write>(writer: &mut W, refusal: &Refusal) -> std::io::Result<()> {
    writeln!(writer, "{}", refusal.line())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn refusal_line_is_bounded_and_single_line() {
        let mut refusal = Refusal::unavailable("control_apply_failed", "line1\nline2\r\u{7f}");
        refusal.detail.push_str(&"x".repeat(2048));
        let line = refusal.line();
        assert!(line.starts_with("rook-sandbox-refusal sandbox.unavailable control_apply_failed "));
        assert!(!line.contains('\n'));
        assert!(!line.contains('\r'));
        assert!(line.len() <= REFUSAL_PREFIX.len() + 128 + 1 + MAX_DETAIL_BYTES);
    }

    #[test]
    fn refusal_codes_match_reason_helpers() {
        assert_eq!(Refusal::executable("x").line().split(' ').nth(1), Some(CODE_PLAN_EXECUTABLE));
        assert_eq!(Refusal::invalid_request("x").line().split(' ').nth(1), Some(CODE_PLAN_INVALID));
        assert_eq!(
            Refusal::writable_root("x").line().split(' ').nth(1),
            Some(CODE_PLAN_ROOT)
        );
        assert_eq!(Refusal::writable_root("x").reason, "writable_root_invalid");
        let mut sink = Vec::new();
        write_refusal_with(&mut sink, &Refusal::root("x")).unwrap();
    }
}
