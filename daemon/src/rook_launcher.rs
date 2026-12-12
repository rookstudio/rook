//! The installed Windows entry point. A Start Menu or desktop shortcut starts this GUI process,
//! which owns no ledger: it starts the gRPC edge beside itself, waits until the edge is accepting,
//! then opens the desktop shell. The edge autostarts the operation daemon on the first RPC.
//!
//! The installer also uses this binary for `--background` (sign-in startup) and `--stop`
//! (uninstall), so there is exactly one place that knows the installed layout.

#![cfg_attr(all(windows, not(test)), windows_subsystem = "windows")]

use std::env;
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::net::{Ipv4Addr, SocketAddr, TcpStream};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::thread::sleep;
use std::time::{Duration, Instant};

const DEFAULT_PORT: u16 = 47_654;
const WAIT_TIMEOUT: Duration = Duration::from_secs(20);
const PROBE_TIMEOUT: Duration = Duration::from_millis(200);
#[cfg(windows)]
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

fn main() {
    std::process::exit(run());
}

fn run() -> i32 {
    let args: Vec<String> = env::args().skip(1).collect();
    if args.iter().any(|argument| argument == "--help" || argument == "-h") {
        print_help();
        return 0;
    }
    if args.iter().any(|argument| argument == "--version") {
        println!("rook-launcher {}", env!("CARGO_PKG_VERSION"));
        return 0;
    }

    let layout = match Layout::discover() {
        Ok(layout) => layout,
        Err(error) => {
            eprintln!("rook-launcher: {error}");
            return 1;
        }
    };

    if args.iter().any(|argument| argument == "--stop") {
        return stop(&layout);
    }

    if let Some(index) = args.iter().position(|argument| argument == "--update") {
        let Some(installer) = args.get(index + 1) else {
            layout.log("--update needs the installer path");
            return 2;
        };
        return apply_update(&layout, installer);
    }

    let port = match requested_port(&args) {
        Ok(port) => port,
        Err(error) => {
            layout.log(&format!("invalid port: {error}"));
            return 2;
        }
    };
    let background = args.iter().any(|argument| argument == "--background");
    layout.log(&format!(
        "start requested (background={background}, port={port})"
    ));

    if let Err(error) = start_edge(&layout, port) {
        layout.log(&format!("cannot start the edge: {error}"));
        return 1;
    }
    layout.log("edge is accepting connections");
    if background {
        return 0;
    }

    match start_desktop(&layout) {
        Ok(mut desktop) => {
            layout.log(&format!(
                "desktop started (pid {}); launcher pid {}",
                desktop.id(),
                std::process::id()
            ));
            let status = desktop.wait();
            layout.log(&format!("desktop exited: {status:?}"));
            match status {
                Ok(status) => status.code().unwrap_or(0),
                Err(error) => {
                    layout.log(&format!("cannot wait for the desktop: {error}"));
                    1
                }
            }
        }
        Err(error) => {
            layout.log(&format!("cannot start the desktop: {error}"));
            1
        }
    }
}

/// Installed layout:
/// `<root>\rook-launcher.exe`, `<root>\bin\{rl.exe,rookd.exe,modules\}`, `<root>\app\rook_desktop.exe`.
struct Layout {
    root: PathBuf,
    rl: PathBuf,
    rookd: PathBuf,
    desktop: PathBuf,
    token: PathBuf,
    rookd_pid: PathBuf,
    core_pid: PathBuf,
    log: PathBuf,
}

impl Layout {
    fn discover() -> Result<Self, String> {
        let executable =
            env::current_exe().map_err(|error| format!("cannot locate the launcher: {error}"))?;
        let root = executable
            .parent()
            .ok_or_else(|| "the launcher has no install directory".to_string())?;
        Ok(Self::at(root.to_path_buf()))
    }

    fn at(root: PathBuf) -> Self {
        let bin = root.join("bin");
        let local = local_application_data();
        let token = token_path(&local);
        let rookd_pid = token
            .parent()
            .map(|parent| parent.join("rookd.pid"))
            .unwrap_or_else(|| local.join("rookd.pid"));
        Self {
            rl: bin.join("rl.exe"),
            rookd: bin.join("rookd.exe"),
            desktop: root.join("app").join("rook_desktop.exe"),
            log: local.join("rook").join("logs").join("launcher.log"),
            core_pid: core_pid_path(&local),
            token,
            rookd_pid,
            root,
        }
    }

