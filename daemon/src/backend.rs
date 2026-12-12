//! The gRPC edge's only connection to real work: a thin client of the C# launcher core daemon,
//! over a Unix domain socket or a token-authenticated Windows loopback endpoint. This module knows
//! the daemon's newline-JSON contract, not how a command is run. It owns no ledger and spawns no
//! child besides an optional `rl daemon run` autostart, so there is exactly one place where
//! operations live.

use std::path::{Path, PathBuf};
use std::time::Duration;

use serde::Deserialize;
use serde_json::{json, Value};
use tokio::io::{
    AsyncBufRead, AsyncBufReadExt, AsyncRead, AsyncWrite, AsyncWriteExt, BufReader,
};
#[cfg(windows)]
use tokio::net::TcpStream;
#[cfg(unix)]
use tokio::net::UnixStream;
use tonic::Status;

use crate::now_ms;
use crate::pb;

/// How long the edge waits for `rl daemon run` to bind its socket after an autostart.
const AUTOSTART_TIMEOUT: Duration = Duration::from_secs(10);
/// A control reply (start/list/cancel/answer/watch greeting) is one small frame from a local
/// backend. The long-running command stream keeps its own wall clock; a wedged control socket must
/// not pin an RPC forever.
const CONTROL_TIMEOUT: Duration = Duration::from_secs(10);
/// The gRPC edge never lets a backend call hang forever: the daemon enforces its own command wall
/// clock, and this is the small extra slack allowed for the round trip and shutdown.
const BACKEND_SLACK: Duration = Duration::from_secs(5);

/// The resolved Unix socket of the C# launcher core daemon, plus the executable to autostart it.
pub(crate) struct Backend {
    socket: PathBuf,
    rl: PathBuf,
    autostart_timeout: Duration,
    autostart: tokio::sync::Mutex<()>,
}

impl Backend {
    /// Resolves the core daemon socket from the environment, using the same precedence as
    /// `ProductPaths`: an explicit override, then the per-user runtime directory, then durable data.
    pub(crate) fn from_environment(rl: PathBuf) -> Self {
        Self {
            socket: socket_path_from_environment(),
            rl,
            autostart_timeout: AUTOSTART_TIMEOUT,
            autostart: tokio::sync::Mutex::new(()),
        }
    }

    #[cfg(test)]
    pub(crate) fn at(socket: PathBuf, rl: PathBuf, autostart_timeout: Duration) -> Self {
        Self {
            socket,
            rl,
            autostart_timeout,
            autostart: tokio::sync::Mutex::new(()),
        }
    }

    /// The socket this edge talks to, for diagnostics.
    pub(crate) fn socket(&self) -> &Path {
        &self.socket
    }

    /// The launcher core executable this edge starts and the daemon re-enters.
    pub(crate) fn rl(&self) -> &Path {
        &self.rl
    }

    /// Connects to the core daemon, starting it once through `rl daemon run` when the socket is
    /// absent. A daemon that is already listening is never disturbed.
    async fn ensure(&self) -> Result<(), Status> {
        if is_listening(&self.socket).await {
            return Ok(());
        }
        // Serialize autostarts: one request starts the core while the others wait for its socket.
        // The guard is dropped before this function returns, so a later crash is retryable.
        let _autostart = self.autostart.lock().await;
        if is_listening(&self.socket).await {
            return Ok(());
        }
        // Best effort: if this fails, the wait below reports the actual unavailability.
        let _ = self.spawn_core();
        let deadline = tokio::time::Instant::now() + self.autostart_timeout;
        loop {
            if is_listening(&self.socket).await {
                return Ok(());
            }
            if tokio::time::Instant::now() >= deadline {
                break;
            }
            tokio::time::sleep(Duration::from_millis(50)).await;
        }
        Err(Status::unavailable(format!(
            "the launcher core daemon is not running at '{}'; start it with `rl daemon start`",
            self.socket.display()
        )))
    }

    fn spawn_core(&self) -> std::io::Result<()> {
        use std::process::{Command, Stdio};
        // Detached from the edge's stdio so a long-lived daemon never holds a pipe of ours open.
        Command::new(&self.rl)
            .arg("daemon")
            .arg("run")
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
            .map(|_| ())
    }

