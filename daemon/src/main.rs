//! The local gRPC daemon for Rook surfaces.
//!
//! This process is an edge, not a ledger: it owns the versioned gRPC contract, the per-run token,
//! the bounded gRPC limits and the event fan-out, then forwards every operation to the C# launcher
//! core daemon over its Unix domain socket. Command execution, operation history, replay and
//! cancellation all live in that one daemon, so there is never a second ledger to disagree with.
//!
//! The edge knows no game and no command. It forwards argv to the core, which runs whatever product
//! commands the installed modules declare, and returns the core's own machine result unchanged.

#![allow(clippy::doc_lazy_continuation)]

mod backend;

use std::fs::OpenOptions;
use std::io::Write;
use std::net::SocketAddr;
#[cfg(unix)]
use std::os::unix::fs::{DirBuilderExt, OpenOptionsExt, PermissionsExt};
use std::path::{Path, PathBuf};
use std::pin::Pin;
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use futures_util::Stream;
use tonic::transport::Server;
use tonic::{Request, Response, Status};

use backend::Backend;

pub mod pb {
    tonic::include_proto!("rook.v1");
}

use pb::launcher_service_server::{LauncherService, LauncherServiceServer};
use pb::{
    AnswerPromptRequest, AnswerPromptResponse, CancelOperationRequest, CancelOperationResponse,
    CommandResult, Event, HelloRequest, HelloResponse, ListOperationsRequest, OperationList,
    OperationSummary, RunCommandRequest, StartCommandRequest, StartOperationResponse,
    WatchEventsRequest,
};

const PROTOCOL_VERSION: i32 = 1;
const SCHEMA_VERSION: i32 = 1;
const DEFAULT_COMMAND_TIMEOUT_SECONDS: u64 = 180;

fn command_timeout() -> Duration {
    std::env::var("ROOKD_COMMAND_TIMEOUT_SECONDS")
        .ok()
        .and_then(|value| value.parse::<u64>().ok())
        .filter(|seconds| *seconds > 0)
        .map(Duration::from_secs)
        .unwrap_or(Duration::from_secs(DEFAULT_COMMAND_TIMEOUT_SECONDS))
}

/// Every RPC must carry this gRPC metadata key with the per-run token.
const TOKEN_METADATA_KEY: &str = "x-rook-token";
/// Random bytes in the token. Rendered as lowercase hex, so 64 characters.
const TOKEN_BYTES: usize = 32;
/// One `StartCommand` may run for at most this long before the core daemon cancels it.
const START_COMMAND_WALL_CLOCK: Duration = Duration::from_secs(30 * 60);

struct RookDaemon {
    backend: Backend,
}

#[tonic::async_trait]
impl LauncherService for RookDaemon {
    async fn hello(
        &self,
        request: Request<HelloRequest>,
    ) -> Result<Response<HelloResponse>, Status> {
        let request = request.into_inner();
        if request.protocol_version != PROTOCOL_VERSION {
            return Err(Status::failed_precondition(format!(
                "protocol version mismatch: the client speaks v{} but this daemon speaks v{}",
                request.protocol_version, PROTOCOL_VERSION
            )));
        }
        Ok(Response::new(HelloResponse {
            protocol_version: PROTOCOL_VERSION,
            daemon_version: format!("rookd-{}", env!("CARGO_PKG_VERSION")),
            schema_version: SCHEMA_VERSION,
        }))
    }

    async fn run_command(
        &self,
        request: Request<RunCommandRequest>,
    ) -> Result<Response<CommandResult>, Status> {
        let argv = request.into_inner().argv;
        validate_command(&argv)?;
        let result = self.backend.run_command(&argv, command_timeout()).await?;
        Ok(Response::new(result.into_proto()))
    }

    async fn start_command(
        &self,
        request: Request<StartCommandRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let argv = request.into_inner().argv;
        validate_command(&argv)?;
        let operation_id = format!("command-{}-{}", now_nanos(), sanitize_id(&argv.join("-")));
        self.backend
            .start_command(&operation_id, &argv, START_COMMAND_WALL_CLOCK)
            .await?;
        Ok(Response::new(StartOperationResponse { operation_id }))
    }

    async fn answer_prompt(
        &self,
        request: Request<AnswerPromptRequest>,
    ) -> Result<Response<AnswerPromptResponse>, Status> {
        let request = request.into_inner();
        let accepted = self
            .backend
            .answer(
                &request.operation_id,
                &request.prompt_id,
                request.confirmed,
                &request.text,
                request.has_selection,
                request.selected_index,
            )
            .await?;
        Ok(Response::new(AnswerPromptResponse { accepted }))
    }