    fn log(&self, message: &str) {
        let _ = append_log(&self.log, message);
    }
}

fn start_edge(layout: &Layout, port: u16) -> Result<(), String> {
    if port_open(port) && layout.token.is_file() {
        layout.log("attaching to the edge already listening");
        return Ok(());
    }
    if !layout.rl.is_file() {
        return Err(format!("launcher core is missing at {}", layout.rl.display()));
    }
    if !layout.rookd.is_file() {
        return Err(format!("edge is missing at {}", layout.rookd.display()));
    }

    let mut child = hidden_command(&layout.rookd)
        .arg("--listen")
        .arg(format!("127.0.0.1:{port}"))
        .env("ROOK_RL", &layout.rl)
        .spawn()
        .map_err(|error| format!("cannot start {}: {error}", layout.rookd.display()))?;
    layout.log(&format!("started rookd pid {}", child.id()));

    let deadline = Instant::now() + WAIT_TIMEOUT;
    while Instant::now() < deadline {
        if layout.token.is_file() && port_open(port) {
            return Ok(());
        }
        if let Ok(Some(status)) = child.try_wait() {
            return Err(format!(
                "rookd exited before listening ({status}); token {}",
                layout.token.display()
            ));
        }
        sleep(Duration::from_millis(100));
    }
    terminate(&mut child);
    Err(format!(
        "rookd did not publish {} and listen on 127.0.0.1:{port}",
        layout.token.display()
    ))
}

/// Starts the downloaded installer with the RainClash-style update contract. The caller verifies
/// the installer's signature and digest; this process only supplies the waiting launcher pid and
/// exits so the installer can replace the installed tree and relaunch.
fn apply_update(layout: &Layout, installer: &str) -> i32 {
    let installer = Path::new(installer);
    if !installer.is_file() {
        layout.log(&format!("update installer is missing at {}", installer.display()));
        return 1;
    }
    let pid = env::var("ROOK_LAUNCHER_PID")
        .ok()
        .and_then(|value| value.trim().parse::<u32>().ok())
        .unwrap_or_else(std::process::id);
    let wait = format!("/WAITPID={pid}");
    match hidden_command(installer)
        .arg("/VERYSILENT")
        .arg("/SUPPRESSMSGBOXES")
        .arg("/NORESTART")
        .arg("/SP-")
        .arg(&wait)
        .arg("/RELAUNCH")
        .spawn()
    {
        Ok(child) => {
            layout.log(&format!(
                "started update installer pid {} waiting for launcher pid {pid}",
                child.id()
            ));
            0
        }
        Err(error) => {
            layout.log(&format!("cannot start the update installer: {error}"));
            1
        }
    }
}

fn start_desktop(layout: &Layout) -> Result<Child, String> {
    if !layout.desktop.is_file() {
        return Err(format!(
            "desktop shell is missing at {}",
            layout.desktop.display()
        ));
    }
    Command::new(&layout.desktop)
        .current_dir(layout.root.join("app"))
        // The desktop hands this PID to the installer's /WAITPID. The launcher stays alive until
        // the desktop exits, so an in-app update waits for both the shell and this parent.
        .env("ROOK_LAUNCHER_PID", std::process::id().to_string())
        .env("ROOK_INSTALL_ROOT", &layout.root)
        .spawn()
        .map_err(|error| format!("cannot start {}: {error}", layout.desktop.display()))
}

fn stop(layout: &Layout) -> i32 {
    // The core daemon owns orderly shutdown of its ledger and child sessions. A missing daemon is
    // not an uninstall failure, so the exit status is deliberately ignored.
    if layout.rl.is_file() {
        let _ = hidden_command(&layout.rl)
            .arg("daemon")
            .arg("stop")
            .arg("--no-color")
            .status();
        layout.log("core daemon stop requested");
    }
    stop_pid(&layout.rookd_pid, layout);
    stop_pid(&layout.core_pid, layout);
    0
}

fn stop_pid(path: &Path, layout: &Layout) {
    let Ok(text) = fs::read_to_string(path) else {
        return;
    };
    let Ok(pid) = text.trim().parse::<u32>() else {
        let _ = fs::remove_file(path);
        return;
    };
    if cfg!(windows) {
        let _ = hidden_command(Path::new("taskkill.exe"))
            .arg("/PID")
            .arg(pid.to_string())
            .arg("/T")
            .arg("/F")
            .status();
    }
    let _ = fs::remove_file(path);
    layout.log(&format!("stopped pid {pid}"));
}

