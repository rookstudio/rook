//! Bounded launch request decoder and pure shape validator. The line format is hex-encoded
//! UTF-8 for every string so no field can smuggle delimiters, control characters or ambiguous
//! quoting; integers are strict decimal digits. Both the managed executor and this helper enforce
//! the same closed shape, and all bounds are checked before any useful allocation or syscall.

use crate::protocol::*;
use std::io::Read;

pub const REQUEST_VERSION: &str = "1";
pub const MAX_REQUEST_BYTES: usize = 512 * 1024;
pub const MAX_LINE_BYTES: usize = 16 * 1024;
pub const MAX_PATH_LENGTH: usize = 4096;
pub const MAX_ROOT_COUNT: usize = 64;
pub const MAX_ENVIRONMENT_COUNT: usize = 32;
pub const MAX_ENVIRONMENT_KEY_LENGTH: usize = 256;
pub const MAX_ENVIRONMENT_VALUE_LENGTH: usize = 8192;
pub const MAX_CONTROLLER_COUNT: usize = 16;
pub const MAX_CONTROLLER_LENGTH: usize = 32;
pub const MAX_ARGUMENT_COUNT: usize = 128;
pub const MAX_ARGUMENT_LENGTH: usize = 4096;

pub const PROFILE_ID: &str = "linux-x64-managed";
pub const PROFILE_VERSION: u32 = 1;
pub const MINIMUM_KERNEL_MAJOR: u32 = 5;
pub const MINIMUM_KERNEL_MINOR: u32 = 13;

const KIB: u64 = 1024;
const MIB: u64 = 1024 * KIB;
const GIB: u64 = 1024 * MIB;
const MAX_MEMORY_BYTES: u64 = 16 * GIB;
const MAX_SWAP_BYTES: u64 = 16 * GIB;
const MAX_SCRATCH_BYTES: u64 = 64 * GIB;
const MAX_CPU_MILLICORES: u64 = 64_000;
const MAX_PIDS: u64 = 65_536;
const MAX_FILE_DESCRIPTORS: u64 = 1_048_576;
const MAX_OUTPUT_BYTES: u64 = 64 * MIB;
const MAX_WALL_TIME_MILLIS: u64 = 24 * 60 * 60 * 1000;
const MAX_LANDLOCK_ABI: u32 = 64;

const FORBIDDEN_ROOTS: &[&str] = &["/", "/proc", "/sys", "/dev", "/run", "/var/run", "/tmp"];
const FORBIDDEN_SUBTREES: &[&str] = &["/proc", "/sys", "/dev", "/run", "/var/run"];

const ENV_ENABLE_DIAGNOSTICS: &str = "DOTNET_EnableDiagnostics";
const ENV_NO_LOGO: &str = "DOTNET_NOLOGO";
const ENV_ROOT: &str = "DOTNET_ROOT";
const ENV_LANG: &str = "LANG";
const ENV_PATH: &str = "PATH";
const ENV_TMPDIR: &str = "TMPDIR";

const FORBIDDEN_COMMAND_ENV: &[&str] = &[
    "CORECLR_ENABLE_PROFILING",
    "CORECLR_PROFILER",
    "CORECLR_PROFILER_PATH",
    "CORECLR_PROFILER_PATH_32",
    "CORECLR_PROFILER_PATH_64",
    "DOTNET_ADDITIONAL_DEPS",
    "DOTNET_SHARED_STORE",
    "DOTNET_STARTUP_HOOKS",
    "DOTNET_STARTUP_HOOK",
    "DOTNET_PROFILER",
    "DOTNET_PROFILER_PATH",
    "DOTNET_DBGENABLEMINIDUMP",
    "COMPLUS_DBGENABLEMINIDUMP",
    "DOTNET_DBGMINIDUMPNAME",
    "COMPLUS_DBGMINIDUMPNAME",
    "DOTNET_DBGMINIDUMPTYPE",
    "COMPLUS_DBGMINIDUMPTYPE",
    "DOTNET_DIAGNOSTICPORTS",
    "DOTNET_DEFAULTDIAGNOSTICPORTSUSPEND",
    "DOTNET_WAITFORDEBUGGER",
    "COMPLUS_ENABLEDIAGNOSTICS",
    "DOTNET_ENABLECRASHREPORT",
    "DOTNET_ENABLEEVENTPIPE",
    "COREHOST_TRACE",
    "COREHOST_TRACEFILE",
    "COREHOST_TRACE_VERBOSITY",
    "LD_PRELOAD",
    "LD_LIBRARY_PATH",
    "LD_AUDIT",
    "LD_DEBUG",
    "LD_PROFILE",
    "GCONV_PATH",
    "LOCPATH",
    "HOSTALIASES",
    "DYLD_INSERT_LIBRARIES",
    "DYLD_LIBRARY_PATH",
    "DYLD_FRAMEWORK_PATH",
    "DYLD_FALLBACK_LIBRARY_PATH",
    "DYLD_FALLBACK_FRAMEWORK_PATH",
    "JAVA_TOOL_OPTIONS",
    "_JAVA_OPTIONS",
    "JDK_JAVA_OPTIONS",
    "CLASSPATH",
    "PYTHONPATH",
    "PYTHONSTARTUP",
    "PYTHONHOME",
    "PYTHONINSPECT",
    "NODE_OPTIONS",
    "NODE_PATH",
    "RUBYOPT",
    "RUBYLIB",
    "PERL5OPT",
    "PERL5LIB",
    "BASH_ENV",
    "ENV",
    "ZDOTDIR",
    "SHELLOPTS",
    "BASHOPTS",
    "PROMPT_COMMAND",
    "PS4",
];

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SandboxMode {
    Worker,
    Command,
}