    async fn cancel_operation(
        &self,
        request: Request<CancelOperationRequest>,
    ) -> Result<Response<CancelOperationResponse>, Status> {
        let accepted = self
            .backend
            .cancel(&request.into_inner().operation_id)
            .await?;
        Ok(Response::new(CancelOperationResponse { accepted }))
    }

    async fn list_operations(
        &self,
        _request: Request<ListOperationsRequest>,
    ) -> Result<Response<OperationList>, Status> {
        let operations = self
            .backend
            .list()
            .await?
            .into_iter()
            .map(|operation| OperationSummary {
                operation_id: operation.operation_id,
                label: operation.title,
                status: operation.status,
                started_at_ms: operation.started_at_unix_ms,
                finished_at_ms: operation.completed_at_unix_ms,
                last_sequence: operation.last_sequence,
            })
            .collect();
        Ok(Response::new(OperationList { operations }))
    }

    type WatchEventsStream = Pin<Box<dyn Stream<Item = Result<Event, Status>> + Send + 'static>>;

    async fn watch_events(
        &self,
        request: Request<WatchEventsRequest>,
    ) -> Result<Response<Self::WatchEventsStream>, Status> {
        let request = request.into_inner();
        let mut connection = self
            .backend
            .watch(&request.operation_id, request.after_sequence)
            .await?;
        // The greeting decides whether this subscription exists before any event is returned, so an
        // unknown operation is a NOT_FOUND status rather than an empty stream.
        match Backend::next_control(&mut connection).await? {
            Some(frame) if frame.kind == "error" => return Err(frame.into_status()),
            Some(frame) if frame.kind == "ack" => {}
            Some(_) => {
                return Err(Status::internal(
                    "the launcher core daemon sent an unexpected watch greeting",
                ));
            }
            None => {
                return Err(Status::unavailable(
                    "the launcher core daemon closed the watch before acknowledging it",
                ));
            }
        }
        let stream = futures_util::stream::unfold(connection, |mut connection| async move {
            loop {
                match connection.next().await {
                    Ok(Some(frame)) => {
                        if frame.kind == "ack" {
                            continue;
                        }
                        if frame.kind == "error" {
                            return Some((Err(frame.into_status()), connection));
                        }
                        if let Some(event) = frame.into_event() {
                            return Some((Ok(event), connection));
                        }
                    }
                    Ok(None) => return None,
                    Err(status) => return Some((Err(status), connection)),
                }
            }
        });
        Ok(Response::new(Box::pin(stream)))
    }
}

fn validate_command(argv: &[String]) -> Result<(), Status> {
    if argv.is_empty() {
        return Err(Status::invalid_argument("a command argv is required"));
    }
    if argv.len() > 128 {
        return Err(Status::invalid_argument("a command argv is too long"));
    }
    if argv[0].starts_with('-') {
        return Err(Status::invalid_argument(
            "the first argv item must be a command, not an option",
        ));
    }
    if argv[0].is_empty() || argv[0].len() > 4096 {
        return Err(Status::invalid_argument(
            "a command name is empty or too long",
        ));
    }
    for item in argv {
        if item.len() > 4096 {
            return Err(Status::invalid_argument("a command argument is too long"));
        }
        if item == "--json" || item == "--no-color" {
            return Err(Status::invalid_argument(
                "the daemon supplies --json and --no-color itself",
            ));
        }
    }
    Ok(())
}

fn sanitize_id(value: &str) -> String {
    let mut result: String = value
        .chars()
        .map(|character| {
            if character.is_ascii_alphanumeric() {
                character.to_ascii_lowercase()
            } else {
                '-'
            }
        })
        .collect();
    result.truncate(48);
    result
}

fn non_empty_env(key: &str) -> Option<String> {
    std::env::var(key)
        .ok()
        .filter(|value| !value.trim().is_empty())
}