fn terminate(child: &mut Child) {
    if cfg!(windows) {
        let _ = hidden_command(Path::new("taskkill.exe"))
            .arg("/PID")
            .arg(child.id().to_string())
            .arg("/T")
            .arg("/F")
            .status();
    } else {
        let _ = child.kill();
    }
    let _ = child.wait();
}

fn hidden_command(path: &Path) -> Command {
    let mut command = Command::new(path);
    command
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        command.creation_flags(CREATE_NO_WINDOW);
    }
    command
}

fn port_open(port: u16) -> bool {
    let address = SocketAddr::from((Ipv4Addr::LOCALHOST, port));
    TcpStream::connect_timeout(&address, PROBE_TIMEOUT).is_ok()
}

fn requested_port(args: &[String]) -> Result<u16, String> {
    let mut iterator = args.iter();
    while let Some(argument) = iterator.next() {
        let value = if argument == "--port" {
            iterator
                .next()
                .ok_or_else(|| "--port needs a value".to_string())?
                .as_str()
        } else if let Some(value) = argument.strip_prefix("--port=") {
            value
        } else {
            continue;
        };
        return value
            .parse::<u16>()
            .map_err(|_| format!("invalid port {value}"));
    }
    Ok(DEFAULT_PORT)
}

fn local_application_data() -> PathBuf {
    if let Some(value) = env::var_os("LOCALAPPDATA") {
        return PathBuf::from(value);
    }
    if let Some(home) = env::var_os("USERPROFILE") {
        return PathBuf::from(home).join("AppData").join("Local");
    }
    if let Some(home) = env::var_os("HOME") {
        return PathBuf::from(home).join(".local").join("state");
    }
    PathBuf::from(".")
}

fn token_path(local: &Path) -> PathBuf {
    if let Some(value) = env::var_os("ROOKD_TOKEN_FILE") {
        if !value.is_empty() {
            return PathBuf::from(value);
        }
    }
    local.join("rook").join("daemon.token")
}

fn core_pid_path(local: &Path) -> PathBuf {
    if let Some(value) = env::var_os("ROOK_RL_DAEMON_SOCKET") {
        if let Some(parent) = PathBuf::from(value).parent() {
            return parent.join("daemon.pid");
        }
    }
    local.join("rook").join("run").join("daemon.pid")
}

fn append_log(path: &Path, message: &str) -> std::io::Result<()> {
    if let Some(parent) = path.parent() {
        fs::create_dir_all(parent)?;
    }
    let mut file = OpenOptions::new().create(true).append(true).open(path)?;
    let seconds = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|duration| duration.as_secs())
        .unwrap_or(0);
    writeln!(file, "[{seconds}] {message}")
}

fn print_help() {
    println!("rook-launcher {}", env!("CARGO_PKG_VERSION"));
    println!("Usage: rook-launcher [--background] [--stop] [--update INSTALLER] [--port PORT]");
    println!();
    println!("  --background  start the edge without opening the desktop shell");
    println!("  --stop        stop the edge and the operation daemon");
    println!("  --update      start the downloaded installer and exit; the installer waits for");
    println!("                the launcher pid from ROOK_LAUNCHER_PID and relaunches Rook");
    println!("  --port PORT   edge port; the desktop contract uses 47654");
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn layout_sits_beside_bin_and_app() {
        let root = PathBuf::from("C:/Programs/Rook");
        let layout = Layout::at(root.clone());

        assert_eq!(layout.rl, root.join("bin").join("rl.exe"));
        assert_eq!(layout.rookd, root.join("bin").join("rookd.exe"));
        assert_eq!(
            layout.desktop,
            root.join("app").join("rook_desktop.exe")
        );
    }

    #[test]
    fn port_parser_defaults_and_reads_both_forms() {
        assert_eq!(requested_port(&[]), Ok(DEFAULT_PORT));
        assert_eq!(
            requested_port(&["--port".into(), "5000".into()]),
            Ok(5000)
        );
        assert_eq!(requested_port(&["--port=5001".into()]), Ok(5001));
        assert!(requested_port(&["--port".into()]).is_err());
        assert!(requested_port(&["--port=nope".into()]).is_err());
    }
}
