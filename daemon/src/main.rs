//! The local gRPC daemon for ReLauncher surfaces.
//!
//! The transport is intentionally thin: durable state and real effects stay in
//! the existing `rl` core. This process adapts the core's JSON product contract
//! and its declared command catalog to the versioned gRPC contract the Flutter
//! shell speaks. It never invents an installed instance or a successful launch
//! when the core did not report one.
//!
//! The daemon knows no game. `RunCommand`/`StartCommand` execute whatever
//! product commands the installed modules declare; the overview read is the
//! same module-neutral snapshot the CLI prints.

#![allow(clippy::doc_lazy_continuation)]

use std::collections::HashMap;
use std::net::SocketAddr;
use std::path::PathBuf;
use std::pin::Pin;
use std::process::Stdio;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use futures_util::{Stream, StreamExt};
use serde::Deserialize;
use serde_json::Value;
use tokio::io::{AsyncBufReadExt, AsyncReadExt, BufReader};
use tokio::process::Command;
use tokio::sync::{broadcast, oneshot};
use tokio_stream::wrappers::BroadcastStream;
use tonic::transport::Server;
use tonic::{Request, Response, Status};

pub mod pb {
    tonic::include_proto!("relauncher.v1");
}

use pb::launcher_service_server::{LauncherService, LauncherServiceServer};
use pb::{
    Account, CancelOperationRequest, CancelOperationResponse, CommandField, CommandResult, Event,
    Game, GetOverviewRequest, HelloRequest, HelloResponse, Instance, JavaPolicy, LaunchSettings,
    Loader, LogLine, OperationFinished, Progress, RunCommandRequest, ServerSettings,
    StartCommandRequest, StartOperationResponse, Step, WatchEventsRequest, WindowSettings,
};

const PROTOCOL_VERSION: i32 = 3;
const SCHEMA_VERSION: i32 = 1;
const EVENT_CAPACITY: usize = 512;
const COMMAND_TIMEOUT: Duration = Duration::from_secs(180);
const EVENT_START_DELAY: Duration = Duration::from_millis(150);

#[derive(Clone)]
struct RelaunchDaemon {
    state: Arc<Mutex<State>>,
    events: broadcast::Sender<Event>,
    core: Core,
}

struct State {
    operations: HashMap<String, Arc<Operation>>,
}

struct Operation {
    id: String,
    label: String,
    sequence: AtomicU64,
    cancel: Mutex<Option<oneshot::Sender<()>>>,
}

impl Operation {
    fn command(id: String, argv: &[String]) -> Arc<Self> {
        Arc::new(Self {
            id,
            label: format!("rl {}", argv.join(" ")),
            sequence: AtomicU64::new(0),
            cancel: Mutex::new(None),
        })
    }

    fn next_sequence(&self) -> i64 {
        self.sequence.fetch_add(1, Ordering::Relaxed) as i64 + 1
    }
}

#[tonic::async_trait]
impl LauncherService for RelaunchDaemon {
    async fn hello(
        &self,
        _request: Request<HelloRequest>,
    ) -> Result<Response<HelloResponse>, Status> {
        Ok(Response::new(HelloResponse {
            protocol_version: PROTOCOL_VERSION,
            daemon_version: format!("relaunchd-{}", env!("CARGO_PKG_VERSION")),
            schema_version: SCHEMA_VERSION,
        }))
    }

    async fn get_overview(
        &self,
        _request: Request<GetOverviewRequest>,
    ) -> Result<Response<pb::Overview>, Status> {
        Ok(Response::new(self.core.overview().await?))
    }

    async fn run_command(
        &self,
        request: Request<RunCommandRequest>,
    ) -> Result<Response<CommandResult>, Status> {
        let argv = request.into_inner().argv;
        validate_command(&argv)?;
        Ok(Response::new(self.core.run_command(&argv).await?))
    }

    async fn start_command(
        &self,
        request: Request<StartCommandRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let argv = request.into_inner().argv;
        validate_command(&argv)?;
        let id = self.start_cli_command(argv).await?;
        Ok(Response::new(StartOperationResponse { operation_id: id }))
    }

    async fn cancel_operation(
        &self,
        request: Request<CancelOperationRequest>,
    ) -> Result<Response<CancelOperationResponse>, Status> {
        let id = request.into_inner().operation_id;
        let cancel = {
            let state = self
                .state
                .lock()
                .map_err(|_| Status::internal("state poisoned"))?;
            state.operations.get(&id).and_then(|operation| {
                operation
                    .cancel
                    .lock()
                    .ok()
                    .and_then(|mut sender| sender.take())
            })
        };
        let accepted = cancel.is_some();
        if let Some(sender) = cancel {
            let _ = sender.send(());
        }
        Ok(Response::new(CancelOperationResponse { accepted }))
    }