const FORBIDDEN_ENV: &[&str] = &[
    "DOTNET_STARTUP_HOOKS",
    "DOTNET_STARTUP_HOOK",
    "DOTNET_PROFILER",
    "DOTNET_PROFILER_PATH",
    "CORECLR_ENABLE_PROFILING",
    "CORECLR_PROFILER",
    "CORECLR_PROFILER_PATH",
    "DOTNET_DbgEnableMiniDump",
    "COMPlus_DbgEnableMiniDump",
    "DOTNET_DbgMiniDumpName",
    "COMPlus_DbgMiniDumpName",
    "DOTNET_DbgMiniDumpType",
    "COMPlus_DbgMiniDumpType",
    "DOTNET_DiagnosticPorts",
    "DOTNET_DefaultDiagnosticPortSuspend",
    "DOTNET_WaitForDebugger",
    "COMPlus_EnableDiagnostics",
    "DOTNET_EnableCrashReport",
    "DOTNET_EnableEventPipe",
    "COREHOST_TRACE",
    "COREHOST_TRACEFILE",
    "COREHOST_TRACE_VERBOSITY",
];

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Profile {
    pub id: String,
    pub version: u32,
    pub minimum_landlock_abi: u32,
    pub required_controllers: Vec<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Limits {
    pub memory_bytes: u64,
    pub swap_bytes: u64,
    pub cpu_millicores: u64,
    pub pids: u64,
    pub scratch_bytes: u64,
    pub file_descriptors: u64,
    pub output_bytes: u64,
    pub wall_time_millis: u64,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SandboxPlan {
    pub profile: Profile,
    pub limits: Limits,
    pub mode: SandboxMode,
    pub executable: String,
    pub arguments: Vec<String>,
    pub working_directory: Option<String>,
    pub private_runtime_root: String,
    pub read_only_roots: Vec<String>,
    pub writable_roots: Vec<String>,
    pub environment: Vec<(String, String)>,
    pub cgroup_parent: String,
}

struct Decoded {
    profile_id: Option<String>,
    profile_version: Option<u32>,
    minimum_landlock_abi: Option<u32>,
    controllers: Vec<String>,
    memory_bytes: Option<u64>,
    swap_bytes: Option<u64>,
    cpu_millicores: Option<u64>,
    pids: Option<u64>,
    scratch_bytes: Option<u64>,
    file_descriptors: Option<u64>,
    output_bytes: Option<u64>,
    wall_time_millis: Option<u64>,
    mode: Option<SandboxMode>,
    executable: Option<String>,
    arguments: Vec<String>,
    working_directory: Option<String>,
    private_runtime_root: Option<String>,
    read_only_roots: Vec<String>,
    writable_roots: Vec<String>,
    environment: Vec<(String, String)>,
    cgroup_parent: Option<String>,
}

fn set_once<T>(slot: &mut Option<T>, value: T, name: &str) -> Result<(), Refusal> {
    if slot.is_some() {
        return Err(Refusal::invalid_request(format!("duplicate field '{name}'")));
    }
    *slot = Some(value);
    Ok(())
}

fn set_once_hex(slot: &mut Option<String>, value: &str, name: &str) -> Result<(), Refusal> {
    set_once(slot, decode_hex_string(value, name)?, name)
}

fn set_once_decimal_u64(slot: &mut Option<u64>, value: &str, name: &str) -> Result<(), Refusal> {
    set_once(slot, parse_decimal_u64(value, name)?, name)
}

fn set_once_decimal_u32(slot: &mut Option<u32>, value: &str, name: &str) -> Result<(), Refusal> {
    let parsed = parse_decimal_u64(value, name)?;
    let converted = u32::try_from(parsed)
        .map_err(|_| Refusal::invalid_request(format!("field '{name}' is out of range")))?;
    set_once(slot, converted, name)
}

pub fn parse(input: &[u8]) -> Result<SandboxPlan, Refusal> {
    Ok(decode(input)?.validate()?)
}

/// Reads one bounded launch request from `reader`, stopping exactly after the newline that ends
/// the `cgroup-parent` field line. Bytes after that line stay unread in `reader`, so the same
/// stdin descriptor can carry the worker's framed channel without closing the pipe.
pub fn read_bounded_request<R: Read>(reader: &mut R) -> Result<Vec<u8>, Refusal> {
    let mut input = Vec::new();
    let mut line_start = 0usize;
    loop {
        let mut byte = [0u8; 1];
        let read = reader
            .read(&mut byte)
            .map_err(|_| Refusal::invalid_request("request cannot be read from stdin"))?;
        if read == 0 {
            return Err(Refusal::invalid_request(
                "request ended before the cgroup-parent line",
            ));
        }
        if input.len() >= MAX_REQUEST_BYTES {
            return Err(Refusal::invalid_request(
                "request exceeds the bounded input size",
            ));
        }
        input.push(byte[0]);
        if byte[0] == b'\n' {
            let terminates = {
                let line = &input[line_start..input.len() - 1];
                if line.len() > MAX_LINE_BYTES {
                    return Err(Refusal::invalid_request(
                        "request line exceeds the bounded size",
                    ));
                }
                line.split(|value| *value == b' ').next().unwrap_or(&[]) == b"cgroup-parent"
            };
            if terminates {
                return Ok(input);
            }
            line_start = input.len();
        } else if input.len() - line_start > MAX_LINE_BYTES {
            return Err(Refusal::invalid_request(
                "request line exceeds the bounded size",
            ));
        }
    }
}

fn decode(input: &[u8]) -> Result<Decoded, Refusal> {
    if input.is_empty() {
        return Err(Refusal::invalid_request("request is empty"));
    }
    if input.len() > MAX_REQUEST_BYTES {
        return Err(Refusal::invalid_request("request exceeds the bounded input size"));
    }
    if input.iter().any(|byte| *byte == b'\r' || *byte == 0) {
        return Err(Refusal::invalid_request("request contains an invalid byte"));
    }
    let text = std::str::from_utf8(input)
        .map_err(|_| Refusal::invalid_request("request is not valid UTF-8"))?;
    let body = text
        .strip_suffix('\n')
        .ok_or_else(|| Refusal::invalid_request("request must end with a newline"))?;
    let mut lines = body.split('\n');
    let header = lines
        .next()
        .ok_or_else(|| Refusal::invalid_request("request header is missing"))?;
    if header != "rook-sandbox-request 1" || REQUEST_VERSION != "1" {
        return Err(Refusal::invalid_request("unsupported request header or version"));
    }

    let mut decoded = Decoded {
        profile_id: None,
        profile_version: None,
        minimum_landlock_abi: None,
        controllers: Vec::new(),
        memory_bytes: None,
        swap_bytes: None,
        cpu_millicores: None,
        pids: None,
        scratch_bytes: None,
        file_descriptors: None,
        output_bytes: None,
        wall_time_millis: None,
        mode: None,
        executable: None,
        arguments: Vec::new(),
        working_directory: None,
        private_runtime_root: None,
        read_only_roots: Vec::new(),
        writable_roots: Vec::new(),
        environment: Vec::new(),
        cgroup_parent: None,
    };

    for line in lines {
        if line.is_empty() {
            return Err(Refusal::invalid_request("request contains an empty line"));
        }
        if line.len() > MAX_LINE_BYTES {
            return Err(Refusal::invalid_request("request line exceeds the bounded size"));
        }
        let mut parts = line.split(' ');
        let key = parts
            .next()
            .ok_or_else(|| Refusal::invalid_request("request line has no field name"))?;
        let args: Vec<&str> = parts.collect();
        match key {
            "profile-id" => {
                expect_args(&args, 1, key)?;
                set_once_hex(&mut decoded.profile_id, args[0], key)?;
            }
            "profile-version" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u32(&mut decoded.profile_version, args[0], key)?;
            }
            "minimum-landlock-abi" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u32(&mut decoded.minimum_landlock_abi, args[0], key)?;
            }
            "controller" => {
                expect_args(&args, 1, key)?;
                if decoded.controllers.len() >= MAX_CONTROLLER_COUNT {
                    return Err(Refusal::invalid_request("too many cgroup controllers"));
                }
                decoded.controllers.push(decode_hex_string(args[0], key)?);
            }
            "memory-bytes" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u64(&mut decoded.memory_bytes, args[0], key)?;
            }
            "swap-bytes" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u64(&mut decoded.swap_bytes, args[0], key)?;
            }
            "cpu-millicores" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u64(&mut decoded.cpu_millicores, args[0], key)?;
            }
            "pids" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u64(&mut decoded.pids, args[0], key)?;
            }
            "scratch-bytes" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u64(&mut decoded.scratch_bytes, args[0], key)?;
            }
            "file-descriptors" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u64(&mut decoded.file_descriptors, args[0], key)?;
            }
            "output-bytes" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u64(&mut decoded.output_bytes, args[0], key)?;
            }
            "wall-time-millis" => {
                expect_args(&args, 1, key)?;
                set_once_decimal_u64(&mut decoded.wall_time_millis, args[0], key)?;
            }
            "mode" => {
                expect_args(&args, 1, key)?;
                let value = decode_hex_string(args[0], key)?;
                let parsed = match value.as_str() {
                    "worker" => SandboxMode::Worker,
                    "command" => SandboxMode::Command,
                    _ => {
                        return Err(Refusal::invalid_request(
                            "mode must be 'worker' or 'command'",
                        ))
                    }
                };
                set_once(&mut decoded.mode, parsed, key)?;
            }
            "executable" => {
                expect_args(&args, 1, key)?;
                set_once_hex(&mut decoded.executable, args[0], key)?;
            }
            "argument" => {
                expect_args(&args, 1, key)?;
                if decoded.arguments.len() >= MAX_ARGUMENT_COUNT {
                    return Err(Refusal::invalid_request("too many command arguments"));
                }
                decoded.arguments.push(decode_hex_string(args[0], key)?);
            }
            "working-directory" => {
                expect_args(&args, 1, key)?;
                set_once_hex(&mut decoded.working_directory, args[0], key)?;
            }
            "private-runtime-root" => {
                expect_args(&args, 1, key)?;
                set_once_hex(&mut decoded.private_runtime_root, args[0], key)?;
            }
            "read-only-root" => {
                expect_args(&args, 1, key)?;
                if decoded.read_only_roots.len() >= MAX_ROOT_COUNT {
                    return Err(Refusal::invalid_request("too many read-only roots"));
                }
                decoded
                    .read_only_roots
                    .push(decode_hex_string(args[0], key)?);
            }
            "writable-root" => {
                expect_args(&args, 1, key)?;
                if decoded.writable_roots.len() >= MAX_ROOT_COUNT {
                    return Err(Refusal::invalid_request("too many writable roots"));
                }
                decoded
                    .writable_roots
                    .push(decode_hex_string(args[0], key)?);
            }
            "environment" => {
                expect_args(&args, 2, key)?;
                if decoded.environment.len() >= MAX_ENVIRONMENT_COUNT {
                    return Err(Refusal::invalid_request("too many environment variables"));
                }
                let env_key = decode_hex_string(args[0], key)?;
                let env_value = decode_hex_string(args[1], key)?;
                decoded.environment.push((env_key, env_value));
            }
            "cgroup-parent" => {
                expect_args(&args, 1, key)?;
                set_once_hex(&mut decoded.cgroup_parent, args[0], key)?;
            }
            _ => {
                return Err(Refusal::invalid_request("request contains an unknown field"));
            }
        }
    }

    Ok(decoded)
}

fn expect_args(args: &[&str], expected: usize, key: &str) -> Result<(), Refusal> {
    if args.len() != expected {
        return Err(Refusal::invalid_request(format!(
            "field '{key}' has the wrong number of values"
        )));
    }
    Ok(())
}

fn parse_decimal_u64(value: &str, name: &str) -> Result<u64, Refusal> {
    if value.is_empty() || value.len() > 20 || !value.bytes().all(|byte| byte.is_ascii_digit()) {
        return Err(Refusal::invalid_request(format!(
            "field '{name}' is not a bounded decimal integer"
        )));
    }
    value
        .parse::<u64>()
        .map_err(|_| Refusal::invalid_request(format!("field '{name}' is out of range")))
}

fn decode_hex_string(value: &str, name: &str) -> Result<String, Refusal> {
    let bytes = decode_hex(value, name)?;
    String::from_utf8(bytes)
        .map_err(|_| Refusal::invalid_request(format!("field '{name}' is not valid UTF-8")))
}