/// The token path is fixed for the Dart client: an explicit CLI path, then a developer profile,
/// then `ROOKD_TOKEN_FILE`, the per-user runtime directory, the state directory, and `$HOME`.
fn token_path_from_environment(configured: Option<&str>) -> PathBuf {
    if let Some(value) = configured.filter(|value| !value.trim().is_empty()) {
        return PathBuf::from(value);
    }
    if let Some(value) = non_empty_env("RL_PROFILE") {
        return PathBuf::from(value).join("run/rook/daemon.token");
    }
    if let Some(value) = non_empty_env("ROOKD_TOKEN_FILE") {
        return PathBuf::from(value);
    }
    if let Some(value) = non_empty_env("XDG_RUNTIME_DIR") {
        return PathBuf::from(value).join("rook/daemon.token");
    }
    if let Some(value) = non_empty_env("XDG_STATE_HOME") {
        return PathBuf::from(value).join("rook/daemon.token");
    }
    #[cfg(windows)]
    {
        if let Some(value) = non_empty_env("LOCALAPPDATA") {
            return PathBuf::from(value).join("rook/daemon.token");
        }
        if let Some(value) = non_empty_env("USERPROFILE") {
            return PathBuf::from(value).join("AppData/Local/rook/daemon.token");
        }
    }
    let home = non_empty_env("HOME").unwrap_or_else(|| ".".into());
    PathBuf::from(home).join(".local/state/rook/daemon.token")
}

/// The pid file sits next to the token so a surface that already resolves the
/// token path can prove the listener belongs to this daemon.
fn pid_path_for(token_path: &Path) -> PathBuf {
    token_path
        .parent()
        .map(|parent| parent.join("rookd.pid"))
        .unwrap_or_else(|| PathBuf::from("rookd.pid"))
}

const HEX_DIGITS: &[u8; 16] = b"0123456789abcdef";

fn random_hex_token() -> std::io::Result<String> {
    let mut bytes = [0u8; TOKEN_BYTES];
    getrandom::fill(&mut bytes)
        .map_err(|error| std::io::Error::other(format!("random bytes: {error}")))?;
    let mut token = String::with_capacity(TOKEN_BYTES * 2);
    for byte in bytes {
        token.push(HEX_DIGITS[(byte >> 4) as usize] as char);
        token.push(HEX_DIGITS[(byte & 0x0f) as usize] as char);
    }
    Ok(token)
}

/// Compare two token byte strings without an early exit on the first mismatch.
fn constant_time_eq(left: &[u8], right: &[u8]) -> bool {
    if left.len() != right.len() {
        return false;
    }
    let mut difference = 0u8;
    for (left, right) in left.iter().zip(right.iter()) {
        difference |= left ^ right;
    }
    difference == 0
}

/// Create a directory that no other user can read. The mode also applies to any
/// intermediate directories this call creates.
fn create_private_dir(dir: &Path) -> std::io::Result<()> {
    #[cfg(unix)]
    {
        if std::fs::symlink_metadata(dir)
            .map(|metadata| metadata.file_type().is_symlink())
            .unwrap_or(false)
        {
            return Err(std::io::Error::new(
                std::io::ErrorKind::InvalidInput,
                format!("refusing to use symbolic link '{}' as a private directory", dir.display()),
            ));
        }
        let mut builder = std::fs::DirBuilder::new();
        builder.recursive(true).mode(0o700);
        builder.create(dir)?;
        let mut permissions = std::fs::metadata(dir)?.permissions();
        permissions.set_mode(0o700);
        return std::fs::set_permissions(dir, permissions);
    }
    #[cfg(not(unix))]
    {
        std::fs::create_dir_all(dir)
    }
}

/// Write a file that no other user can read, including when it already existed.
fn write_private_file(path: &Path, bytes: &[u8]) -> std::io::Result<()> {
    // Remove the previous entry instead of opening it: remove_file deletes a symbolic link itself,
    // never its target, and create_new then fails if a racing writer plants anything in its place.
    match std::fs::remove_file(path) {
        Ok(()) => {}
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
        Err(error) => return Err(error),
    }
    #[cfg(unix)]
    let mut file = OpenOptions::new()
        .write(true)
        .create_new(true)
        .mode(0o600)
        .open(path)?;
    #[cfg(not(unix))]
    let mut file = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(path)?;
    // `mode` only applies on creation; narrow the fresh file before writing.
    #[cfg(unix)]
    {
        let mut permissions = file.metadata()?.permissions();
        permissions.set_mode(0o600);
        file.set_permissions(permissions)?;
    }
    file.write_all(bytes)?;
    file.sync_all()
}

/// The per-run bearer token. It is written privately and compared in constant
/// time; it is never logged.
#[derive(Clone)]
struct TokenAuth {
    token: String,
}

impl TokenAuth {
    fn create_at(path: &Path) -> std::io::Result<Self> {
        if let Some(parent) = path.parent() {
            if !parent.as_os_str().is_empty() {
                create_private_dir(parent)?;
            }
        }
        let token = random_hex_token()?;
        write_private_file(path, token.as_bytes())?;
        Ok(Self { token })
    }