    type WatchEventsStream = Pin<Box<dyn Stream<Item = Result<Event, Status>> + Send + 'static>>;

    async fn watch_events(
        &self,
        request: Request<WatchEventsRequest>,
    ) -> Result<Response<Self::WatchEventsStream>, Status> {
        let request = request.into_inner();
        let operation_id = request.operation_id;
        let after_sequence = request.after_sequence;
        let receiver = self.events.subscribe();
        let stream = BroadcastStream::new(receiver).filter_map(move |message| {
            let operation_id = operation_id.clone();
            async move {
                match message {
                    Ok(event)
                        if (operation_id.is_empty() || event.operation_id == operation_id)
                            && event.sequence > after_sequence =>
                    {
                        Some(Ok(event))
                    }
                    Ok(_) => None,
                    Err(tokio_stream::wrappers::errors::BroadcastStreamRecvError::Lagged(_)) => {
                        None
                    }
                }
            }
        });
        Ok(Response::new(Box::pin(stream)))
    }
}

impl RelaunchDaemon {
    fn new(core: Core) -> Self {
        let (events, _) = broadcast::channel(EVENT_CAPACITY);
        Self {
            state: Arc::new(Mutex::new(State {
                operations: HashMap::new(),
            })),
            events,
            core,
        }
    }

    fn register_operation(&self, operation: &Arc<Operation>) {
        if let Ok(mut state) = self.state.lock() {
            state
                .operations
                .insert(operation.id.clone(), Arc::clone(operation));
        }
    }

    fn finish_operation(&self, operation_id: &str) {
        if let Ok(mut state) = self.state.lock() {
            state.operations.remove(operation_id);
        }
    }

    fn emit(&self, event: Event) {
        let _ = self.events.send(event);
    }

    async fn start_cli_command(&self, argv: Vec<String>) -> Result<String, Status> {
        let mut command = Command::new(&self.core.rl);
        command
            .arg("--json")
            .arg("--no-color")
            .args(&argv)
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .kill_on_drop(true)
            .env("NO_COLOR", "1")
            .env("RL_PROGRESS_STREAM", "1");
        let child = command.spawn().map_err(|error| {
            Status::unavailable(format!(
                "cannot run the launcher core at '{}': {error}",
                self.core.rl.display()
            ))
        })?;
        let id = format!("command-{}-{}", now_nanos(), sanitize_id(&argv.join("-")));
        let operation = Operation::command(id.clone(), &argv);
        let (cancel_sender, cancel_receiver) = oneshot::channel();
        if let Ok(mut sender) = operation.cancel.lock() {
            *sender = Some(cancel_sender);
        }
        self.register_operation(&operation);
        let daemon = self.clone();
        tokio::spawn(async move {
            daemon
                .stream_child(operation, child, cancel_receiver)
                .await;
        });
        Ok(id)
    }

    fn emit_stderr_line(
        &self,
        operation: &Operation,
        line: String,
        stderr_lines: &mut Vec<String>,
    ) {
        if let Some(progress) = parse_progress_line(&line) {
            self.emit(Event {
                operation_id: operation.id.clone(),
                sequence: operation.next_sequence(),
                occurred_at_ms: now_ms(),
                kind: Some(pb::event::Kind::Progress(progress)),
            });
            return;
        }
        if line.trim().is_empty() {
            return;
        }
        stderr_lines.push(line.clone());
        self.emit_log(operation, "info", line);
    }