fn decode_hex(value: &str, name: &str) -> Result<Vec<u8>, Refusal> {
    if value.len() % 2 != 0 || value.len() > MAX_LINE_BYTES {
        return Err(Refusal::invalid_request(format!(
            "field '{name}' has invalid hex length"
        )));
    }
    let mut out = Vec::with_capacity(value.len() / 2);
    let bytes = value.as_bytes();
    let mut index = 0;
    while index < bytes.len() {
        let high = hex_digit(bytes[index])
            .ok_or_else(|| Refusal::invalid_request(format!("field '{name}' has invalid hex")))?;
        let low = hex_digit(bytes[index + 1])
            .ok_or_else(|| Refusal::invalid_request(format!("field '{name}' has invalid hex")))?;
        out.push((high << 4) | low);
        index += 2;
    }
    Ok(out)
}

fn hex_digit(byte: u8) -> Option<u8> {
    match byte {
        b'0'..=b'9' => Some(byte - b'0'),
        b'a'..=b'f' => Some(byte - b'a' + 10),
        b'A'..=b'F' => Some(byte - b'A' + 10),
        _ => None,
    }
}

impl Decoded {
    fn validate(self) -> Result<SandboxPlan, Refusal> {
        let profile_id = self
            .profile_id
            .ok_or_else(|| Refusal::invalid_request("missing field 'profile-id'"))?;
        let profile_version = self
            .profile_version
            .ok_or_else(|| Refusal::invalid_request("missing field 'profile-version'"))?;
        let minimum_landlock_abi = self
            .minimum_landlock_abi
            .ok_or_else(|| Refusal::invalid_request("missing field 'minimum-landlock-abi'"))?;
        let executable = self
            .executable
            .ok_or_else(|| Refusal::invalid_request("missing field 'executable'"))?;
        let private_runtime_root = self
            .private_runtime_root
            .ok_or_else(|| Refusal::invalid_request("missing field 'private-runtime-root'"))?;
        let cgroup_parent = self
            .cgroup_parent
            .ok_or_else(|| Refusal::invalid_request("missing field 'cgroup-parent'"))?;
        let mode = self.mode.unwrap_or(SandboxMode::Worker);
        if mode == SandboxMode::Worker
            && (!self.arguments.is_empty() || self.working_directory.is_some())
        {
            return Err(Refusal::invalid_request(
                "command fields are only allowed in command mode",
            ));
        }
        for argument in &self.arguments {
            if argument.len() > MAX_ARGUMENT_LENGTH {
                return Err(Refusal::invalid_request(
                    "command argument exceeds the bounded size",
                ));
            }
            if argument.chars().any(|ch| ch == '\0' || is_control_char(ch)) {
                return Err(Refusal::invalid_request(
                    "command argument contains an invalid character",
                ));
            }
        }

        if profile_id != PROFILE_ID {
            return Err(Refusal::profile("profile_unsupported", "unsupported profile id"));
        }
        if profile_version != PROFILE_VERSION {
            return Err(Refusal::profile(
                "profile_unsupported",
                "unsupported profile version",
            ));
        }
        if minimum_landlock_abi == 0 || minimum_landlock_abi > MAX_LANDLOCK_ABI {
            return Err(Refusal::profile(
                "profile_unsupported",
                "minimum landlock ABI is out of range",
            ));
        }
        if self.controllers.is_empty() {
            return Err(Refusal::profile(
                "profile_unsupported",
                "required cgroup controllers are missing",
            ));
        }
        let mut seen_controllers = std::collections::BTreeSet::new();
        for controller in &self.controllers {
            if !is_safe_controller_token(controller) {
                return Err(Refusal::profile(
                    "profile_unsupported",
                    "invalid cgroup controller name",
                ));
            }
            if !seen_controllers.insert(controller.as_str()) {
                return Err(Refusal::profile(
                    "profile_unsupported",
                    "duplicate cgroup controller name",
                ));
            }
        }

        let limits = Limits {
            memory_bytes: self
                .memory_bytes
                .ok_or_else(|| Refusal::invalid_request("missing field 'memory-bytes'"))?,
            swap_bytes: self
                .swap_bytes
                .ok_or_else(|| Refusal::invalid_request("missing field 'swap-bytes'"))?,
            cpu_millicores: self
                .cpu_millicores
                .ok_or_else(|| Refusal::invalid_request("missing field 'cpu-millicores'"))?,
            pids: self
                .pids
                .ok_or_else(|| Refusal::invalid_request("missing field 'pids'"))?,
            scratch_bytes: self
                .scratch_bytes
                .ok_or_else(|| Refusal::invalid_request("missing field 'scratch-bytes'"))?,
            file_descriptors: self
                .file_descriptors
                .ok_or_else(|| Refusal::invalid_request("missing field 'file-descriptors'"))?,
            output_bytes: self
                .output_bytes
                .ok_or_else(|| Refusal::invalid_request("missing field 'output-bytes'"))?,
            wall_time_millis: self
                .wall_time_millis
                .ok_or_else(|| Refusal::invalid_request("missing field 'wall-time-millis'"))?,
        };
        validate_limits(&limits)?;

        if !is_canonical_absolute_path(&executable) {
            return Err(Refusal::executable(
                "executable must be a canonical absolute path",
            ));
        }
        if mode == SandboxMode::Command && is_forbidden_root(&executable) {
            return Err(Refusal::executable(
                "executable must not be a host-system root",
            ));
        }
        if !is_canonical_absolute_path(&private_runtime_root) ||
            is_forbidden_root(&private_runtime_root)
        {
            return Err(Refusal::runtime(
                "private runtime root must be a non-host-system canonical absolute path",
            ));
        }
        if self.read_only_roots.is_empty() {
            return Err(Refusal::root("at least one read-only root is required"));
        }
        let mut seen_roots = std::collections::BTreeSet::new();
        for root in &self.read_only_roots {
            if !is_canonical_absolute_path(root) || is_forbidden_root(root) {
                return Err(Refusal::root(
                    "read-only root must be a non-host-system canonical absolute path",
                ));
            }
            if !seen_roots.insert(root.as_str()) {
                return Err(Refusal::root("duplicate read-only root"));
            }
        }
        if !self
            .read_only_roots
            .iter()
            .any(|root| is_same_or_within(root, &private_runtime_root))
        {
            return Err(Refusal::runtime(
                "private runtime root must be inside a read-only root",
            ));
        }
        let mut seen_writable_roots = std::collections::BTreeSet::new();
        for root in &self.writable_roots {
            if !is_canonical_absolute_path(root) || is_forbidden_root(root) {
                return Err(Refusal::writable_root(
                    "writable root must be a non-host-system canonical absolute path",
                ));
            }
            if !seen_writable_roots.insert(root.as_str()) {
                return Err(Refusal::writable_root("duplicate writable root"));
            }
            if is_same_or_within(&private_runtime_root, root) {
                return Err(Refusal::writable_root(
                    "writable root must not be inside the private runtime root",
                ));
            }
            if self.read_only_roots.iter().any(|read_only| {
                is_same_or_within(read_only, root) || is_same_or_within(root, read_only)
            }) {
                return Err(Refusal::writable_root(
                    "writable root overlaps a read-only root",
                ));
            }
        }
        if mode == SandboxMode::Worker {
            if !is_same_or_within(&private_runtime_root, &executable) {
                return Err(Refusal::executable(
                    "executable must be inside the private runtime root",
                ));
            }
        } else {
            let executable_in_roots = self
                .read_only_roots
                .iter()
                .chain(self.writable_roots.iter())
                .any(|root| is_same_or_within(root, &executable));
            if !executable_in_roots {
                return Err(Refusal::executable(
                    "executable must be inside a declared read-only or writable root",
                ));
            }
        }
        if let Some(working_directory) = &self.working_directory {
            if !is_canonical_absolute_path(working_directory)
                || is_forbidden_root(working_directory)
            {
                return Err(Refusal::invalid_request(
                    "working directory must be a non-host-system canonical absolute path",
                ));
            }
            let inside = self
                .read_only_roots
                .iter()
                .chain(self.writable_roots.iter())
                .any(|root| is_same_or_within(root, working_directory));
            if !inside {
                return Err(Refusal::invalid_request(
                    "working directory must be inside a declared mounted root",
                ));
            }
        }
        validate_environment(&self.environment, &private_runtime_root, mode)?;
        if !is_valid_cgroup_parent(&cgroup_parent) {
            return Err(Refusal::unavailable(
                "cgroup_delegation_unavailable",
                "delegated cgroup v2 path is not a safe /sys/fs/cgroup path",
            ));
        }

        Ok(SandboxPlan {
            profile: Profile {
                id: profile_id,
                version: profile_version,
                minimum_landlock_abi,
                required_controllers: self.controllers,
            },
            limits,
            mode,
            executable,
            arguments: self.arguments,
            working_directory: self.working_directory,
            private_runtime_root,
            read_only_roots: self.read_only_roots,
            writable_roots: self.writable_roots,
            environment: self.environment,
            cgroup_parent,
        })
    }
}