    async fn connect(&self, request: &Value) -> Result<Connection, Status> {
        self.ensure().await?;
        Connection::open(&self.socket, request).await
    }

    /// Runs one command to completion and returns the parsed terminal envelope. The daemon owns the
    /// wall clock; this edge adds a close bound so a wedged backend cannot pin an RPC forever.
    pub(crate) async fn run_command(
        &self,
        argv: &[String],
        timeout: Duration,
    ) -> Result<CommandResultFrame, Status> {
        // The daemon clamps its own wall clock; clamp here too so an absurd environment value can
        // neither overflow the guard below nor fail to deserialize on the other side.
        let seconds = timeout.as_secs().clamp(1, 86_400);
        let request = json!({
            "op": "command",
            "argv": argv,
            "machineReadable": true,
            "promptStream": false,
            "wait": true,
            "timeoutSeconds": seconds,
        });
        let mut connection = self.connect(&request).await?;
        let result = tokio::time::timeout(
            timeout.saturating_add(BACKEND_SLACK),
            async {
            loop {
                match connection.next().await? {
                    Some(frame) if frame.kind == "result" => {
                        return frame.command.ok_or_else(|| {
                            Status::internal(
                                "the launcher core daemon sent a result frame without a result",
                            )
                        });
                    }
                    Some(frame) if frame.kind == "error" => return Err(frame.into_status()),
                    Some(_) => continue,
                    None => {
                        return Err(Status::unavailable(
                            "the launcher core daemon closed the connection before returning a result",
                        ));
                    }
                }
            }
        })
        .await
        .map_err(|_| Status::deadline_exceeded("the launcher core did not answer in time"))??;
        Ok(result)
    }

    /// Starts one live command session and returns once the daemon acknowledged it. The operation
    /// id is chosen by the edge and echoed back, so a surface sees the id it can watch.
    pub(crate) async fn start_command(
        &self,
        operation_id: &str,
        argv: &[String],
        wall_clock: Duration,
    ) -> Result<(), Status> {
        let request = json!({
            "op": "command",
            "operationId": operation_id,
            "argv": argv,
            "machineReadable": true,
            "promptStream": true,
            "wait": false,
            "timeoutSeconds": wall_clock.as_secs(),
        });
        let mut connection = self.connect(&request).await?;
        match Self::next_control(&mut connection).await? {
            Some(frame) if frame.kind == "ack" => Ok(()),
            Some(frame) if frame.kind == "error" => Err(frame.into_status()),
            Some(_) => Err(Status::internal(
                "the launcher core daemon sent an unexpected start acknowledgement",
            )),
            None => Err(Status::unavailable(
                "the launcher core daemon closed the connection before acknowledging the start",
            )),
        }
    }

    /// Lists every operation the core daemon hosts: kernel work and command sessions in one list.
    pub(crate) async fn list(&self) -> Result<Vec<OperationSummaryFrame>, Status> {
        let mut connection = self.connect(&json!({ "op": "list" })).await?;
        match Self::next_control(&mut connection).await? {
            Some(frame) if frame.kind == "ops" => Ok(frame.ops.unwrap_or_default()),
            Some(frame) if frame.kind == "error" => Err(frame.into_status()),
            Some(_) => Err(Status::internal(
                "the launcher core daemon sent an unexpected list frame",
            )),
            None => Err(Status::unavailable(
                "the launcher core daemon closed the connection before listing operations",
            )),
        }
    }

    /// Requests cancellation. A refusal is not a transport error: an unknown or already-finished
    /// operation simply reads as `accepted = false`.
    pub(crate) async fn cancel(&self, operation_id: &str) -> Result<bool, Status> {
        let mut connection = self
            .connect(&json!({ "op": "cancel", "id": operation_id }))
            .await?;
        match Self::next_control(&mut connection).await? {
            Some(frame) if frame.kind == "ack" => Ok(true),
            Some(_) => Ok(false),
            None => Ok(false),
        }
    }