    async fn stream_child(
        &self,
        operation: Arc<Operation>,
        mut child: tokio::process::Child,
        mut cancel: oneshot::Receiver<()>,
    ) {
        // The surface receives the operation id from StartCommand only after this
        // task is spawned. Let that round trip finish before the first event so the
        // UI can associate the stream with the operation.
        tokio::time::sleep(EVENT_START_DELAY).await;
        self.emit_log(&operation, "info", format!("Running {}", operation.label));

        let mut stdout = child.stdout.take();
        let stdout_task = tokio::spawn(async move {
            let mut bytes = Vec::new();
            if let Some(stream) = stdout.as_mut() {
                let _ = stream.read_to_end(&mut bytes).await;
            }
            bytes
        });
        let mut stderr = child
            .stderr
            .take()
            .map(|stderr| BufReader::new(stderr).lines());
        let mut stderr_lines = Vec::new();
        let mut stderr_open = stderr.is_some();
        let mut cancelled = false;
        let status = loop {
            tokio::select! {
                _ = &mut cancel, if !cancelled => {
                    cancelled = true;
                    break None;
                }
                line = async {
                    match stderr.as_mut() {
                        Some(lines) => lines.next_line().await,
                        None => Ok(None),
                    }
                }, if stderr_open => {
                    match line {
                        Ok(Some(line)) => {
                            self.emit_stderr_line(&operation, line, &mut stderr_lines);
                        }
                        Ok(None) => stderr_open = false,
                        Err(error) => {
                            self.emit_log(
                                &operation,
                                "error",
                                format!("The command error stream failed: {error}"),
                            );
                            stderr_open = false;
                        }
                    }
                }
                waited = child.wait() => break Some(waited),
            }
        };

        if cancelled || status.is_none() {
            drop(child);
            stdout_task.abort();
            self.emit_finished(&operation, "cancelled", "Cancelled by the person.", 1);
            self.finish_operation(&operation.id);
            return;
        }

        let exit = match status.unwrap() {
            Ok(exit) => exit,
            Err(error) => {
                self.emit_finished(
                    &operation,
                    "failed",
                    &format!("The command could not be waited for: {error}"),
                    1,
                );
                self.finish_operation(&operation.id);
                return;
            }
        };
        // A child may exit immediately after writing its final stderr line. Drain
        // the pipe before parsing stdout so a device-code instruction or terminal
        // progress frame is not lost in the race between `wait` and the next read.
        if let Some(lines) = stderr.as_mut() {
            while let Ok(Some(line)) = lines.next_line().await {
                self.emit_stderr_line(&operation, line, &mut stderr_lines);
            }
        }
        let stdout = stdout_task.await.unwrap_or_default();
        let stderr_text = stderr_lines.join("\n");
        let result = command_result_from_output(&stdout, &stderr_text, exit.code());
        let succeeded = result.succeeded;
        self.emit(Event {
            operation_id: operation.id.clone(),
            sequence: operation.next_sequence(),
            occurred_at_ms: now_ms(),
            kind: Some(pb::event::Kind::Command(result.clone())),
        });
        self.emit_finished(
            &operation,
            if succeeded { "succeeded" } else { "failed" },
            &result.error,
            if succeeded { 0 } else { i64::from(result.exit_code) },
        );
        self.finish_operation(&operation.id);
    }

    fn emit_log(&self, operation: &Operation, level: &str, message: String) {
        self.emit(Event {
            operation_id: operation.id.clone(),
            sequence: operation.next_sequence(),
            occurred_at_ms: now_ms(),
            kind: Some(pb::event::Kind::Log(LogLine {
                level: level.into(),
                message,
            })),
        });
    }

    fn emit_finished(&self, operation: &Operation, status: &str, error: &str, exit_code: i64) {
        self.emit(Event {
            operation_id: operation.id.clone(),
            sequence: operation.next_sequence(),
            occurred_at_ms: now_ms(),
            kind: Some(pb::event::Kind::Finished(OperationFinished {
                status: status.into(),
                error: error.into(),
                exit_code,
            })),
        });
    }
}

/// The small adapter over the existing `rl` binary. Every read is a bounded
/// process call; every long effect is a streamed child that the surface can
/// cancel by operation id.
#[derive(Clone)]
struct Core {
    rl: PathBuf,
}

impl Core {
    fn from_environment() -> Self {
        Self { rl: rl_binary() }
    }