fn validate_limits(limits: &Limits) -> Result<(), Refusal> {
    if limits.memory_bytes == 0 || limits.memory_bytes > MAX_MEMORY_BYTES {
        return Err(Refusal::profile(
            "profile_limits_invalid",
            "memory limit is out of range",
        ));
    }
    if limits.swap_bytes > MAX_SWAP_BYTES {
        return Err(Refusal::profile(
            "profile_limits_invalid",
            "swap limit is out of range",
        ));
    }
    if limits.cpu_millicores == 0 || limits.cpu_millicores > MAX_CPU_MILLICORES {
        return Err(Refusal::profile(
            "profile_limits_invalid",
            "CPU limit is out of range",
        ));
    }
    if limits.pids == 0 || limits.pids > MAX_PIDS {
        return Err(Refusal::profile(
            "profile_limits_invalid",
            "pids limit is out of range",
        ));
    }
    if limits.scratch_bytes == 0 || limits.scratch_bytes > MAX_SCRATCH_BYTES {
        return Err(Refusal::profile(
            "profile_limits_invalid",
            "scratch limit is out of range",
        ));
    }
    if limits.file_descriptors == 0 || limits.file_descriptors > MAX_FILE_DESCRIPTORS {
        return Err(Refusal::profile(
            "profile_limits_invalid",
            "file descriptor limit is out of range",
        ));
    }
    if limits.output_bytes == 0 || limits.output_bytes > MAX_OUTPUT_BYTES {
        return Err(Refusal::profile(
            "profile_limits_invalid",
            "output limit is out of range",
        ));
    }
    if limits.wall_time_millis == 0 || limits.wall_time_millis > MAX_WALL_TIME_MILLIS {
        return Err(Refusal::profile(
            "profile_limits_invalid",
            "wall time limit is out of range",
        ));
    }
    Ok(())
}

fn validate_environment(
    environment: &[(String, String)],
    runtime_root: &str,
    mode: SandboxMode,
) -> Result<(), Refusal> {
    match mode {
        SandboxMode::Worker => validate_worker_environment(environment, runtime_root),
        SandboxMode::Command => validate_command_environment(environment, runtime_root),
    }
}

fn validate_worker_environment(
    environment: &[(String, String)],
    runtime_root: &str,
) -> Result<(), Refusal> {
    if environment.len() > MAX_ENVIRONMENT_COUNT {
        return Err(Refusal::environment(
            "environment_not_minimal",
            "too many environment variables",
        ));
    }
    let mut exact: Vec<(&str, &str)> = Vec::new();
    for (key, value) in environment {
        if key.is_empty() || key.len() > MAX_ENVIRONMENT_KEY_LENGTH {
            return Err(Refusal::environment(
                "environment_not_minimal",
                "environment variable name is invalid",
            ));
        }
        if key.contains('\0') || key.contains('=') || key.chars().any(is_control_char) {
            return Err(Refusal::environment(
                "environment_unsafe",
                "environment variable name contains an invalid character",
            ));
        }
        if value.chars().any(is_control_char) || value.len() > MAX_ENVIRONMENT_VALUE_LENGTH {
            return Err(Refusal::environment(
                "environment_unsafe",
                "environment variable value is invalid",
            ));
        }
        if FORBIDDEN_ENV
            .iter()
            .any(|forbidden| forbidden.eq_ignore_ascii_case(key))
        {
            return Err(Refusal::environment(
                "environment_unsafe",
                "forbidden diagnostics, hook or profiler variable is present",
            ));
        }
        if !matches!(
            key.as_str(),
            ENV_ENABLE_DIAGNOSTICS | ENV_NO_LOGO | ENV_ROOT | ENV_LANG | ENV_PATH
        ) {
            let bytes = key.as_bytes();
            let is_runtime_variable = bytes.len() >= 7
                && (bytes[..7].eq_ignore_ascii_case(b"DOTNET_")
                    || bytes[..7].eq_ignore_ascii_case(b"COMPlus_")
                    || bytes[..7].eq_ignore_ascii_case(b"CORECLR_"));
            return Err(Refusal::environment(
                if is_runtime_variable {
                    "environment_unsafe"
                } else {
                    "environment_not_minimal"
                },
                if is_runtime_variable {
                    "unexpected runtime environment variable"
                } else {
                    "unexpected environment variable"
                },
            ));
        }
        if exact.iter().any(|(existing, _)| *existing == key.as_str()) {
            return Err(Refusal::environment(
                "environment_unsafe",
                "duplicate environment variable",
            ));
        }
        exact.push((key.as_str(), value.as_str()));
    }

    let find = |name: &str| -> Option<&str> {
        exact
            .iter()
            .find(|(key, _)| *key == name)
            .map(|(_, value)| *value)
    };
    if find(ENV_ENABLE_DIAGNOSTICS) != Some("0") {
        return Err(Refusal::environment(
            "diagnostics_not_disabled",
            "DOTNET_EnableDiagnostics must be 0",
        ));
    }
    if find(ENV_NO_LOGO) != Some("1") {
        return Err(Refusal::environment(
            "environment_not_minimal",
            "DOTNET_NOLOGO must be 1",
        ));
    }
    if find(ENV_LANG) != Some("C") {
        return Err(Refusal::environment(
            "environment_not_minimal",
            "LANG must be C",
        ));
    }
    let path = find(ENV_PATH)
        .ok_or_else(|| Refusal::environment("environment_not_minimal", "PATH is missing"))?;
    if !is_absolute_path_list(path) {
        return Err(Refusal::environment(
            "environment_not_minimal",
            "PATH must be a colon-separated list of canonical absolute paths",
        ));
    }
    let root = find(ENV_ROOT).ok_or_else(|| {
        Refusal::environment("environment_runtime_mismatch", "DOTNET_ROOT is missing")
    })?;
    if root != runtime_root {
        return Err(Refusal::environment(
            "environment_runtime_mismatch",
            "DOTNET_ROOT must equal the private runtime root",
        ));
    }
    Ok(())
}

fn validate_command_environment(
    environment: &[(String, String)],
    runtime_root: &str,
) -> Result<(), Refusal> {
    if environment.len() > MAX_ENVIRONMENT_COUNT {
        return Err(Refusal::environment(
            "environment_not_minimal",
            "too many environment variables",
        ));
    }
    let mut exact: Vec<(&str, &str)> = Vec::new();
    for (key, value) in environment {
        if key.is_empty() || key.len() > MAX_ENVIRONMENT_KEY_LENGTH {
            return Err(Refusal::environment(
                "environment_not_minimal",
                "environment variable name is invalid",
            ));
        }
        if key.contains('\0') || key.contains('=') || key.chars().any(is_control_char) {
            return Err(Refusal::environment(
                "environment_unsafe",
                "environment variable name contains an invalid character",
            ));
        }
        if value.chars().any(is_control_char) || value.len() > MAX_ENVIRONMENT_VALUE_LENGTH {
            return Err(Refusal::environment(
                "environment_unsafe",
                "environment variable value is invalid",
            ));
        }
        if is_forbidden_command_env(key) {
            return Err(Refusal::environment(
                "environment_unsafe",
                "forbidden injection or runtime variable is present",
            ));
        }
        if exact.iter().any(|(existing, _)| *existing == key.as_str()) {
            return Err(Refusal::environment(
                "environment_unsafe",
                "duplicate environment variable",
            ));
        }
        exact.push((key.as_str(), value.as_str()));
    }

    let find = |name: &str| -> Option<&str> {
        exact
            .iter()
            .find(|(key, _)| *key == name)
            .map(|(_, value)| *value)
    };
    let path = find(ENV_PATH)
        .ok_or_else(|| Refusal::environment("environment_not_minimal", "PATH is missing"))?;
    if !is_absolute_path_list(path) {
        return Err(Refusal::environment(
            "environment_not_minimal",
            "PATH must be a colon-separated list of canonical absolute paths",
        ));
    }
    let tmpdir = find(ENV_TMPDIR).ok_or_else(|| {
        Refusal::environment("environment_not_minimal", "TMPDIR is missing")
    })?;
    if !is_canonical_absolute_path(tmpdir) {
        return Err(Refusal::environment(
            "environment_not_minimal",
            "TMPDIR must be a canonical absolute path",
        ));
    }
    let lang = find(ENV_LANG)
        .ok_or_else(|| Refusal::environment("environment_not_minimal", "LANG is missing"))?;
    if lang.is_empty() {
        return Err(Refusal::environment(
            "environment_not_minimal",
            "LANG must not be empty",
        ));
    }
    if let Some(enable) = find(ENV_ENABLE_DIAGNOSTICS) {
        if enable != "0" {
            return Err(Refusal::environment(
                "diagnostics_not_disabled",
                "DOTNET_EnableDiagnostics must be 0",
            ));
        }
    }
    if let Some(no_logo) = find(ENV_NO_LOGO) {
        if no_logo != "1" {
            return Err(Refusal::environment(
                "environment_not_minimal",
                "DOTNET_NOLOGO must be 1",
            ));
        }
    }
    if let Some(root) = find(ENV_ROOT) {
        if root != runtime_root {
            return Err(Refusal::environment(
                "environment_runtime_mismatch",
                "DOTNET_ROOT must equal the private runtime root",
            ));
        }
    }
    Ok(())
}