    /// Delivers one prompt answer. An unknown operation is reported as not found; a stale prompt id
    /// is a refusal, exactly as before.
    pub(crate) async fn answer(
        &self,
        operation_id: &str,
        prompt_id: &str,
        confirmed: bool,
        text: &str,
        has_selection: bool,
        selected_index: i32,
    ) -> Result<bool, Status> {
        let mut connection = self
            .connect(&json!({
                "op": "answer",
                "id": operation_id,
                "promptId": prompt_id,
                "confirmed": confirmed,
                "text": text,
                "hasSelection": has_selection,
                "selectedIndex": selected_index,
            }))
            .await?;
        match Self::next_control(&mut connection).await? {
            Some(frame) if frame.kind == "error" => Err(frame.into_status()),
            Some(frame) => Ok(frame.accepted.unwrap_or(false)),
            None => Ok(false),
        }
    }

    /// Reads one control frame with a bound; a backend that accepts the connection and then says
    /// nothing is a deadline failure, not an RPC that never returns.
    pub(crate) async fn next_control(connection: &mut Connection) -> Result<Option<Frame>, Status> {
        tokio::time::timeout(CONTROL_TIMEOUT, connection.next())
            .await
            .map_err(|_| Status::deadline_exceeded("the launcher core did not answer in time"))?
    }

    /// Opens a subscription. The caller reads the greeting (`ack` or `error`) so an unknown
    /// operation becomes a gRPC status before the stream is returned.
    pub(crate) async fn watch(
        &self,
        operation_id: &str,
        after_sequence: i64,
    ) -> Result<Connection, Status> {
        self.connect(&json!({
            "op": "watch",
            "id": operation_id,
            "afterSequence": after_sequence,
        }))
        .await
    }
}

/// One newline-JSON reply connection. The write half is kept alive for the lifetime of the stream so
/// the daemon never mistakes our request half for a closed client.
pub(crate) struct Connection {
    reader: BufReader<Box<dyn AsyncRead + Unpin + Send>>,
    _writer: Box<dyn AsyncWrite + Unpin + Send>,
}

impl Connection {
    async fn open(socket: &Path, request: &Value) -> Result<Self, Status> {
        let mut bytes = serde_json::to_vec(request).map_err(|error| {
            Status::internal(format!("cannot encode a daemon request: {error}"))
        })?;
        bytes.push(b'\n');

        #[cfg(unix)]
        {
            let stream = UnixStream::connect(socket).await.map_err(|error| {
                Status::unavailable(format!(
                    "cannot reach the launcher core daemon at '{}': {error}",
                    socket.display()
                ))
            })?;
            let (read, mut write) = stream.into_split();
            write
                .write_all(&bytes)
                .await
                .map_err(|error| io_status("write", error))?;
            write
                .flush()
                .await
                .map_err(|error| io_status("flush", error))?;
            return Ok(Self {
                reader: BufReader::new(Box::new(read)),
                _writer: Box::new(write),
            });
        }

        #[cfg(windows)]
        {
            let endpoint = read_endpoint(socket).ok_or_else(|| {
                Status::unavailable(format!(
                    "cannot read the launcher core daemon endpoint at '{}'",
                    socket.display()
                ))
            })?;
            let stream = TcpStream::connect((std::net::Ipv4Addr::LOCALHOST, endpoint.port))
                .await
                .map_err(|error| {
                    Status::unavailable(format!(
                        "cannot reach the launcher core daemon at '{}': {error}",
                        socket.display()
                    ))
                })?;
            stream
                .set_nodelay(true)
                .map_err(|error| io_status("configure", error))?;
            let (read, mut write) = tokio::io::split(stream);
            write
                .write_all(format!("{}\n", endpoint.token).as_bytes())
                .await
                .map_err(|error| io_status("authenticate", error))?;
            write
                .write_all(&bytes)
                .await
                .map_err(|error| io_status("write", error))?;
            write
                .flush()
                .await
                .map_err(|error| io_status("flush", error))?;
            return Ok(Self {
                reader: BufReader::new(Box::new(read)),
                _writer: Box::new(write),
            });
        }

        #[allow(unreachable_code)]
        Err(Status::unimplemented(
            "the daemon transport is unavailable on this platform",
        ))
    }