    async fn overview(&self) -> Result<pb::Overview, Status> {
        let payload = self.run_json(&["overview"]).await?;
        let overview: OverviewPayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned an overview this daemon cannot read: {error}"
            ))
        })?;
        Ok(overview.into_proto())
    }

    async fn run_command(&self, argv: &[String]) -> Result<CommandResult, Status> {
        let mut command = Command::new(&self.rl);
        command
            .arg("--json")
            .arg("--no-color")
            .args(argv)
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .kill_on_drop(true)
            .env("NO_COLOR", "1");
        let output = tokio::time::timeout(COMMAND_TIMEOUT, command.output())
            .await
            .map_err(|_| Status::deadline_exceeded("the launcher core did not answer in time"))?
            .map_err(|error| {
                Status::unavailable(format!(
                    "cannot run the launcher core at '{}': {error}",
                    self.rl.display()
                ))
            })?;
        let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
        Ok(command_result_from_output(
            &output.stdout,
            &stderr,
            output.status.code(),
        ))
    }

    async fn run_json(&self, args: &[&str]) -> Result<Value, Status> {
        let envelope = self.run_envelope(args).await?;
        envelope
            .data
            .payload
            .ok_or_else(|| Status::internal("the launcher core returned no payload"))
    }

    async fn run_envelope(&self, args: &[&str]) -> Result<Envelope, Status> {
        let mut command = Command::new(&self.rl);
        command
            .arg("--json")
            .arg("--no-color")
            .args(args)
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .kill_on_drop(true)
            .env("NO_COLOR", "1");
        let output = tokio::time::timeout(COMMAND_TIMEOUT, command.output())
            .await
            .map_err(|_| Status::deadline_exceeded("the launcher core did not answer in time"))?
            .map_err(|error| {
                Status::unavailable(format!(
                    "cannot run the launcher core at '{}': {error}",
                    self.rl.display()
                ))
            })?;
        let envelope = serde_json::from_slice::<Envelope>(&output.stdout).ok();
        if !output.status.success() {
            let message = envelope
                .as_ref()
                .and_then(envelope_error)
                .or_else(|| {
                    let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                    (!stderr.is_empty()).then_some(stderr)
                })
                .unwrap_or_else(|| format!("the launcher core exited with {}", output.status));
            return Err(Status::failed_precondition(message));
        }
        let envelope = envelope.ok_or_else(|| {
            let stdout = String::from_utf8_lossy(&output.stdout);
            let stderr = String::from_utf8_lossy(&output.stderr);
            Status::internal(format!(
                "the launcher core did not return JSON: {}",
                truncate(&format!("{stdout} {stderr}"), 300)
            ))
        })?;
        if !envelope.status.eq_ignore_ascii_case("success") || !envelope.data.succeeded {
            return Err(Status::failed_precondition(
                envelope_error(&envelope)
                    .unwrap_or_else(|| "the launcher core refused the request".into()),
            ));
        }
        Ok(envelope)
    }
}