fn is_forbidden_command_env(key: &str) -> bool {
    let upper = key.to_ascii_uppercase();
    if FORBIDDEN_COMMAND_ENV.iter().any(|forbidden| *forbidden == upper.as_str())
        || upper.starts_with("LD_")
        || upper.starts_with("DYLD_")
        || upper.starts_with("CORECLR_")
        || upper.starts_with("COMPLUS_")
        || upper.starts_with("COREHOST_")
        || upper.starts_with("PYTHON")
        || upper.starts_with("NODE_")
        || upper.starts_with("RUBY")
        || upper.starts_with("PERL")
    {
        return true;
    }
    if upper.starts_with("DOTNET_") {
        return key != ENV_ENABLE_DIAGNOSTICS && key != ENV_NO_LOGO && key != ENV_ROOT;
    }
    false
}

fn is_control_char(ch: char) -> bool {
    ch < ' ' || ch == '\u{7f}'
}

fn is_safe_controller_token(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= MAX_CONTROLLER_LENGTH
        && value
            .bytes()
            .all(|byte| byte.is_ascii_lowercase() || byte.is_ascii_digit() || byte == b'_')
}

fn is_forbidden_root(path: &str) -> bool {
    FORBIDDEN_ROOTS.iter().any(|root| *root == path)
        || FORBIDDEN_SUBTREES
            .iter()
            .any(|root| is_same_or_within(root, path))
}

pub fn is_canonical_absolute_path(path: &str) -> bool {
    if path.is_empty() || path.len() > MAX_PATH_LENGTH || !path.starts_with('/') {
        return false;
    }
    if path.chars().any(|ch| ch == '\0' || is_control_char(ch)) {
        return false;
    }
    if path == "/" {
        return true;
    }
    if path.ends_with('/') {
        return false;
    }
    for segment in path[1..].split('/') {
        if segment.is_empty() || segment == "." || segment == ".." {
            return false;
        }
    }
    true
}

pub fn is_same_or_within(parent: &str, child: &str) -> bool {
    if parent == child {
        return true;
    }
    if parent == "/" {
        return child.starts_with('/');
    }
    child.len() > parent.len()
        && child.starts_with(parent)
        && child.as_bytes()[parent.len()] == b'/'
}

fn is_absolute_path_list(value: &str) -> bool {
    if value.is_empty() {
        return false;
    }
    value
        .split(':')
        .all(|segment| !segment.is_empty() && is_canonical_absolute_path(segment))
}

pub fn is_valid_cgroup_parent(path: &str) -> bool {
    if !is_canonical_absolute_path(path) {
        return false;
    }
    path == "/sys/fs/cgroup" || path.starts_with("/sys/fs/cgroup/")
}

/// Checks host filesystem facts needed by the confinement setup. Kept separate from the pure
/// request shape so unit tests exercise validation without touching host controls.
pub fn validate_host_paths(plan: &SandboxPlan) -> Result<(), Refusal> {
    use std::os::unix::fs::PermissionsExt;

    for root in &plan.read_only_roots {
        require_directory(root)
            .map_err(|detail| Refusal::root(detail))?;
    }
    for root in &plan.writable_roots {
        require_directory(root)
            .map_err(|detail| Refusal::writable_root(detail))?;
    }
    require_directory(&plan.private_runtime_root)
        .map_err(|detail| Refusal::runtime(detail))?;

    let executable_meta = std::fs::symlink_metadata(&plan.executable)
        .map_err(|_| Refusal::executable("executable cannot be inspected"))?;
    if executable_meta.file_type().is_symlink() {
        return Err(Refusal::executable("executable must not be a symlink"));
    }
    require_no_symlink_components(&plan.executable)
        .map_err(|detail| Refusal::executable(format!("executable {detail}")))?;
    if !executable_meta.file_type().is_file() {
        return Err(Refusal::executable("executable is not a regular file"));
    }
    if executable_meta.permissions().mode() & 0o111 == 0 {
        return Err(Refusal::executable("executable is not executable"));
    }
    if let Some(working_directory) = &plan.working_directory {
        require_directory(working_directory).map_err(|detail| {
            Refusal::invalid_request(format!("working directory {detail}"))
        })?;
    }

    let cgroup_meta = std::fs::symlink_metadata(&plan.cgroup_parent)
        .map_err(|_| Refusal::unavailable("cgroup_delegation_unavailable", "cgroup path cannot be inspected"))?;
    if cgroup_meta.file_type().is_symlink() || !cgroup_meta.file_type().is_dir() {
        return Err(Refusal::unavailable(
            "cgroup_delegation_unavailable",
            "delegated cgroup path is not a directory",
        ));
    }
    Ok(())
}

fn require_directory(path: &str) -> Result<(), &'static str> {
    require_no_symlink_components(path)?;
    let meta = std::fs::symlink_metadata(path)
        .map_err(|_| "directory cannot be inspected")?;
    if meta.file_type().is_symlink() {
        return Err("directory must not be a symlink");
    }
    if !meta.file_type().is_dir() {
        return Err("path is not a directory");
    }
    Ok(())
}