    /// Reads one frame, or None at end of stream.
    pub(crate) async fn next(&mut self) -> Result<Option<Frame>, Status> {
        let Some(line) = read_line_bounded(&mut self.reader, MAX_FRAME_BYTES)
            .await
            .map_err(|error| io_status("read", error))?
        else {
            return Ok(None);
        };
        let trimmed = line.trim_end_matches(['\r', '\n']);
        serde_json::from_str::<Frame>(trimmed)
            .map(Some)
            .map_err(|error| {
                Status::internal(format!(
                    "the launcher core daemon sent an unreadable frame: {error}"
                ))
            })
    }
}

/// One newline-terminated frame, capped before it can grow without bound. A backend that sends an
/// endless line is a broken peer, not a reason for the edge to allocate until the process dies.
// The bound must cover a legitimate worst-case result, not just an endless line. The core retains
// at most 4 MiB of command stdout and 1 MiB of stderr, and re-serializes the parsed stdout into
// both `payloadJson` and `dataJson`; its fields, error text and diagnostics can echo the same
// capture again. A 4 MiB capture is therefore about 2-4 MiB of JSON text per copy, and the frame
// writer expands one byte of `<`, `'`, `"` or a control character into a six-byte `\uXXXX` escape
// (a backslash becomes two bytes), so a frame packed with the worst escaping is several times
// larger again. Even the pathological five-copy, six-fold envelope stays under 64 MiB; that is
// also the core's own `DaemonProtocol.MaximumFrameChars` reader bound, so the edge never refuses a
// frame the core itself would deliver. Anything past this is a broken peer, not a result.
pub(crate) const MAX_FRAME_BYTES: usize = 64 << 20;

pub(crate) async fn read_line_bounded<R>(
    reader: &mut R,
    limit: usize,
) -> std::io::Result<Option<String>>
where
    R: AsyncBufRead + Unpin,
{
    let mut bytes = Vec::new();
    loop {
        let available = reader.fill_buf().await?;
        if available.is_empty() {
            break;
        }
        let take = available
            .iter()
            .position(|byte| *byte == b'\n')
            .map_or(available.len(), |index| index + 1);
        if bytes.len() + take > limit {
            return Err(std::io::Error::new(
                std::io::ErrorKind::InvalidData,
                format!("frame exceeds {limit} bytes"),
            ));
        }
        bytes.extend_from_slice(&available[..take]);
        reader.consume(take);
        if bytes.last() == Some(&b'\n') {
            return decode(bytes).map(Some);
        }
    }
    if bytes.is_empty() {
        Ok(None)
    } else {
        decode(bytes).map(Some)
    }
}

fn decode(bytes: Vec<u8>) -> std::io::Result<String> {
    String::from_utf8(bytes).map_err(|error| {
        std::io::Error::new(
            std::io::ErrorKind::InvalidData,
            format!("frame is not UTF-8: {error}"),
        )
    })
}

fn io_status(verb: &str, error: std::io::Error) -> Status {
    Status::unavailable(format!(
        "the launcher core daemon connection failed during {verb}: {error}"
    ))
}

async fn is_listening(socket: &Path) -> bool {
    #[cfg(unix)]
    {
        if !socket.exists() {
            return false;
        }
        return UnixStream::connect(socket).await.is_ok();
    }
    #[cfg(windows)]
    {
        let Some(endpoint) = read_endpoint(socket) else {
            return false;
        };
        return TcpStream::connect((std::net::Ipv4Addr::LOCALHOST, endpoint.port))
            .await
            .is_ok();
    }
    #[allow(unreachable_code)]
    false
}

#[cfg(windows)]
#[derive(Deserialize)]
struct EndpointRecord {
    port: u16,
    token: String,
}

#[cfg(windows)]
fn read_endpoint(path: &Path) -> Option<EndpointRecord> {
    let text = std::fs::read_to_string(path).ok()?;
    let endpoint: EndpointRecord = serde_json::from_str(&text).ok()?;
    (endpoint.port > 0
        && endpoint.token.len() == 64
        && endpoint.token.bytes().all(|byte| byte.is_ascii_hexdigit()))
    .then_some(endpoint)
}