    fn authorize(&self, request: &Request<()>) -> Result<(), Status> {
        let Some(value) = request.metadata().get(TOKEN_METADATA_KEY) else {
            return Err(Status::unauthenticated(
                "the x-rook-token metadata is missing",
            ));
        };
        if constant_time_eq(value.as_bytes(), self.token.as_bytes()) {
            Ok(())
        } else {
            Err(Status::unauthenticated(
                "the x-rook-token metadata does not match this daemon",
            ))
        }
    }
}

/// Removes the pid file when the daemon exits through any graceful path.
struct PidFile {
    path: PathBuf,
}

impl PidFile {
    fn create(path: &Path) -> std::io::Result<Self> {
        if let Some(parent) = path.parent() {
            if !parent.as_os_str().is_empty() {
                create_private_dir(parent)?;
            }
        }
        write_private_file(path, format!("{}\n", std::process::id()).as_bytes())?;
        Ok(Self {
            path: path.to_path_buf(),
        })
    }
}

impl Drop for PidFile {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.path);
    }
}

fn rl_binary() -> PathBuf {
    if let Ok(value) = std::env::var("ROOK_RL") {
        if !value.trim().is_empty() {
            return PathBuf::from(value);
        }
    }
    for candidate in [
        "artifacts/rl-publish/rl",
        "../artifacts/rl-publish/rl",
        "../../artifacts/rl-publish/rl",
        "rook/artifacts/rl-publish/rl",
        "../rook/artifacts/rl-publish/rl",
    ] {
        let path = PathBuf::from(candidate);
        if path.is_file() {
            return path;
        }
    }
    if let Ok(executable) = std::env::current_exe() {
        // A packaged bundle ships `rl` beside `rookd`; that is the core the edge must start and
        // the daemon must re-enter, so prefer it before any development artifact.
        if let Some(directory) = executable.parent() {
            let sibling = directory.join("rl");
            if sibling.is_file() {
                return sibling;
            }
        }
        for ancestor in executable.ancestors().skip(1) {
            let path = ancestor.join("artifacts/rl-publish/rl");
            if path.is_file() {
                return path;
            }
        }
    }
    PathBuf::from("rl")
}

fn now_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|duration| duration.as_millis() as i64)
        .unwrap_or(0)
}

fn now_nanos() -> u128 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|duration| duration.as_nanos())
        .unwrap_or(0)
}

/// The adapter has no TLS and a bearer token in cleartext HTTP/2 metadata, so a non-loopback bind
/// would publish the credential to the network. Refuse before the socket is created; the documented
/// trust boundary is the local machine.
fn loopback_address(text: &str) -> std::io::Result<SocketAddr> {
    let address: SocketAddr = text.parse().map_err(|error| {
        std::io::Error::new(
            std::io::ErrorKind::InvalidInput,
            format!("listen address '{text}' is not host:port: {error}"),
        )
    })?;
    if !address.ip().is_loopback() {
        return Err(std::io::Error::new(
            std::io::ErrorKind::InvalidInput,
            format!("rookd is loopback-only; refusing to bind {address}"),
        ));
    }
    Ok(address)
}

fn option_argument(args: &[String], name: &str) -> std::io::Result<Option<String>> {
    let prefix = format!("{name}=");
    let mut value: Option<String> = None;
    let mut index = 0;
    while index < args.len() {
        let argument = &args[index];
        let candidate = if argument == name {
            let next = args
                .get(index + 1)
                .filter(|next| !next.trim().is_empty() && !next.starts_with("--"))
                .ok_or_else(|| cli_error(format!("{name} needs a value")))?;
            index += 2;
            Some(next.clone())
        } else if let Some(inline) = argument.strip_prefix(&prefix) {
            index += 1;
            if inline.trim().is_empty() {
                return Err(cli_error(format!("{name} needs a value")));
            }
            Some(inline.to_string())
        } else {
            index += 1;
            None
        };
        if let Some(candidate) = candidate {
            if value.is_some() {
                return Err(cli_error(format!("{name} was given more than once")));
            }
            value = Some(candidate);
        }
    }
    Ok(value)
}

fn cli_error(message: String) -> std::io::Error {
    std::io::Error::new(std::io::ErrorKind::InvalidInput, message)
}