fn parse_progress_line(line: &str) -> Option<Progress> {
    if !line.starts_with('{') {
        return None;
    }
    let frame: ProgressLine = serde_json::from_str(line).ok()?;
    if frame.kind != "progress" {
        return None;
    }
    Some(Progress {
        stage_key: frame.stage_key.unwrap_or_default(),
        stage: frame.stage.unwrap_or_default(),
        fraction: frame.fraction.clamp(0.0, 1.0),
        completed_files: frame.completed_files,
        total_files: frame.total_files,
        completed_bytes: frame.completed_bytes,
        total_bytes: frame.total_bytes,
        current_item: frame.current_item.unwrap_or_default(),
    })
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ProgressLine {
    #[serde(rename = "type", default)]
    kind: String,
    #[serde(default)]
    stage_key: Option<String>,
    #[serde(default)]
    stage: Option<String>,
    #[serde(default)]
    fraction: f64,
    #[serde(default)]
    completed_files: i64,
    #[serde(default)]
    total_files: i64,
    #[serde(default)]
    completed_bytes: i64,
    #[serde(default)]
    total_bytes: i64,
    #[serde(default)]
    current_item: Option<String>,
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
        return Err(Status::invalid_argument("a command name is empty or too long"));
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

fn command_result_from_output(
    stdout: &[u8],
    stderr: &str,
    exit_code: Option<i32>,
) -> CommandResult {
    let parsed = serde_json::from_slice::<Value>(stdout).ok();
    let Some(value) = parsed else {
        let text = String::from_utf8_lossy(stdout);
        return CommandResult {
            succeeded: false,
            fields: Vec::new(),
            payload_json: String::new(),
            data_json: String::new(),
            error: format!(
                "The launcher core did not return JSON: {}",
                truncate(format!("{text} {stderr}").trim(), 400)
            ),
            exit_code: exit_code.unwrap_or(1),
        };
    };
    let data = value.get("data").cloned().unwrap_or(Value::Null);
    let succeeded = value
        .get("status")
        .and_then(Value::as_str)
        .is_some_and(|status| status.eq_ignore_ascii_case("success"))
        && data
            .get("succeeded")
            .and_then(Value::as_bool)
            .unwrap_or(false);
    let fields = data
        .get("fields")
        .and_then(Value::as_array)
        .into_iter()
        .flatten()
        .filter_map(|field| {
            Some(CommandField {
                label: field.get("label")?.as_str()?.to_string(),
                value: field
                    .get("value")
                    .and_then(Value::as_str)
                    .unwrap_or_default()
                    .to_string(),
            })
        })
        .collect();
    let payload = data.get("payload").filter(|payload| !payload.is_null());
    let error = if succeeded {
        String::new()
    } else {
        command_error(&data, stderr)
            .unwrap_or_else(|| "the launcher core refused the command".into())
    };
    CommandResult {
        succeeded,
        fields,
        payload_json: payload.map_or_else(String::new, Value::to_string),
        data_json: if data.is_null() {
            String::new()
        } else {
            data.to_string()
        },
        error,
        exit_code: value
            .get("exitCode")
            .and_then(Value::as_i64)
            .map(|code| code as i32)
            .or(exit_code)
            .unwrap_or(if succeeded { 0 } else { 1 }),
    }
}

fn command_error(data: &Value, stderr: &str) -> Option<String> {
    let fields = data.get("fields")?.as_array()?;
    let field = |label: &str| {
        fields
            .iter()
            .find(|field| field.get("label").and_then(Value::as_str) == Some(label))
            .and_then(|field| field.get("value"))
            .and_then(Value::as_str)
            .map(str::trim)
            .filter(|value| !value.is_empty())
    };
    let error = field("Error")
        .or_else(|| field("Error code"))
        .or_else(|| field("Refusal"))
        .or_else(|| field("Launch"));
    if let Some(error) = error {
        if let Some(next) = field("Next") {
            return Some(format!("{error} Next: {next}"));
        }
        return Some(error.to_string());
    }
    (!stderr.is_empty()).then(|| stderr.to_string())
}

fn envelope_error(envelope: &Envelope) -> Option<String> {
    let fields = &envelope.data.fields;
    let error = fields
        .iter()
        .find(|field| field.label == "Error")?
        .value
        .trim();
    if error.is_empty() {
        return None;
    }
    let next = fields
        .iter()
        .find(|field| field.label == "Next")
        .map(|field| field.value.trim())
        .filter(|value| !value.is_empty());
    Some(match next {
        Some(next) => format!("{error} Next: {next}"),
        None => error.to_string(),
    })
}

fn truncate(value: &str, max: usize) -> String {
    let mut result: String = value.chars().take(max).collect();
    if value.chars().count() > max {
        result.push('…');
    }
    result
}

fn rl_binary() -> PathBuf {
    if let Ok(value) = std::env::var("RELAUNCH_RL") {
        if !value.trim().is_empty() {
            return PathBuf::from(value);
        }
    }
    for candidate in [
        "artifacts/rl-publish/rl",
        "launcher/artifacts/rl-publish/rl",
        "../launcher/artifacts/rl-publish/rl",
        "../artifacts/rl-publish/rl",
        "../../artifacts/rl-publish/rl",
    ] {
        let path = PathBuf::from(candidate);
        if path.is_file() {
            return path;
        }
    }
    if let Ok(executable) = std::env::current_exe() {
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

#[derive(Deserialize)]
struct Envelope {
    #[serde(default)]
    status: String,
    #[serde(default)]
    data: EnvelopeData,
}

#[derive(Deserialize, Default)]
struct EnvelopeData {
    #[serde(default)]
    succeeded: bool,
    #[serde(default)]
    fields: Vec<EnvelopeField>,
    #[serde(default)]
    payload: Option<Value>,
}

#[derive(Deserialize)]
struct EnvelopeField {
    #[serde(default)]
    label: String,
    #[serde(default)]
    value: String,
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct OverviewPayload {
    #[serde(default)]
    accounts: Vec<AccountPayload>,
    #[serde(default)]
    selected_account_id: Option<String>,
    #[serde(default)]
    games: Vec<GamePayload>,
}

impl OverviewPayload {
    fn into_proto(self) -> pb::Overview {
        pb::Overview {
            schema_version: SCHEMA_VERSION,
            accounts: self
                .accounts
                .into_iter()
                .map(AccountPayload::into_proto)
                .collect(),
            selected_account_id: self.selected_account_id.unwrap_or_default(),
            games: self
                .games
                .into_iter()
                .map(GamePayload::into_proto)
                .collect(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct AccountPayload {
    #[serde(default)]
    id: String,
    #[serde(default)]
    provider: String,
    #[serde(default)]
    username: String,
    #[serde(default)]
    offline: bool,
    #[serde(default)]
    selected: bool,
}

impl AccountPayload {
    fn into_proto(self) -> Account {
        Account {
            id: self.id,
            provider: self.provider,
            username: self.username,
            offline: self.offline,
            selected: self.selected,
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct GamePayload {
    #[serde(default)]
    id: String,
    #[serde(default)]
    display_name: String,
    #[serde(default)]
    ready: bool,
    #[serde(default)]
    summary: String,
    #[serde(default)]
    next: Option<String>,
    #[serde(default)]
    steps: Vec<StepPayload>,
    #[serde(default)]
    selected_account_id: Option<String>,
    #[serde(default)]
    selected_instance_id: Option<String>,
    #[serde(default)]
    instances: Vec<InstancePayload>,
    #[serde(default)]
    tracks_instances: bool,
}

impl GamePayload {
    fn into_proto(self) -> Game {
        Game {
            id: self.id,
            name: self.display_name,
            ready: self.ready,
            summary: self.summary,
            next: self.next.unwrap_or_default(),
            steps: self
                .steps
                .into_iter()
                .map(StepPayload::into_proto)
                .collect(),
            selected_account_id: self.selected_account_id.unwrap_or_default(),
            selected_instance_id: self.selected_instance_id.unwrap_or_default(),
            instances: self
                .instances
                .into_iter()
                .map(InstancePayload::into_proto)
                .collect(),
            tracks_instances: self.tracks_instances,
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct StepPayload {
    #[serde(default)]
    label: String,
    #[serde(default)]
    done: bool,
    #[serde(default)]
    command: Option<String>,
}

impl StepPayload {
    fn into_proto(self) -> Step {
        Step {
            label: self.label,
            done: self.done,
            command: self.command.unwrap_or_default(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct InstancePayload {
    #[serde(default)]
    id: String,
    #[serde(default)]
    name: String,
    #[serde(default)]
    game_id: String,
    #[serde(default)]
    game_version: String,
    #[serde(default)]
    loader: Option<LoaderPayload>,
    #[serde(default)]
    selected: bool,
    #[serde(default)]
    installed: bool,
    #[serde(default)]
    pending_install: bool,
    #[serde(default)]
    account_id: Option<String>,
    #[serde(default)]
    java: Option<JavaPayload>,
    #[serde(default)]
    launch: Option<LaunchPayload>,
}

impl InstancePayload {
    fn into_proto(self) -> Instance {
        Instance {
            id: self.id,
            name: self.name,
            game_id: self.game_id,
            game_version: self.game_version,
            loader: Some(
                self.loader
                    .map(LoaderPayload::into_proto)
                    .unwrap_or_default(),
            ),
            selected: self.selected,
            installed: self.installed,
            pending_install: self.pending_install,
            account_id: self.account_id.unwrap_or_default(),
            java: Some(
                self.java
                    .map(JavaPayload::into_proto)
                    .unwrap_or_default(),
            ),
            launch: Some(
                self.launch
                    .map(LaunchPayload::into_proto)
                    .unwrap_or_default(),
            ),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct JavaPayload {
    #[serde(default)]
    mode: String,
    #[serde(default)]
    target: Option<String>,
    #[serde(default)]
    required_major: Option<i32>,
}

impl JavaPayload {
    fn into_proto(self) -> JavaPolicy {
        JavaPolicy {
            mode: self.mode,
            target: self.target.unwrap_or_default(),
            required_major: self.required_major.unwrap_or_default(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct LaunchPayload {
    #[serde(default, rename = "minimumMemoryMiB")]
    minimum_memory_mib: i32,
    #[serde(default, rename = "maximumMemoryMiB")]
    maximum_memory_mib: i32,
    #[serde(default)]
    window: Option<WindowPayload>,
    #[serde(default)]
    server: Option<ServerPayload>,
    #[serde(default)]
    extra_jvm_arguments: Vec<String>,
    #[serde(default)]
    environment_variables: HashMap<String, String>,
    #[serde(default)]
    pre_launch_command: Option<String>,
    #[serde(default)]
    post_exit_command: Option<String>,
}

impl LaunchPayload {
    fn into_proto(self) -> LaunchSettings {
        LaunchSettings {
            minimum_memory_mib: self.minimum_memory_mib,
            maximum_memory_mib: self.maximum_memory_mib,
            window: Some(
                self.window
                    .map(WindowPayload::into_proto)
                    .unwrap_or_default(),
            ),
            server: Some(
                self.server
                    .map(ServerPayload::into_proto)
                    .unwrap_or_default(),
            ),
            extra_jvm_arguments: self.extra_jvm_arguments,
            environment_variables: self.environment_variables,
            pre_launch_command: self.pre_launch_command.unwrap_or_default(),
            post_exit_command: self.post_exit_command.unwrap_or_default(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct WindowPayload {
    #[serde(default)]
    width: i32,
    #[serde(default)]
    height: i32,
    #[serde(default)]
    fullscreen: bool,
}

impl WindowPayload {
    fn into_proto(self) -> WindowSettings {
        WindowSettings {
            width: self.width,
            height: self.height,
            fullscreen: self.fullscreen,
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct ServerPayload {
    #[serde(default)]
    address: Option<String>,
    #[serde(default)]
    port: Option<u16>,
}

impl ServerPayload {
    fn into_proto(self) -> ServerSettings {
        ServerSettings {
            address: self.address.unwrap_or_default(),
            port: i32::from(self.port.unwrap_or_default()),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct LoaderPayload {
    #[serde(default)]
    uid: String,
    #[serde(default)]
    name: String,
    #[serde(default)]
    version: String,
}

impl LoaderPayload {
    fn into_proto(self) -> Loader {
        Loader {
            uid: self.uid,
            name: self.name,
            version: self.version,
        }
    }
}

#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    let listen = std::env::args()
        .skip(1)
        .collect::<Vec<_>>()
        .windows(2)
        .find_map(|pair| (pair[0] == "--listen").then(|| pair[1].clone()))
        .or_else(|| std::env::var("RELAUNCHD_LISTEN").ok())
        .unwrap_or_else(|| "127.0.0.1:47654".into());
    let address: SocketAddr = listen.parse()?;
    let core = Core::from_environment();
    println!("relaunchd listening on http://{address}");
    println!("protocol v{PROTOCOL_VERSION}, schema v{SCHEMA_VERSION}");
    println!("core: {}", core.rl.display());
    Server::builder()
        .add_service(LauncherServiceServer::new(RelaunchDaemon::new(core)))
        .serve(address)
        .await?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    static TEST_LOCK: Mutex<()> = Mutex::new(());

    fn fake_core(script: &str) -> (Core, PathBuf) {
        use std::os::unix::fs::PermissionsExt;
        let path = std::env::temp_dir().join(format!(
            "relaunchd-test-{}.sh",
            std::process::id() as u128 + now_nanos()
        ));
        std::fs::write(&path, script).unwrap();
        let mut permissions = std::fs::metadata(&path).unwrap().permissions();
        permissions.set_mode(0o755);
        std::fs::set_permissions(&path, permissions).unwrap();
        (Core { rl: path.clone() }, path)
    }

    async fn wait_for_finish(
        events: &mut broadcast::Receiver<Event>,
    ) -> (Vec<Event>, Event) {
        let deadline = tokio::time::Instant::now() + Duration::from_secs(30);
        let mut seen = Vec::new();
        loop {
            let event = tokio::time::timeout_at(deadline, events.recv())
                .await
                .expect("no event before deadline")
                .expect("event stream closed");
            seen.push(event.clone());
            if matches!(event.kind, Some(pb::event::Kind::Finished(_))) {
                return (seen, event);
            }
        }
    }

    #[tokio::test]
    async fn streamed_command_forwards_stderr_progress_and_the_parsed_result() {
        let _guard = TEST_LOCK.lock().unwrap();
        let (core, script) = fake_core(
            "#!/bin/sh\n\
             echo 'Open: https://example.invalid and enter FAKE-CODE' >&2\n\
             echo '{\"type\":\"progress\",\"status\":\"Running\",\"stage\":\"Downloading\",\"fraction\":0.5}' >&2\n\
             printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true,\"fields\":[{\"label\":\"Instance\",\"value\":\"main\"}]}}'\n",
        );
        let daemon = RelaunchDaemon::new(core);
        let mut events = daemon.events.subscribe();
        let id = daemon
            .start_cli_command(vec!["fake".into()])
            .await
            .expect("command should start");
        let (seen, finished) = wait_for_finish(&mut events).await;
        let _ = std::fs::remove_file(script);
        assert_eq!(finished.operation_id, id);
        match finished.kind {
            Some(pb::event::Kind::Finished(value)) => {
                assert_eq!(value.status, "succeeded");
            }
            _ => panic!("finished event expected"),
        }
        let log = seen
            .iter()
            .filter_map(|event| match &event.kind {
                Some(pb::event::Kind::Log(line)) => Some(line.message.clone()),
                _ => None,
            })
            .find(|message| message.contains("FAKE-CODE"))
            .expect("stderr line should be forwarded");
        assert!(log.contains("FAKE-CODE"), "log was {log}");
        let progress = seen
            .iter()
            .find_map(|event| match &event.kind {
                Some(pb::event::Kind::Progress(progress)) => Some(progress.clone()),
                _ => None,
            })
            .expect("progress frame should be forwarded");
        assert_eq!(progress.stage, "Downloading");
        let command = seen
            .iter()
            .find_map(|event| match &event.kind {
                Some(pb::event::Kind::Command(result)) => Some(result.clone()),
                _ => None,
            })
            .expect("terminal command result should be forwarded");
        assert!(command.succeeded);
        assert_eq!(command.fields[0].value, "main");
    }

    #[tokio::test]
    async fn cancelling_a_streamed_command_reports_cancelled() {
        let _guard = TEST_LOCK.lock().unwrap();
        let (core, script) = fake_core("#!/bin/sh\nsleep 30\n");
        let daemon = RelaunchDaemon::new(core);
        let mut events = daemon.events.subscribe();
        let id = daemon
            .start_cli_command(vec!["sleep".into()])
            .await
            .expect("command should start");
        tokio::time::sleep(Duration::from_millis(400)).await;
        let accepted = daemon
            .cancel_operation(Request::new(CancelOperationRequest {
                operation_id: id.clone(),
            }))
            .await
            .expect("cancel should be accepted")
            .into_inner()
            .accepted;
        assert!(accepted);
        let (_, finished) = wait_for_finish(&mut events).await;
        let _ = std::fs::remove_file(script);
        assert_eq!(finished.operation_id, id);
        match finished.kind {
            Some(pb::event::Kind::Finished(value)) => {
                assert_eq!(value.status, "cancelled");
            }
            _ => panic!("finished event expected"),
        }
    }

    #[test]
    fn command_result_reads_fields_payload_and_custom_data() {
        let stdout = br#"{
            "status": "Success",
            "exitCode": 0,
            "data": {
                "succeeded": true,
                "fields": [{"label": "Instance", "value": "main"}],
                "payload": {"id": "main"},
                "healthy": true
            }
        }"#;
        let result = command_result_from_output(stdout, "", Some(0));
        assert!(result.succeeded);
        assert_eq!(result.fields.len(), 1);
        assert_eq!(result.fields[0].value, "main");
        assert!(result.payload_json.contains("\"id\":\"main\""));
        assert!(result.data_json.contains("\"healthy\":true"));
        assert_eq!(result.exit_code, 0);
    }

    #[test]
    fn refused_command_carries_the_error_and_next_command() {
        let stdout = br#"{
            "status": "Failure",
            "exitCode": 1,
            "data": {
                "succeeded": false,
                "fields": [
                    {"label": "Error", "value": "Instance is missing."},
                    {"label": "Next", "value": "rl minecraft play"}
                ]
            }
        }"#;
        let result = command_result_from_output(stdout, "", Some(1));
        assert!(!result.succeeded);
        assert!(result.error.contains("Instance is missing."));
        assert!(result.error.contains("rl minecraft play"));
        assert_eq!(result.exit_code, 1);
    }

    #[test]
    fn non_json_output_is_a_failure_not_an_empty_success() {
        let result = command_result_from_output(b"not json", "boom", Some(2));
        assert!(!result.succeeded);
        assert!(result.error.contains("did not return JSON"));
        assert!(result.error.contains("boom"));
        assert_eq!(result.exit_code, 2);
    }

    #[test]
    fn progress_frames_are_separate_from_log_lines() {
        let progress = parse_progress_line(
            r#"{"type":"progress","status":"Running","stage":"Downloading","fraction":0.42,"completedFiles":4,"totalFiles":10,"completedBytes":420,"totalBytes":1000}"#,
        )
        .expect("progress frame should parse");
        assert_eq!(progress.stage, "Downloading");
        assert!((progress.fraction - 0.42).abs() < f64::EPSILON);
        assert_eq!(progress.total_files, 10);
        assert!(parse_progress_line("plain stderr").is_none());
        assert!(parse_progress_line(r#"{"type":"other"}"#).is_none());
    }

    #[test]
    fn command_validation_rejects_global_flags_and_missing_commands() {
        assert!(validate_command(&[]).is_err());
        assert!(validate_command(&["--json".into()]).is_err());
        assert!(validate_command(&["account".into(), "--json".into()]).is_err());
        assert!(validate_command(&[
            "account".into(),
            "login".into(),
            "offline".into(),
            "--name".into(),
            String::new(),
        ])
        .is_ok());
    }
}