/// One reply frame. Fields beyond `kind` apply only to the frames that use them, mirroring
/// `DaemonFrame` on the daemon side.
#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct Frame {
    #[serde(rename = "type")]
    pub(crate) kind: String,
    #[serde(default)]
    pub(crate) operation_id: Option<String>,
    #[serde(default)]
    pub(crate) message: Option<String>,
    #[serde(default)]
    pub(crate) sequence: i64,
    #[serde(default)]
    pub(crate) level: Option<String>,
    #[serde(default)]
    pub(crate) progress: Option<ProgressFrame>,
    #[serde(default)]
    pub(crate) command_progress: Option<CommandProgressFrame>,
    #[serde(default)]
    pub(crate) prompt: Option<PromptFrame>,
    #[serde(default)]
    pub(crate) command: Option<CommandResultFrame>,
    #[serde(default)]
    pub(crate) exit_code: Option<i32>,
    #[serde(default)]
    pub(crate) status: Option<String>,
    #[serde(default)]
    pub(crate) error: Option<String>,
    #[serde(default)]
    pub(crate) code: Option<String>,
    #[serde(default)]
    pub(crate) accepted: Option<bool>,
    #[serde(default)]
    pub(crate) ops: Option<Vec<OperationSummaryFrame>>,
}

impl Frame {
    /// Maps an error frame's machine code to the gRPC status the surface has always seen.
    pub(crate) fn into_status(self) -> Status {
        let message = self
            .message
            .unwrap_or_else(|| "the launcher core daemon reported an error".into());
        match self.code.as_deref() {
            Some("not-found") => Status::not_found(message),
            Some("invalid-argument") => Status::invalid_argument(message),
            Some("resource-exhausted") => Status::resource_exhausted(message),
            Some("unavailable") => Status::unavailable(message),
            Some("deadline-exceeded") => Status::deadline_exceeded(message),
            Some("unsupported") => Status::unimplemented(message),
            _ => Status::internal(message),
        }
    }

    /// Converts one event-bearing frame to the gRPC event, or None for frames the wire defines but
    /// that carry no surface event.
    pub(crate) fn into_event(self) -> Option<pb::Event> {
        let operation_id = self.operation_id.unwrap_or_default();
        let sequence = self.sequence;
        let kind = match self.kind.as_str() {
            "log" => Some(pb::event::Kind::Log(pb::LogLine {
                level: self.level.unwrap_or_else(|| "info".into()),
                message: self.message.unwrap_or_default(),
            })),
            "progress" => self
                .progress
                .map(|progress| pb::event::Kind::Progress(progress.into_proto()))
                .or_else(|| {
                    self.command_progress
                        .map(|progress| pb::event::Kind::Progress(progress.into_proto()))
                }),
            "prompt" => self
                .prompt
                .map(|prompt| pb::event::Kind::Prompt(prompt.into_proto())),
            "result" => self
                .command
                .map(|result| pb::event::Kind::Command(result.into_proto())),
            "finished" => Some(pb::event::Kind::Finished(pb::OperationFinished {
                status: self.status.unwrap_or_default(),
                error: self.error.unwrap_or_default(),
                exit_code: i64::from(self.exit_code.unwrap_or(0)),
            })),
            _ => None,
        };
        kind.map(|kind| pb::Event {
            operation_id,
            sequence,
            occurred_at_ms: now_ms(),
            kind: Some(kind),
        })
    }
}

/// One kernel progress snapshot, as the C# `OperationProgress` record serializes it.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct ProgressFrame {
    #[serde(default)]
    pub(crate) stage_key: Option<String>,
    #[serde(default)]
    pub(crate) stage: Option<String>,
    #[serde(default)]
    pub(crate) fraction: f64,
    #[serde(default)]
    pub(crate) completed_files: i64,
    #[serde(default)]
    pub(crate) total_files: i64,
    #[serde(default)]
    pub(crate) completed_bytes: i64,
    #[serde(default)]
    pub(crate) total_bytes: i64,
    #[serde(default)]
    pub(crate) current_item: Option<String>,
}