/// Resolves the edge listen address. `--port PORT` is the developer-friendly shorthand for a
/// loopback port (including port 0); `--listen HOST:PORT` remains the general form.
fn listen_address(args: &[String]) -> std::io::Result<String> {
    let listen = option_argument(args, "--listen")?;
    let port = option_argument(args, "--port")?;
    if listen.is_some() && port.is_some() {
        return Err(cli_error(
            "--listen and --port are mutually exclusive".into(),
        ));
    }
    if let Some(port) = port {
        let port: u16 = port
            .parse()
            .map_err(|_| cli_error(format!("--port '{port}' is not a TCP port")))?;
        return Ok(format!("127.0.0.1:{port}"));
    }
    Ok(listen
        .or_else(|| std::env::var("ROOKD_LISTEN").ok())
        .unwrap_or_else(|| "127.0.0.1:47654".into()))
}

#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if args.iter().any(|arg| arg == "--version") {
        println!("rookd {}", env!("CARGO_PKG_VERSION"));
        return Ok(());
    }
    if args.iter().any(|arg| arg == "--help" || arg == "-h") {
        println!("rookd {}", env!("CARGO_PKG_VERSION"));
        println!("Usage: rookd [--listen HOST:PORT | --port PORT] [--token-file PATH]");
        println!(
            "Environment: ROOKD_LISTEN, ROOKD_TOKEN_FILE, ROOK_RL, \
             ROOK_RL_DAEMON_SOCKET, RL_PROFILE, ROOKD_COMMAND_TIMEOUT_SECONDS"
        );
        return Ok(());
    }

    let listen = listen_address(&args)?;
    let address = loopback_address(&listen)?;
    let backend = Backend::from_environment(rl_binary());
    let token_override = option_argument(&args, "--token-file")?;

    // Bind before publishing the token or pid. A second rookd therefore fails at the
    // socket with AddrInUse and can never overwrite the live daemon's credential or
    // pid file, which would leave the first process authenticated by nothing.
    let listener = tokio::net::TcpListener::bind(address).await?;
    let address = listener.local_addr()?;

    // The token is the only credential. It is regenerated on every start, stays
    // in a 0600 file and is never printed.
    let token_path = token_path_from_environment(token_override.as_deref());
    let auth = TokenAuth::create_at(&token_path).map_err(|error| {
        std::io::Error::new(
            error.kind(),
            format!(
                "cannot write the daemon token at '{}': {error}",
                token_path.display()
            ),
        )
    })?;
    let pid_path = pid_path_for(&token_path);
    let _pid_file = PidFile::create(&pid_path)?;
    println!("token: {}", token_path.display());
    println!("pid: {}", pid_path.display());

    println!("rookd listening on http://{address}");
    println!("protocol v{PROTOCOL_VERSION}, schema v{SCHEMA_VERSION}");
    println!("core: {}", backend.rl().display());
    println!("operation daemon: {}", backend.socket().display());

    let daemon = RookDaemon { backend };
    let interceptor = tonic::service::InterceptorLayer::new(move |request: Request<()>| {
        auth.authorize(&request)?;
        Ok(request)
    });
    let (shutdown_tx, mut shutdown_rx) = tokio::sync::watch::channel(false);
    let incoming = tokio_stream::wrappers::TcpListenerStream::new(listener);
    let server = Server::builder()
        .layer(interceptor)
        .add_service(LauncherServiceServer::new(daemon))
        .serve_with_incoming_shutdown(incoming, async move {
            while !*shutdown_rx.borrow_and_update() {
                if shutdown_rx.changed().await.is_err() {
                    return;
                }
            }
        });
    tokio::pin!(server);
    tokio::select! {
        result = &mut server => {
            result?;
            return Ok(());
        }
        _ = shutdown_signal() => {}
    }
    // Stop accepting first, give in-flight RPCs a bounded drain, then exit. Operations and their
    // children live in the core daemon and keep running; a surface reattaches after a restart.
    let _ = shutdown_tx.send(true);
    let _ = tokio::time::timeout(Duration::from_secs(2), &mut server).await;
    Ok(())
}

/// Resolve on SIGINT or SIGTERM so the server stops accepting cleanly.
async fn shutdown_signal() {
    #[cfg(unix)]
    {
        use tokio::signal::unix::{signal, SignalKind};
        let mut interrupt = signal(SignalKind::interrupt()).expect("SIGINT handler");
        let mut terminate = signal(SignalKind::terminate()).expect("SIGTERM handler");
        tokio::select! {
            _ = interrupt.recv() => {}
            _ = terminate.recv() => {}
        }
    }
    #[cfg(not(unix))]
    {
        let _ = tokio::signal::ctrl_c().await;
    }
}

#[cfg(all(test, unix))]
mod tests;