/// Rejects a symlink at any component of an absolute host path. Final-component
/// `O_NOFOLLOW` checks alone leave a parent-directory swap able to redirect a later mount or
/// Landlock rule; walking the canonical path keeps every host root free of link indirection.
fn require_no_symlink_components(path: &str) -> Result<(), &'static str> {
    if path == "/" {
        return Ok(());
    }
    let mut current = String::new();
    for segment in path.split('/').skip(1) {
        current.push('/');
        current.push_str(segment);
        let meta = std::fs::symlink_metadata(&current)
            .map_err(|_| "path component cannot be inspected")?;
        if meta.file_type().is_symlink() {
            return Err("path must not contain a symlink component");
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hex(value: &str) -> String {
        value
            .as_bytes()
            .iter()
            .map(|byte| format!("{:02X}", byte))
            .collect()
    }

    fn valid_lines() -> Vec<String> {
        vec![
            "rook-sandbox-request 1".to_string(),
            format!("profile-id {}", hex(PROFILE_ID)),
            "profile-version 1".to_string(),
            "minimum-landlock-abi 4".to_string(),
            format!("controller {}", hex("cpu")),
            format!("controller {}", hex("memory")),
            format!("controller {}", hex("pids")),
            format!("memory-bytes {}", 256u64 * 1024 * 1024),
            "swap-bytes 0".to_string(),
            "cpu-millicores 1000".to_string(),
            "pids 64".to_string(),
            format!("scratch-bytes {}", 32u64 * 1024 * 1024),
            "file-descriptors 64".to_string(),
            format!("output-bytes {}", 1024u64 * 1024),
            "wall-time-millis 30000".to_string(),
            format!("executable {}", hex("/opt/rook/runtime/worker")),
            format!("private-runtime-root {}", hex("/opt/rook/runtime")),
            format!("read-only-root {}", hex("/opt/rook/runtime")),
            format!("read-only-root {}", hex("/opt/rook/package")),
            format!("environment {} {}", hex(ENV_LANG), hex("C")),
            format!(
                "environment {} {}",
                hex(ENV_ENABLE_DIAGNOSTICS),
                hex("0")
            ),
            format!("environment {} {}", hex(ENV_NO_LOGO), hex("1")),
            format!("environment {} {}", hex(ENV_PATH), hex("/usr/bin:/bin")),
            format!(
                "environment {} {}",
                hex(ENV_ROOT),
                hex("/opt/rook/runtime")
            ),
            format!("cgroup-parent {}", hex("/sys/fs/cgroup/user.slice/test")),
        ]
    }

    fn input_from(lines: &[String]) -> Vec<u8> {
        let mut text = lines.join("\n");
        text.push('\n');
        text.into_bytes()
    }

    fn command_lines() -> Vec<String> {
        let mut lines = valid_lines();
        let cgroup = lines.pop().expect("cgroup line");
        lines.retain(|line| !line.starts_with("executable "));
        lines.push(format!("mode {}", hex("command")));
        lines.push(format!("executable {}", hex("/opt/rook/state/tool")));
        lines.push(format!("argument {}", hex("--flag")));
        lines.push(format!("argument {}", hex("value with space")));
        lines.push(format!(
            "working-directory {}",
            hex("/opt/rook/state/work")
        ));
        lines.push(format!("writable-root {}", hex("/opt/rook/state")));
        lines.push(format!("environment {} {}", hex("TMPDIR"), hex("/tmp")));
        lines.push(cgroup);
        lines
    }

    fn refuse(lines: &[String]) -> Refusal {
        parse(&input_from(lines)).expect_err("request should be refused")
    }

    fn replace(lines: &[String], prefix: &str, replacement: String) -> Vec<String> {
        let mut out = Vec::new();
        let mut replaced = false;
        for line in lines {
            if !replaced && line.starts_with(prefix) {
                out.push(replacement.clone());
                replaced = true;
            } else {
                out.push(line.clone());
            }
        }
        assert!(replaced, "line prefix {prefix} not present");
        out
    }

    #[test]
    fn valid_request_parses_into_deterministic_plan() {
        let plan = parse(&input_from(&valid_lines())).expect("valid request");
        assert_eq!(plan.profile.id, PROFILE_ID);
        assert_eq!(plan.profile.version, 1);
        assert_eq!(plan.profile.minimum_landlock_abi, 4);
        assert_eq!(plan.profile.required_controllers, vec!["cpu", "memory", "pids"]);
        assert_eq!(plan.limits.memory_bytes, 256 * 1024 * 1024);
        assert_eq!(plan.limits.wall_time_millis, 30_000);
        assert_eq!(plan.executable, "/opt/rook/runtime/worker");
        assert_eq!(plan.private_runtime_root, "/opt/rook/runtime");
        assert_eq!(plan.read_only_roots.len(), 2);
        assert!(plan.writable_roots.is_empty());
        assert_eq!(plan.environment.len(), 5);
        assert_eq!(plan.cgroup_parent, "/sys/fs/cgroup/user.slice/test");
    }

    #[test]
    fn writable_root_lines_parse_and_follow_root_rules() {
        let base = valid_lines();
        let with_root = |path: &str| -> Vec<String> {
            let mut lines = base.clone();
            lines.insert(
                lines.len() - 1,
                format!("writable-root {}", hex(path)),
            );
            lines
        };

        let plan = parse(&input_from(&with_root("/opt/rook/state")))
            .expect("valid writable root");
        assert_eq!(plan.writable_roots, vec!["/opt/rook/state"]);

        for path in [
            "relative/state",
            "/opt/rook/state/../cache",
            "/opt/rook/state/",
            "/proc",
            "/sys/fs/cgroup",
            "/dev/shm",
            "/run/user/1000",
            "/tmp",
            "/opt/rook/runtime",
            "/opt/rook/runtime/state",
            "/opt/rook/package",
            "/opt/rook/package/state",
            "/opt",
        ] {
            let refusal = refuse(&with_root(path));
            assert_eq!(refusal.code, CODE_PLAN_ROOT, "{path}");
            assert_eq!(refusal.reason, "writable_root_invalid", "{path}");
        }

        let duplicate = {
            let mut lines = with_root("/opt/rook/state");
            lines.insert(
                lines.len() - 1,
                format!("writable-root {}", hex("/opt/rook/state")),
            );
            lines
        };
        assert_eq!(refuse(&duplicate).reason, "writable_root_invalid");

        let too_many = {
            let mut lines = base.clone();
            lines.retain(|line| !line.starts_with("cgroup-parent "));
            for index in 0..=MAX_ROOT_COUNT {
                lines.push(format!(
                    "writable-root {}",
                    hex(&format!("/opt/rook/state{index}"))
                ));
            }
            lines.push(format!("cgroup-parent {}", hex("/sys/fs/cgroup/user.slice/test")));
            lines
        };
        assert_eq!(refuse(&too_many).reason, "helper_invalid_request");
    }

    #[test]
    fn valid_command_request_parses_mode_arguments_working_directory_and_env() {
        let plan = parse(&input_from(&command_lines())).expect("valid command request");
        assert_eq!(plan.mode, SandboxMode::Command);
        assert_eq!(plan.executable, "/opt/rook/state/tool");
        assert_eq!(plan.arguments, vec!["--flag", "value with space"]);
        assert_eq!(plan.working_directory.as_deref(), Some("/opt/rook/state/work"));
        assert_eq!(plan.writable_roots, vec!["/opt/rook/state"]);
    }

    #[test]
    fn worker_request_rejects_command_fields_and_explicit_worker_mode_stays_valid() {
        let with_argument = {
            let mut lines = valid_lines();
            let cgroup = lines.pop().expect("cgroup");
            lines.push(format!("argument {}", hex("--flag")));
            lines.push(cgroup);
            lines
        };
        assert_eq!(refuse(&with_argument).reason, "helper_invalid_request");

        let with_working_directory = {
            let mut lines = valid_lines();
            let cgroup = lines.pop().expect("cgroup");
            lines.push(format!(
                "working-directory {}",
                hex("/opt/rook/runtime/work")
            ));
            lines.push(cgroup);
            lines
        };
        assert_eq!(refuse(&with_working_directory).reason, "helper_invalid_request");

        let explicit_worker = {
            let mut lines = valid_lines();
            let cgroup = lines.pop().expect("cgroup");
            lines.push(format!("mode {}", hex("worker")));
            lines.push(cgroup);
            lines
        };
        let plan = parse(&input_from(&explicit_worker)).expect("worker mode");
        assert_eq!(plan.mode, SandboxMode::Worker);
        assert!(plan.arguments.is_empty());
        assert!(plan.working_directory.is_none());

        let unknown_mode = {
            let mut lines = command_lines();
            let index = lines
                .iter()
                .position(|line| line.starts_with("mode "))
                .expect("mode line");
            lines[index] = format!("mode {}", hex("shell"));
            lines
        };
        assert_eq!(refuse(&unknown_mode).reason, "helper_invalid_request");
    }

    #[test]
    fn command_executable_and_working_directory_must_stay_inside_declared_roots() {
        let outside_executable = replace(
            &command_lines(),
            "executable ",
            format!("executable {}", hex("/opt/rook/other/tool")),
        );
        assert_eq!(refuse(&outside_executable).code, CODE_PLAN_EXECUTABLE);
        assert_eq!(refuse(&outside_executable).reason, "executable_invalid");

        let forbidden_executable = replace(
            &command_lines(),
            "executable ",
            format!("executable {}", hex("/proc/tool")),
        );
        assert_eq!(refuse(&forbidden_executable).code, CODE_PLAN_EXECUTABLE);

        let outside_working_directory = replace(
            &command_lines(),
            "working-directory ",
            format!("working-directory {}", hex("/opt/rook/other/work")),
        );
        assert_eq!(refuse(&outside_working_directory).reason, "helper_invalid_request");

        let relative_working_directory = replace(
            &command_lines(),
            "working-directory ",
            format!("working-directory {}", hex("state/work")),
        );
        assert_eq!(refuse(&relative_working_directory).reason, "helper_invalid_request");
    }

    #[test]
    fn command_environment_rejects_dangerous_injection_keys_case_insensitively() {
        for key in [
            "LD_PRELOAD",
            "ld_preload",
            "DOTNET_STARTUP_HOOKS",
            "DotNet_Startup_Hooks",
            "corEClR_profiler",
            "JAVA_TOOL_OPTIONS",
            "java_tool_options",
            "BASH_ENV",
            "bash_env",
            "dotnet_root",
        ] {
            let lines = {
                let mut lines = command_lines();
                let cgroup = lines.pop().expect("cgroup");
                lines.push(format!("environment {} {}", hex(key), hex("/x")));
                lines.push(cgroup);
                lines
            };
            assert_eq!(refuse(&lines).reason, "environment_unsafe", "{key}");
        }

        let safe_tool = {
            let mut lines = command_lines();
            let cgroup = lines.pop().expect("cgroup");
            lines.push(format!("environment {} {}", hex("JAVA_HOME"), hex("/usr/lib/jvm")));
            lines.push(cgroup);
            lines
        };
        let plan = parse(&input_from(&safe_tool)).expect("safe tool variable");
        assert!(plan
            .environment
            .iter()
            .any(|(key, value)| key == "JAVA_HOME" && value == "/usr/lib/jvm"));
    }

    #[test]
    fn command_environment_requires_path_tmpdir_lang_and_bounded_runtime_values() {
        let without = |needle: &str| -> Vec<String> {
            let lines = command_lines();
            let mut out = Vec::new();
            let mut removed = false;
            for line in lines {
                if !removed && line.starts_with(needle) {
                    removed = true;
                    continue;
                }
                out.push(line);
            }
            assert!(removed, "{needle} not present");
            out
        };
        assert_eq!(refuse(&without(&format!("environment {}", hex("TMPDIR")))).reason, "environment_not_minimal");
        assert_eq!(refuse(&without(&format!("environment {}", hex("PATH")))).reason, "environment_not_minimal");
        assert_eq!(refuse(&without(&format!("environment {}", hex("LANG")))).reason, "environment_not_minimal");

        let relative_tmp = replace(
            &command_lines(),
            &format!("environment {}", hex("TMPDIR")),
            format!("environment {} {}", hex("TMPDIR"), hex("tmp")),
        );
        assert_eq!(refuse(&relative_tmp).reason, "environment_not_minimal");

        let bad_diag = replace(
            &command_lines(),
            &format!("environment {}", hex("DOTNET_EnableDiagnostics")),
            format!(
                "environment {} {}",
                hex("DOTNET_EnableDiagnostics"),
                hex("1")
            ),
        );
        assert_eq!(refuse(&bad_diag).reason, "diagnostics_not_disabled");

        let bad_root = replace(
            &command_lines(),
            &format!("environment {}", hex("DOTNET_ROOT")),
            format!("environment {} {}", hex("DOTNET_ROOT"), hex("/elsewhere")),
        );
        assert_eq!(refuse(&bad_root).reason, "environment_runtime_mismatch");
    }

    #[test]
    fn command_argument_bounds_and_characters_are_enforced() {
        let too_long = {
            let mut lines = command_lines();
            let cgroup = lines.pop().expect("cgroup");
            lines.push(format!(
                "argument {}",
                hex(&"a".repeat(MAX_ARGUMENT_LENGTH + 1))
            ));
            lines.push(cgroup);
            lines
        };
        // The hex-encoded line itself exceeds the line bound before the argument length check.
        assert_eq!(refuse(&too_long).reason, "helper_invalid_request");

        let too_many = {
            let mut lines = command_lines();
            let cgroup = lines.pop().expect("cgroup");
            for index in 0..=MAX_ARGUMENT_COUNT {
                lines.push(format!("argument {}", hex(&format!("arg-{index}"))));
            }
            lines.push(cgroup);
            lines
        };
        assert_eq!(refuse(&too_many).reason, "helper_invalid_request");

        let control = {
            let mut lines = command_lines();
            let cgroup = lines.pop().expect("cgroup");
            lines.push(format!("argument {}", hex("bad\narg")));
            lines.push(cgroup);
            lines
        };
        assert_eq!(refuse(&control).reason, "helper_invalid_request");
    }

    #[test]
    fn bounded_request_reader_stops_at_cgroup_parent_and_preserves_trailing_channel_bytes() {
        let request = input_from(&valid_lines());
        let trailing = b"\x00\x00\x00\x05hello";
        let mut combined = request.clone();
        combined.extend_from_slice(trailing);
        let mut cursor = std::io::Cursor::new(combined);

        let read = read_bounded_request(&mut cursor).expect("bounded request");
        assert_eq!(read, request);
        assert_eq!(cursor.position() as usize, request.len());
        let remaining = &cursor.get_ref()[cursor.position() as usize..];
        assert_eq!(remaining, trailing);

        let plan = parse(&read).expect("parsed request");
        assert_eq!(plan.cgroup_parent, "/sys/fs/cgroup/user.slice/test");

        let mut with_trailing_line = request.clone();
        with_trailing_line.extend_from_slice(b"profile-version 1\n");
        assert_eq!(parse(&with_trailing_line).unwrap_err().code, CODE_PLAN_INVALID);
    }

    #[test]
    fn bounded_request_reader_rejects_missing_malformed_and_oversized_boundaries() {
        let request = input_from(&valid_lines());

        let mut missing_cgroup = valid_lines();
        missing_cgroup.retain(|line| !line.starts_with("cgroup-parent "));
        let mut cursor = std::io::Cursor::new(input_from(&missing_cgroup));
        let error = read_bounded_request(&mut cursor).expect_err("missing terminator");
        assert_eq!(error.reason, "helper_invalid_request");

        let mut no_newline = request.clone();
        no_newline.pop();
        let mut cursor = std::io::Cursor::new(no_newline);
        assert_eq!(
            read_bounded_request(&mut cursor)
                .expect_err("unterminated terminator")
                .reason,
            "helper_invalid_request"
        );

        let malformed_end = replace(
            &valid_lines(),
            "cgroup-parent ",
            "cgroup-parent ZZ".to_string(),
        );
        let mut cursor = std::io::Cursor::new(input_from(&malformed_end));
        let framed = read_bounded_request(&mut cursor).expect("line ends the request");
        assert_eq!(parse(&framed).unwrap_err().reason, "helper_invalid_request");

        let mut extra_args = valid_lines();
        extra_args.pop();
        extra_args.push(format!(
            "cgroup-parent {} {}",
            hex("/sys/fs/cgroup/user.slice/test"),
            hex("/tmp")
        ));
        let mut cursor = std::io::Cursor::new(input_from(&extra_args));
        let framed = read_bounded_request(&mut cursor).expect("line ends the request");
        assert_eq!(parse(&framed).unwrap_err().reason, "helper_invalid_request");

        let mut oversized = valid_lines();
        oversized.retain(|line| !line.starts_with("cgroup-parent "));
        let mut bytes = input_from(&oversized);
        bytes.resize(MAX_REQUEST_BYTES + 64, b'x');
        let mut cursor = std::io::Cursor::new(bytes);
        assert_eq!(
            read_bounded_request(&mut cursor)
                .expect_err("oversized request")
                .reason,
            "helper_invalid_request"
        );

        let mut long_line = b"rook-sandbox-request 1\n".to_vec();
        long_line.resize(MAX_LINE_BYTES + 2, b'x');
        let mut cursor = std::io::Cursor::new(long_line);
        assert_eq!(
            read_bounded_request(&mut cursor)
                .expect_err("oversized line")
                .reason,
            "helper_invalid_request"
        );
    }

    #[test]
    fn exact_request_boundary_keeps_frames_for_worker_stdin() {
        let request = input_from(&valid_lines());
        let frame_prefix = [0u8, 0, 0, 4, b'{', b'}', b' ', b' '];
        let mut stdin_bytes = request.clone();
        stdin_bytes.extend_from_slice(&frame_prefix);
        let mut reader = std::io::Cursor::new(stdin_bytes);
        let parsed_request = read_bounded_request(&mut reader).expect("request");
        assert_eq!(parsed_request, request);
        let mut remaining = Vec::new();
        std::io::Read::read_to_end(&mut reader, &mut remaining).expect("remaining read");
        assert_eq!(remaining, frame_prefix);
    }

    #[test]
    fn bounded_input_and_framing_rules_fail_closed() {
        assert_eq!(refuse(&[valid_lines()[0].clone()]).code, CODE_PLAN_INVALID);
        let mut oversized = vec![b' '; MAX_REQUEST_BYTES + 1];
        oversized[0] = b'x';
        assert_eq!(parse(&oversized).unwrap_err().code, CODE_PLAN_INVALID);
        let mut no_newline = input_from(&valid_lines());
        no_newline.pop();
        assert_eq!(parse(&no_newline).unwrap_err().code, CODE_PLAN_INVALID);
        let mut with_cr = input_from(&valid_lines());
        with_cr[0] = b'\r';
        assert_eq!(parse(&with_cr).unwrap_err().code, CODE_PLAN_INVALID);

        let bad_header = {
            let mut lines = valid_lines();
            lines[0] = "rook-sandbox-request 2".to_string();
            lines
        };
        assert_eq!(refuse(&bad_header).reason, "helper_invalid_request");

        let unknown = {
            let mut lines = valid_lines();
            lines.push("unknown A".to_string());
            lines
        };
        assert_eq!(refuse(&unknown).reason, "helper_invalid_request");

        let duplicate = {
            let mut lines = valid_lines();
            lines.push("profile-version 1".to_string());
            lines
        };
        assert_eq!(refuse(&duplicate).reason, "helper_invalid_request");

        let bad_hex = replace(
            &valid_lines(),
            "executable ",
            "executable ZZZ".to_string(),
        );
        assert_eq!(refuse(&bad_hex).reason, "helper_invalid_request");

        let missing = valid_lines()
            .into_iter()
            .filter(|line| !line.starts_with("cgroup-parent "))
            .collect::<Vec<_>>();
        assert_eq!(refuse(&missing).reason, "helper_invalid_request");

        let extra_arg = replace(
            &valid_lines(),
            "pids ",
            "pids 64 64".to_string(),
        );
        assert_eq!(refuse(&extra_arg).reason, "helper_invalid_request");
    }

    #[test]
    fn profile_and_controller_rules_match_host_profile() {
        let wrong_id = replace(
            &valid_lines(),
            "profile-id ",
            format!("profile-id {}", hex("other")),
        );
        assert_eq!(refuse(&wrong_id).code, CODE_PROFILE_INVALID);
        assert_eq!(refuse(&wrong_id).reason, "profile_unsupported");

        let wrong_version = replace(
            &valid_lines(),
            "profile-version ",
            "profile-version 2".to_string(),
        );
        assert_eq!(refuse(&wrong_version).reason, "profile_unsupported");

        let wrong_abi =
            replace(&valid_lines(), "minimum-landlock-abi ", "minimum-landlock-abi 0".to_string());
        assert_eq!(refuse(&wrong_abi).reason, "profile_unsupported");

        let bad_controller = replace(
            &valid_lines(),
            "controller ",
            format!("controller {}", hex("CPU")),
        );
        assert_eq!(refuse(&bad_controller).reason, "profile_unsupported");

        let duplicate_controller = {
            let mut lines = valid_lines();
            lines.push(format!("controller {}", hex("cpu")));
            lines
        };
        assert_eq!(refuse(&duplicate_controller).reason, "profile_unsupported");

        let no_controllers = valid_lines()
            .into_iter()
            .filter(|line| !line.starts_with("controller "))
            .collect::<Vec<_>>();
        assert_eq!(refuse(&no_controllers).reason, "profile_unsupported");
    }

    #[test]
    fn limit_rules_reject_zero_and_over_maximum() {
        let cases = [
            ("memory-bytes ", "0"),
            ("memory-bytes ", "17179869185"),
            ("swap-bytes ", "17179869185"),
            ("cpu-millicores ", "0"),
            ("cpu-millicores ", "64001"),
            ("pids ", "0"),
            ("pids ", "65537"),
            ("scratch-bytes ", "0"),
            ("scratch-bytes ", "68719476737"),
            ("file-descriptors ", "0"),
            ("file-descriptors ", "1048577"),
            ("output-bytes ", "0"),
            ("output-bytes ", "67108865"),
            ("wall-time-millis ", "0"),
            ("wall-time-millis ", "86400001"),
        ];
        for (prefix, value) in cases {
            let lines = replace(
                &valid_lines(),
                prefix,
                format!("{prefix}{value}"),
            );
            let refusal = refuse(&lines);
            assert_eq!(refusal.code, CODE_PROFILE_INVALID, "{prefix}{value}");
            assert_eq!(refusal.reason, "profile_limits_invalid", "{prefix}{value}");
        }
    }

    #[test]
    fn path_rules_reject_escapes_forbidden_roots_and_mismatches() {
        let lines = valid_lines();

        let relative = replace(
            &lines,
            "executable ",
            format!("executable {}", hex("runtime/worker")),
        );
        assert_eq!(refuse(&relative).code, CODE_PLAN_EXECUTABLE);

        let dotdot = replace(
            &lines,
            "read-only-root ",
            format!("read-only-root {}", hex("/opt/rook/package/../runtime")),
        );
        assert_eq!(refuse(&dotdot).code, CODE_PLAN_ROOT);

        let outside = replace(
            &lines,
            "executable ",
            format!("executable {}", hex("/opt/other/worker")),
        );
        assert_eq!(refuse(&outside).code, CODE_PLAN_EXECUTABLE);

        let forbidden_root = replace(
            &lines,
            "read-only-root ",
            format!("read-only-root {}", hex("/proc")),
        );
        assert_eq!(refuse(&forbidden_root).code, CODE_PLAN_ROOT);

        let duplicate_root = {
            let mut lines = lines.clone();
            lines.push(format!("read-only-root {}", hex("/opt/rook/runtime")));
            lines
        };
        assert_eq!(refuse(&duplicate_root).code, CODE_PLAN_ROOT);

        let no_roots = lines
            .iter()
            .filter(|line| !line.starts_with("read-only-root "))
            .cloned()
            .collect::<Vec<_>>();
        assert_eq!(refuse(&no_roots).code, CODE_PLAN_ROOT);

        let runtime_outside = {
            let mut lines = lines.clone();
            lines.retain(|line| !line.starts_with("read-only-root "));
            lines.push(format!("read-only-root {}", hex("/opt/rook/package")));
            lines
        };
        assert_eq!(refuse(&runtime_outside).code, CODE_PLAN_RUNTIME);

        let forbidden_runtime = {
            let mut lines = lines.clone();
            lines.retain(|line| !line.starts_with("read-only-root "));
            lines.push(format!("read-only-root {}", hex("/opt")));
            lines
        };
        let forbidden_runtime = replace(
            &forbidden_runtime,
            "private-runtime-root ",
            format!("private-runtime-root {}", hex("/tmp")),
        );
        assert_eq!(refuse(&forbidden_runtime).code, CODE_PLAN_RUNTIME);

        let bad_cgroup = replace(
            &lines,
            "cgroup-parent ",
            format!("cgroup-parent {}", hex("/sys/fs/cgroup/../cgroup")),
        );
        assert_eq!(refuse(&bad_cgroup).code, CODE_UNAVAILABLE);
        assert_eq!(refuse(&bad_cgroup).reason, "cgroup_delegation_unavailable");

        let outside_cgroup = replace(
            &lines,
            "cgroup-parent ",
            format!("cgroup-parent {}", hex("/tmp/cgroup")),
        );
        assert_eq!(refuse(&outside_cgroup).reason, "cgroup_delegation_unavailable");
    }

    #[test]
    fn forbidden_control_subtrees_are_refused_but_tmp_descendants_remain_usable() {
        for path in [
            "/proc",
            "/proc/self",
            "/sys",
            "/sys/fs/cgroup",
            "/dev/shm",
            "/run/user/1000",
            "/var/run/user/1000",
            "/tmp",
        ] {
            assert!(is_forbidden_root(path), "{path} must be forbidden");
        }
        assert!(!is_forbidden_root("/tmp/project"));
        assert!(!is_forbidden_root("/proc-thing"));
        assert!(!is_forbidden_root("/usr/lib"));
    }

    #[test]
    fn environment_rules_require_closed_minimal_contract() {
        let base = valid_lines();
        let without = |needle_prefix: &str| -> Vec<String> {
            base.iter()
                .filter(|line| !line.starts_with(needle_prefix))
                .cloned()
                .collect()
        };
        let missing_diag = without(&format!(
            "environment {} {}",
            hex(ENV_ENABLE_DIAGNOSTICS),
            hex("0")
        ));
        assert_eq!(refuse(&missing_diag).reason, "diagnostics_not_disabled");

        let diag_one = replace(
            &base,
            &format!("environment {} ", hex(ENV_ENABLE_DIAGNOSTICS)),
            format!(
                "environment {} {}",
                hex(ENV_ENABLE_DIAGNOSTICS),
                hex("1")
            ),
        );
        assert_eq!(refuse(&diag_one).reason, "diagnostics_not_disabled");

        let hook = {
            let mut lines = base.clone();
            lines.push(format!(
                "environment {} {}",
                hex("DOTNET_STARTUP_HOOKS"),
                hex("/tmp/hook")
            ));
            lines
        };
        assert_eq!(refuse(&hook).reason, "environment_unsafe");

        let unknown = {
            let mut lines = base.clone();
            lines.push(format!("environment {} {}", hex("FOO"), hex("bar")));
            lines
        };
        assert_eq!(refuse(&unknown).reason, "environment_not_minimal");

        let relative_path = replace(
            &base,
            &format!("environment {} ", hex(ENV_PATH)),
            format!(
                "environment {} {}",
                hex(ENV_PATH),
                hex("relative/bin")
            ),
        );
        assert_eq!(refuse(&relative_path).reason, "environment_not_minimal");

        let empty_path_segment = replace(
            &base,
            &format!("environment {} ", hex(ENV_PATH)),
            format!("environment {} {}", hex(ENV_PATH), hex("/usr/bin::/bin")),
        );
        assert_eq!(refuse(&empty_path_segment).reason, "environment_not_minimal");

        let wrong_root = replace(
            &base,
            &format!("environment {} ", hex(ENV_ROOT)),
            format!("environment {} {}", hex(ENV_ROOT), hex("/elsewhere")),
        );
        assert_eq!(refuse(&wrong_root).reason, "environment_runtime_mismatch");

        let missing_root = without(&format!("environment {} ", hex(ENV_ROOT)));
        assert_eq!(refuse(&missing_root).reason, "environment_runtime_mismatch");

        let control = replace(
            &base,
            &format!("environment {} ", hex(ENV_LANG)),
            format!("environment {} {}", hex(ENV_LANG), hex("C\0")),
        );
        assert_eq!(refuse(&control).reason, "environment_unsafe");

        let duplicate = {
            let mut lines = base.clone();
            lines.push(format!("environment {} {}", hex(ENV_LANG), hex("C")));
            lines
        };
        assert_eq!(refuse(&duplicate).reason, "environment_unsafe");

        let bad_key = {
            let mut lines = base.clone();
            lines.push(format!("environment {} {}", hex("A=B"), hex("x")));
            lines
        };
        assert_eq!(refuse(&bad_key).reason, "environment_unsafe");
    }

    #[test]
    fn path_containment_and_canonical_helpers_are_exact() {
        assert!(is_canonical_absolute_path("/"));
        assert!(is_canonical_absolute_path("/opt/rook"));
        assert!(!is_canonical_absolute_path(""));
        assert!(!is_canonical_absolute_path("relative"));
        assert!(!is_canonical_absolute_path("/opt//rook"));
        assert!(!is_canonical_absolute_path("/opt/rook/"));
        assert!(!is_canonical_absolute_path("/opt/./rook"));
        assert!(!is_canonical_absolute_path("/opt/../rook"));
        assert!(!is_canonical_absolute_path("/opt/rook\n"));

        assert!(is_same_or_within("/opt/rook", "/opt/rook"));
        assert!(is_same_or_within("/opt/rook", "/opt/rook/runtime"));
        assert!(!is_same_or_within("/opt/rook", "/opt/rook2"));
        assert!(is_same_or_within("/", "/opt/rook"));
        assert!(!is_same_or_within("/opt/rook/runtime", "/opt/rook"));

        assert!(is_valid_cgroup_parent("/sys/fs/cgroup"));
        assert!(is_valid_cgroup_parent("/sys/fs/cgroup/user.slice/test"));
        assert!(!is_valid_cgroup_parent("/sys/fs/cgroup-other/test"));
        assert!(!is_valid_cgroup_parent("/sys/fs/cgroup/"));
    }

    #[test]
    fn host_path_validation_rejects_symlink_components() {
        let base = std::env::temp_dir().join(format!(
            "rook-sandbox-path-test-{}",
            std::process::id()
        ));
        let _ = std::fs::remove_dir_all(&base);
        let real = base.join("real");
        std::fs::create_dir_all(&real).expect("create temp directory");
        let link = base.join("link");
        std::os::unix::fs::symlink(&real, &link).expect("create temp symlink");
        let nested = link.join("child");
        std::fs::create_dir_all(&nested).expect("create nested directory");

        assert!(require_no_symlink_components(
            real.to_str().expect("utf-8 temp path")
        )
        .is_ok());
        assert!(
            require_no_symlink_components(link.to_str().expect("utf-8 temp path")).is_err()
        );
        assert!(require_no_symlink_components(
            nested.to_str().expect("utf-8 temp path")
        )
        .is_err());

        let _ = std::fs::remove_dir_all(&base);
    }
}