impl ProgressFrame {
    fn into_proto(self) -> pb::Progress {
        pb::Progress {
            stage_key: self.stage_key.unwrap_or_default(),
            stage: self.stage.unwrap_or_default(),
            fraction: self.fraction.clamp(0.0, 1.0),
            completed_files: self.completed_files,
            total_files: self.total_files,
            completed_bytes: self.completed_bytes,
            total_bytes: self.total_bytes,
            current_item: self.current_item.unwrap_or_default(),
        }
    }
}

/// One progress line a command wrote to standard error.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct CommandProgressFrame {
    #[serde(default)]
    pub(crate) stage_key: String,
    #[serde(default)]
    pub(crate) stage: String,
    #[serde(default)]
    pub(crate) fraction: f64,
    #[serde(default)]
    pub(crate) completed_files: i64,
    #[serde(default)]
    pub(crate) total_files: i64,
    #[serde(default)]
    pub(crate) completed_bytes: i64,
    #[serde(default)]
    pub(crate) total_bytes: i64,
    #[serde(default)]
    pub(crate) current_item: String,
}

impl CommandProgressFrame {
    fn into_proto(self) -> pb::Progress {
        pb::Progress {
            stage_key: self.stage_key,
            stage: self.stage,
            fraction: self.fraction.clamp(0.0, 1.0),
            completed_files: self.completed_files,
            total_files: self.total_files,
            completed_bytes: self.completed_bytes,
            total_bytes: self.total_bytes,
            current_item: self.current_item,
        }
    }
}

/// One parsed prompt a command is waiting on.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct PromptFrame {
    #[serde(default)]
    pub(crate) prompt_id: String,
    #[serde(default)]
    pub(crate) kind: String,
    #[serde(default)]
    pub(crate) label: String,
    #[serde(default)]
    pub(crate) default_text: String,
    #[serde(default)]
    pub(crate) default_confirmed: bool,
    #[serde(default)]
    pub(crate) options: Vec<String>,
    #[serde(default)]
    pub(crate) default_index: i32,
    #[serde(default)]
    pub(crate) lines: Vec<String>,
    #[serde(default)]
    pub(crate) requires_answer: bool,
}

impl PromptFrame {
    fn into_proto(self) -> pb::PromptRequest {
        pb::PromptRequest {
            prompt_id: self.prompt_id,
            kind: self.kind,
            label: self.label,
            default_text: self.default_text,
            default_confirmed: self.default_confirmed,
            options: self.options,
            default_index: self.default_index,
            lines: self.lines,
            requires_answer: self.requires_answer,
        }
    }
}

/// The parsed terminal envelope of one command.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct CommandResultFrame {
    #[serde(default)]
    pub(crate) succeeded: bool,
    #[serde(default)]
    pub(crate) fields: Vec<CommandFieldFrame>,
    #[serde(default)]
    pub(crate) payload_json: String,
    #[serde(default)]
    pub(crate) data_json: String,
    #[serde(default)]
    pub(crate) error: String,
    #[serde(default)]
    pub(crate) exit_code: i32,
    #[serde(default)]
    pub(crate) payload_type: String,
    #[serde(default)]
    pub(crate) schema_version: i32,
    #[serde(default)]
    pub(crate) diagnostics: Option<Vec<CommandDiagnosticFrame>>,
}

/// One machine-readable failure detail, mirroring the proto Diagnostic.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct CommandDiagnosticFrame {
    #[serde(default)]
    pub(crate) code: String,
    #[serde(default)]
    pub(crate) severity: String,
    #[serde(default)]
    pub(crate) message: String,
    #[serde(default)]
    pub(crate) hint: Option<String>,
    #[serde(default)]
    pub(crate) next: Vec<String>,
}

impl CommandResultFrame {
    pub(crate) fn into_proto(self) -> pb::CommandResult {
        pb::CommandResult {
            succeeded: self.succeeded,
            fields: self
                .fields
                .into_iter()
                .map(|field| pb::CommandField {
                    label: field.label,
                    value: field.value,
                })
                .collect(),
            payload_json: self.payload_json,
            data_json: self.data_json,
            error: self.error,
            exit_code: self.exit_code,
            payload_type: self.payload_type,
            schema_version: self.schema_version,
            diagnostics: self
                .diagnostics
                .unwrap_or_default()
                .into_iter()
                .map(|diagnostic| pb::Diagnostic {
                    code: diagnostic.code,
                    severity: diagnostic.severity,
                    message: diagnostic.message,
                    hint: diagnostic.hint.unwrap_or_default(),
                    next: diagnostic.next,
                })
                .collect(),
        }
    }
}

/// One label/value row of a command result.
#[derive(Debug, Deserialize)]
pub(crate) struct CommandFieldFrame {
    #[serde(default)]
    pub(crate) label: String,
    #[serde(default)]
    pub(crate) value: String,
}

/// One hosted operation, kernel or command, as the merged list returns it.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct OperationSummaryFrame {
    #[serde(default)]
    pub(crate) operation_id: String,
    #[serde(default)]
    pub(crate) title: String,
    #[serde(default)]
    pub(crate) status: String,
    #[serde(default)]
    pub(crate) started_at_unix_ms: i64,
    #[serde(default)]
    pub(crate) completed_at_unix_ms: i64,
    #[serde(default)]
    pub(crate) last_sequence: i64,
}

/// The endpoint the core daemon listens on, resolved exactly like
/// `ProductPaths.DaemonSocket`.
#[cfg(unix)]
pub(crate) fn socket_path_from_environment() -> PathBuf {
    socket_path(
        std::env::var("ROOK_RL_DAEMON_SOCKET").ok(),
        std::env::var("XDG_RUNTIME_DIR").ok(),
        std::env::var("XDG_DATA_HOME").ok(),
        std::env::var("HOME").ok(),
        std::env::var("RL_PROFILE").ok(),
    )
}

/// Windows publishes a loopback endpoint record under the local application-data root. The
/// installer keeps binaries and runtime state there; only small configuration roams.
#[cfg(windows)]
pub(crate) fn socket_path_from_environment() -> PathBuf {
    if let Some(value) = non_empty(std::env::var("RL_PROFILE").ok()) {
        return PathBuf::from(value).join("run/rook/daemon.endpoint");
    }
    if let Some(value) = non_empty(std::env::var("ROOK_RL_DAEMON_SOCKET").ok()) {
        return PathBuf::from(value);
    }
    let data = std::env::var("LOCALAPPDATA")
        .ok()
        .filter(|value| !value.trim().is_empty())
        .or_else(|| {
            std::env::var("USERPROFILE")
                .ok()
                .filter(|value| !value.trim().is_empty())
                .map(|home| format!("{home}\\AppData\\Local"))
        })
        .unwrap_or_else(|| ".".into());
    PathBuf::from(data).join("rook/run/daemon.endpoint")
}

#[cfg(unix)]
pub(crate) fn socket_path(
    configured: Option<String>,
    runtime: Option<String>,
    data: Option<String>,
    home: Option<String>,
    profile: Option<String>,
) -> PathBuf {
    if let Some(value) = non_empty(profile) {
        return PathBuf::from(value).join("run/rook/daemon.sock");
    }
    if let Some(value) = non_empty(configured) {
        return PathBuf::from(value);
    }
    if let Some(value) = absolute(runtime) {
        return PathBuf::from(value).join("rook/daemon.sock");
    }
    let data = absolute(data)
        .or_else(|| non_empty(home).map(|home| format!("{home}/.local/share")))
        .unwrap_or_else(|| "/tmp".into());
    PathBuf::from(data).join("rook/run/daemon.sock")
}

fn non_empty(value: Option<String>) -> Option<String> {
    value.filter(|value| !value.trim().is_empty())
}

#[cfg(unix)]
fn absolute(value: Option<String>) -> Option<String> {
    non_empty(value).filter(|value| Path::new(value).is_absolute())
}
