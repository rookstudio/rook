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

use std::collections::{HashMap, VecDeque};
use std::net::SocketAddr;
use std::path::{Path, PathBuf};
use std::pin::Pin;
use std::process::Stdio;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use futures_util::Stream;
use prost::Message;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use tokio::io::{AsyncBufReadExt, AsyncReadExt, AsyncWriteExt, BufReader};
use tokio::process::Command;
use tokio::sync::{broadcast, mpsc, oneshot};
use tokio_stream::wrappers::BroadcastStream;
use tonic::transport::Server;
use tonic::{Request, Response, Status};

pub mod pb {
    tonic::include_proto!("relauncher.v1");
}

use pb::launcher_service_server::{LauncherService, LauncherServiceServer};
use pb::{
    Account, AnswerPromptRequest, AnswerPromptResponse, CancelOperationRequest,
    CancelOperationResponse, CommandField, CommandResult, Event, Game, GameCapabilities,
    GameInstallEvidence, GetOverviewRequest, HelloRequest, HelloResponse, Instance, JavaPolicy,
    LaunchSettings, ListOperationsRequest, Loader, LogLine, OperationFinished, OperationList,
    OperationSummary, Progress, PromptRequest, RunCommandRequest, ServerSettings,
    StartCommandRequest, StartOperationResponse, Step, WatchEventsRequest, WindowSettings,
};

const PROTOCOL_VERSION: i32 = 5;
const SCHEMA_VERSION: i32 = 1;
const EVENT_CAPACITY: usize = 512;
/// Bounded per-operation replay history. The newest events are kept; the oldest
/// are dropped once this many are retained.
const OPERATION_EVENT_CAPACITY: usize = 2048;
/// How many finished operations stay replayable. Running operations are never
/// pruned, and a finish mark keeps the terminal events available.
const COMPLETED_OPERATION_RETENTION: usize = 32;
const DEFAULT_COMMAND_TIMEOUT_SECONDS: u64 = 180;

fn command_timeout() -> Duration {
    std::env::var("RELAUNCHD_COMMAND_TIMEOUT_SECONDS")
        .ok()
        .and_then(|value| value.parse::<u64>().ok())
        .filter(|seconds| *seconds > 0)
        .map(Duration::from_secs)
        .unwrap_or(Duration::from_secs(DEFAULT_COMMAND_TIMEOUT_SECONDS))
}
const EVENT_START_DELAY: Duration = Duration::from_millis(150);

#[derive(Clone)]
struct RelaunchDaemon {
    state: Arc<Mutex<State>>,
    events: broadcast::Sender<Event>,
    core: Core,
    /// Durable terminal-operation journal; `None` means the daemon runs
    /// in-memory only (tests, or a state directory that could not be used).
    store: Option<OperationStore>,
}

struct State {
    operations: HashMap<String, Arc<Operation>>,
    /// Monotonic finish order used to prune the oldest completed operations.
    finished_counter: u64,
}

struct Operation {
    id: String,
    label: String,
    /// Wall-clock millisecond the operation was created; list order's primary key.
    started_at_ms: i64,
    /// Monotonic creation order; breaks `started_at_ms` ties so newest-started
    /// operations always sort first even within one millisecond.
    started_order: u64,
    sequence: AtomicU64,
    cancel: Mutex<Option<oneshot::Sender<()>>>,
    /// Answers from the gRPC surface to the child's stdin. Empty after the child exits.
    prompt_answers: Mutex<Option<mpsc::UnboundedSender<String>>>,
    /// The prompt currently awaiting an answer; guards against stale or spoofed answers.
    pending_prompt: Mutex<Option<String>>,
    /// Bounded replay history, appended before an event reaches the broadcast so
    /// a subscriber either sees it in the replay or in the live stream, never both.
    history: Mutex<VecDeque<Event>>,
    /// Non-zero once the operation finished; the value is the finish order.
    finished_at: AtomicU64,
    /// Set in the same path that emits the terminal `Finished` event, so the
    /// summary status and finish timestamp can never disagree with the stream.
    lifecycle: Mutex<Lifecycle>,
}

#[derive(Clone)]
struct Lifecycle {
    status: String,
    finished_at_ms: i64,
}

/// Assigns a monotonic start order to each operation so list order is stable.
static NEXT_START_ORDER: AtomicU64 = AtomicU64::new(0);

impl Operation {
    fn command(id: String, argv: &[String]) -> Arc<Self> {
        Arc::new(Self {
            id,
            label: format!("rl {}", argv.join(" ")),
            started_at_ms: now_ms(),
            started_order: NEXT_START_ORDER.fetch_add(1, Ordering::Relaxed) + 1,
            sequence: AtomicU64::new(0),
            cancel: Mutex::new(None),
            prompt_answers: Mutex::new(None),
            pending_prompt: Mutex::new(None),
            history: Mutex::new(VecDeque::new()),
            finished_at: AtomicU64::new(0),
            lifecycle: Mutex::new(Lifecycle {
                status: "running".into(),
                finished_at_ms: 0,
            }),
        })
    }

    /// Rebuild a terminal operation from a journal record. The finish order is
    /// assigned by the caller when the record is loaded into the state map.
    fn restored(record: &PersistedOperation) -> Arc<Self> {
        let last_sequence = record
            .last_sequence
            .max(record.events.last().map(|event| event.sequence).unwrap_or(0));
        Arc::new(Self {
            id: record.id.clone(),
            label: record.label.clone(),
            started_at_ms: record.started_at_ms,
            started_order: NEXT_START_ORDER.fetch_add(1, Ordering::Relaxed) + 1,
            sequence: AtomicU64::new(last_sequence.max(0) as u64),
            cancel: Mutex::new(None),
            prompt_answers: Mutex::new(None),
            pending_prompt: Mutex::new(None),
            history: Mutex::new(record.events.iter().cloned().collect()),
            finished_at: AtomicU64::new(0),
            lifecycle: Mutex::new(Lifecycle {
                status: record.status.clone(),
                finished_at_ms: record.finished_at_ms,
            }),
        })
    }

    fn next_sequence(&self) -> i64 {
        self.sequence.fetch_add(1, Ordering::Relaxed) as i64 + 1
    }

    /// The highest sequence emitted so far; 0 before the first event.
    fn last_sequence(&self) -> i64 {
        self.sequence.load(Ordering::Relaxed) as i64
    }

    fn is_finished(&self) -> bool {
        self.finished_at.load(Ordering::Acquire) != 0
    }

    fn summary(&self) -> OperationSummary {
        let lifecycle = self
            .lifecycle
            .lock()
            .map(|lifecycle| lifecycle.clone())
            .unwrap_or_else(|_| Lifecycle {
                status: "running".into(),
                finished_at_ms: 0,
            });
        OperationSummary {
            operation_id: self.id.clone(),
            label: self.label.clone(),
            status: lifecycle.status,
            started_at_ms: self.started_at_ms,
            finished_at_ms: lifecycle.finished_at_ms,
            last_sequence: self.last_sequence(),
        }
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

    async fn answer_prompt(
        &self,
        request: Request<AnswerPromptRequest>,
    ) -> Result<Response<AnswerPromptResponse>, Status> {
        let request = request.into_inner();
        let operation = {
            let state = self
                .state
                .lock()
                .map_err(|_| Status::internal("state poisoned"))?;
            state.operations.get(&request.operation_id).cloned()
        };
        let Some(operation) = operation else {
            return Err(Status::not_found(format!(
                "unknown operation '{}'",
                request.operation_id
            )));
        };
        if operation.is_finished() {
            return Ok(Response::new(AnswerPromptResponse { accepted: false }));
        }

        let current = operation
            .pending_prompt
            .lock()
            .map_err(|_| Status::internal("prompt state poisoned"))?
            .clone();
        if current.as_deref() != Some(request.prompt_id.as_str()) {
            return Ok(Response::new(AnswerPromptResponse { accepted: false }));
        }
        let sender = operation
            .prompt_answers
            .lock()
            .map_err(|_| Status::internal("prompt channel poisoned"))?
            .clone();
        let Some(sender) = sender else {
            return Ok(Response::new(AnswerPromptResponse { accepted: false }));
        };

        let frame = serde_json::json!({
            "type": "promptAnswer",
            "id": request.prompt_id,
            "confirmed": request.confirmed,
            "text": request.text,
            "hasSelection": request.has_selection,
            "selectedIndex": request.selected_index,
        })
        .to_string()
            + "\n";
        let accepted = sender.send(frame).is_ok();
        if accepted {
            if let Ok(mut pending) = operation.pending_prompt.lock() {
                *pending = None;
            }
        }
        Ok(Response::new(AnswerPromptResponse { accepted }))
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
                if operation.is_finished() {
                    return None;
                }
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

    async fn list_operations(
        &self,
        _request: Request<ListOperationsRequest>,
    ) -> Result<Response<OperationList>, Status> {
        // Snapshot under the state lock, then sort by (started_at_ms,
        // started_order) descending so the newest-started operation is first and
        // ties within one millisecond stay deterministic.
        let mut entries = {
            let state = self
                .state
                .lock()
                .map_err(|_| Status::internal("state poisoned"))?;
            state
                .operations
                .values()
                .map(|operation| {
                    (
                        operation.started_at_ms,
                        operation.started_order,
                        operation.summary(),
                    )
                })
                .collect::<Vec<_>>()
        };
        entries.sort_by(|left, right| {
            right
                .0
                .cmp(&left.0)
                .then_with(|| right.1.cmp(&left.1))
        });
        Ok(Response::new(OperationList {
            operations: entries
                .into_iter()
                .map(|(_, _, summary)| summary)
                .collect(),
        }))
    }

    type WatchEventsStream = Pin<Box<dyn Stream<Item = Result<Event, Status>> + Send + 'static>>;

    async fn watch_events(
        &self,
        request: Request<WatchEventsRequest>,
    ) -> Result<Response<Self::WatchEventsStream>, Status> {
        let request = request.into_inner();
        let operation_id = request.operation_id;
        let after_sequence = request.after_sequence;
        // Subscribe before reading history: an event emitted while replay is
        // assembled reaches the live stream rather than falling into the gap
        // between the history snapshot and the subscription.
        let receiver = self.events.subscribe();
        let filter_id = if operation_id.is_empty() {
            None
        } else {
            Some(operation_id.clone())
        };
        let replay: Vec<Event> = match filter_id.as_ref() {
            // The unfiltered stream keeps the original all-operations behavior:
            // live only, one shared `after_sequence` across operation ids.
            None => Vec::new(),
            Some(id) => {
                let operation = {
                    let state = self
                        .state
                        .lock()
                        .map_err(|_| Status::internal("state poisoned"))?;
                    state.operations.get(id).cloned()
                };
                let operation = operation.ok_or_else(|| {
                    Status::not_found(format!("unknown operation '{id}'"))
                })?;
                let history = operation
                    .history
                    .lock()
                    .map_err(|_| Status::internal("event history poisoned"))?;
                history
                    .iter()
                    .filter(|event| event.sequence > after_sequence)
                    .cloned()
                    .collect()
            }
        };
        // Live events at or below the last replayed sequence were already handed
        // to the caller through replay, so the terminal event never duplicates.
        let mut last_replayed = after_sequence;
        if let Some(event) = replay.last() {
            last_replayed = last_replayed.max(event.sequence);
        }
        let live = tokio_stream::StreamExt::filter_map(
            BroadcastStream::new(receiver),
            move |message| match message {
                Ok(event) => {
                    if let Some(id) = filter_id.as_ref() {
                        if &event.operation_id == id && event.sequence > last_replayed {
                            last_replayed = event.sequence;
                            Some(Ok(event))
                        } else {
                            None
                        }
                    } else if event.sequence > after_sequence {
                        Some(Ok(event))
                    } else {
                        None
                    }
                }
                Err(tokio_stream::wrappers::errors::BroadcastStreamRecvError::Lagged(_)) => None,
            },
        );
        let stream = tokio_stream::StreamExt::chain(
            futures_util::stream::iter(replay.into_iter().map(Ok::<Event, Status>)),
            live,
        );
        Ok(Response::new(Box::pin(stream)))
    }
}

impl RelaunchDaemon {
    #[cfg(test)]
    fn new(core: Core) -> Self {
        Self::with_store(core, None)
    }

    fn with_store(core: Core, store: Option<OperationStore>) -> Self {
        let (events, _) = broadcast::channel(EVENT_CAPACITY);
        let daemon = Self {
            state: Arc::new(Mutex::new(State {
                operations: HashMap::new(),
                finished_counter: 0,
            })),
            events,
            core,
            store,
        };
        daemon.restore_journal();
        daemon
    }

    fn register_operation(&self, operation: &Arc<Operation>) {
        if let Ok(mut state) = self.state.lock() {
            state
                .operations
                .insert(operation.id.clone(), Arc::clone(operation));
        }
    }

    /// Load every journal record into the same operation map the live daemon
    /// uses. Running records left by a crash are corrected to `interrupted` and
    /// written back before they become visible, so no surface is told an
    /// abandoned operation is still running.
    fn restore_journal(&self) {
        let Some(store) = self.store.as_ref() else {
            return;
        };
        let records = match store.load() {
            Ok(records) => records,
            Err(error) => {
                eprintln!(
                    "relaunchd: cannot read the operation journal at '{}': {error}",
                    store.dir.display()
                );
                return;
            }
        };
        // Finish order must follow finish time so in-memory pruning and disk
        // pruning evict the same operations.
        let mut records = records;
        records.sort_by(|left, right| {
            left.finished_at_ms
                .cmp(&right.finished_at_ms)
                .then_with(|| left.id.cmp(&right.id))
        });
        for mut record in records {
            if record.status == "running" || record.finished_at_ms <= 0 {
                let corrected = interrupt_record(&record);
                if let Err(error) = store.save(&corrected) {
                    eprintln!(
                        "relaunchd: cannot record the interrupted operation '{}': {error}",
                        corrected.id
                    );
                }
                record = corrected;
            }
            let operation = Operation::restored(&record);
            self.register_operation(&operation);
            if let Ok(mut state) = self.state.lock() {
                state.finished_counter += 1;
                operation
                    .finished_at
                    .store(state.finished_counter, Ordering::Release);
            }
        }
        self.prune_operations();
        if let Err(error) = store.prune(COMPLETED_OPERATION_RETENTION) {
            eprintln!(
                "relaunchd: cannot prune the operation journal at '{}': {error}",
                store.dir.display()
            );
        }
    }

    /// Remove the oldest finished operations above the retention bound. Returns
    /// the ids removed so the journal can drop the same records.
    fn prune_operations(&self) -> Vec<String> {
        let mut removed = Vec::new();
        if let Ok(mut state) = self.state.lock() {
            let mut completed: Vec<(u64, String)> = state
                .operations
                .iter()
                .filter_map(|(id, operation)| {
                    let finished = operation.finished_at.load(Ordering::Acquire);
                    (finished != 0).then(|| (finished, id.clone()))
                })
                .collect();
            if completed.len() > COMPLETED_OPERATION_RETENTION {
                completed.sort_unstable();
                let excess = completed.len() - COMPLETED_OPERATION_RETENTION;
                for (_, id) in completed.into_iter().take(excess) {
                    state.operations.remove(&id);
                    removed.push(id);
                }
            }
        }
        removed
    }

    /// Mark the operation finished instead of removing it, so its terminal events
    /// stay replayable, then prune only the oldest finished operations. Running
    /// operations never fall under the retention bound.
    fn finish_operation(&self, operation_id: &str) {
        let snapshot = if let Ok(mut state) = self.state.lock() {
            state.finished_counter += 1;
            let finished_at = state.finished_counter;
            state.operations.get(operation_id).cloned().map(|operation| {
                operation.finished_at.store(finished_at, Ordering::Release);
                if let Ok(mut sender) = operation.cancel.lock() {
                    sender.take();
                }
                if let Ok(mut sender) = operation.prompt_answers.lock() {
                    *sender = None;
                }
                if let Ok(mut pending) = operation.pending_prompt.lock() {
                    *pending = None;
                }
                operation
            })
        } else {
            None
        };
        let Some(operation) = snapshot else {
            return;
        };
        if let Some(store) = self.store.as_ref() {
            let record = persist_snapshot(&operation);
            if let Err(error) = store.save(&record) {
                eprintln!(
                    "relaunchd: cannot persist the operation '{}': {error}",
                    operation.id
                );
            }
        }
        let removed = self.prune_operations();
        if let Some(store) = self.store.as_ref() {
            for id in &removed {
                if let Err(error) = store.remove(id) {
                    eprintln!("relaunchd: cannot remove the operation '{id}' from the journal: {error}");
                }
            }
            if let Err(error) = store.prune(COMPLETED_OPERATION_RETENTION) {
                eprintln!(
                    "relaunchd: cannot prune the operation journal at '{}': {error}",
                    store.dir.display()
                );
            }
        }
    }

    fn emit(&self, operation: &Operation, event: Event) {
        // Append to the bounded history before broadcasting; the reverse order
        // could publish an event a subscriber's replay snapshot never saw. The
        // operation is already held by every caller, so event emission never
        // touches the global operation map or its mutex.
        if let Ok(mut history) = operation.history.lock() {
            if history.len() >= OPERATION_EVENT_CAPACITY {
                history.pop_front();
            }
            history.push_back(event.clone());
        }
        let _ = self.events.send(event);
    }

    async fn start_cli_command(&self, argv: Vec<String>) -> Result<String, Status> {
        let mut command = Command::new(&self.core.rl);
        command
            .arg("--json")
            .arg("--no-color")
            .args(&argv)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .kill_on_drop(true)
            .env("NO_COLOR", "1")
            .env("RL_PROGRESS_STREAM", "1")
            .env("RL_PROMPT_STREAM", "1");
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
        let (prompt_sender, prompt_receiver) = mpsc::unbounded_channel();
        if let Ok(mut sender) = operation.prompt_answers.lock() {
            *sender = Some(prompt_sender);
        }
        self.register_operation(&operation);
        if let Some(store) = self.store.as_ref() {
            if let Err(error) = store.save(&persist_snapshot(&operation)) {
                eprintln!(
                    "relaunchd: cannot persist the started operation '{}': {error}",
                    operation.id
                );
            }
        }
        let daemon = self.clone();
        tokio::spawn(async move {
            daemon
                .stream_child(operation, child, cancel_receiver, prompt_receiver)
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
        if let Some(prompt) = parse_prompt_line(&line) {
            self.emit_prompt(operation, prompt);
            return;
        }
        if let Some(progress) = parse_progress_line(&line) {
            self.emit(operation, Event {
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
        mut prompt_answers: mpsc::UnboundedReceiver<String>,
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
        let mut stdin = child.stdin.take();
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
                answer = prompt_answers.recv(), if stdin.is_some() => {
                    match answer {
                        Some(answer) => {
                            if let Some(pipe) = stdin.as_mut() {
                                let delivered = match pipe.write_all(answer.as_bytes()).await {
                                    Ok(()) => pipe.flush().await,
                                    Err(error) => Err(error),
                                };
                                if let Err(error) = delivered {
                                    self.emit_log(
                                        &operation,
                                        "error",
                                        format!("The prompt answer could not be delivered: {error}"),
                                    );
                                    stdin = None;
                                }
                            }
                        }
                        None => stdin = None,
                    }
                }
                waited = child.wait() => break Some(waited),
            }
        };

        if cancelled || status.is_none() {
            drop(stdin);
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
        drop(stdin);
        let stdout = stdout_task.await.unwrap_or_default();
        let stderr_text = stderr_lines.join("\n");
        let result = command_result_from_output(&stdout, &stderr_text, exit.code());
        let succeeded = result.succeeded;
        self.emit(&operation, Event {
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

    fn emit_prompt(&self, operation: &Operation, prompt: PromptRequest) {
        if prompt.requires_answer {
            if let Ok(mut pending) = operation.pending_prompt.lock() {
                *pending = Some(prompt.prompt_id.clone());
            }
        }
        self.emit(operation, Event {
            operation_id: operation.id.clone(),
            sequence: operation.next_sequence(),
            occurred_at_ms: now_ms(),
            kind: Some(pb::event::Kind::Prompt(prompt)),
        });
    }

    fn emit_log(&self, operation: &Operation, level: &str, message: String) {
        self.emit(operation, Event {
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
        // The summary status and finish timestamp are written here, in the same
        // path that emits the terminal event, so listing an operation can never
        // report a state the stream did not produce.
        if let Ok(mut lifecycle) = operation.lifecycle.lock() {
            lifecycle.status = status.to_string();
            lifecycle.finished_at_ms = now_ms();
        }
        self.emit(operation, Event {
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

/// The durable journal for terminal operations. One metadata file plus one
/// event file per operation, both written through a temporary file and renamed
/// into place so a crash cannot leave a half-written record visible.
#[derive(Clone)]
struct OperationStore {
    dir: PathBuf,
}

/// A terminal operation as it is durably recorded. Events are kept in a separate
/// length-prefixed file of prost messages; `events` is skipped by serde, so the
/// JSON metadata file stays a small, human-readable summary.
#[derive(Clone, Debug, Serialize, Deserialize)]
struct PersistedOperation {
    id: String,
    label: String,
    status: String,
    started_at_ms: i64,
    finished_at_ms: i64,
    last_sequence: i64,
    #[serde(skip)]
    events: Vec<Event>,
}

impl OperationStore {
    /// Resolve the production state directory and open the journal. Any failure
    /// is reported and yields `None`: the daemon must still serve.
    fn from_environment() -> Option<Self> {
        let dir = state_dir_from_environment();
        match Self::open(dir.clone()) {
            Ok(store) => Some(store),
            Err(error) => {
                eprintln!(
                    "relaunchd: cannot use the state directory '{}': {error}; continuing without a durable journal",
                    dir.display()
                );
                None
            }
        }
    }

    fn open(dir: PathBuf) -> std::io::Result<Self> {
        std::fs::create_dir_all(&dir)?;
        Ok(Self { dir })
    }

    fn save(&self, record: &PersistedOperation) -> std::io::Result<()> {
        let key = storage_key(&record.id);
        // Events first: the metadata file is the commit marker, so a record
        // without readable events is never exposed as complete.
        write_atomic(
            &self.dir.join(format!("{key}.events")),
            &encode_events(&record.events),
        )?;
        let meta = serde_json::to_vec(record)
            .map_err(|error| std::io::Error::new(std::io::ErrorKind::InvalidData, error))?;
        write_atomic(&self.dir.join(format!("{key}.json")), &meta)
    }

    /// Read every complete record. A corrupt metadata or event file is skipped
    /// with a diagnostic instead of blocking the remaining records.
    fn load(&self) -> std::io::Result<Vec<PersistedOperation>> {
        let mut records = Vec::new();
        for entry in std::fs::read_dir(&self.dir)? {
            let path = match entry {
                Ok(entry) => entry.path(),
                Err(error) => {
                    eprintln!("relaunchd: cannot read a journal entry: {error}");
                    continue;
                }
            };
            if path.extension().and_then(|extension| extension.to_str()) != Some("json") {
                continue;
            }
            let meta = match std::fs::read(&path) {
                Ok(bytes) => bytes,
                Err(error) => {
                    eprintln!(
                        "relaunchd: cannot read the journal record '{}': {error}",
                        path.display()
                    );
                    continue;
                }
            };
            let mut record: PersistedOperation = match serde_json::from_slice(&meta) {
                Ok(record) => record,
                Err(error) => {
                    eprintln!(
                        "relaunchd: skipping the corrupt journal record '{}': {error}",
                        path.display()
                    );
                    continue;
                }
            };
            match std::fs::read(path.with_extension("events")) {
                Ok(bytes) => match decode_events(&bytes) {
                    Ok(events) => record.events = events,
                    Err(error) => {
                        eprintln!(
                            "relaunchd: skipping the journal record '{}' with unreadable events: {error}",
                            path.display()
                        );
                        continue;
                    }
                },
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
                    record.events = Vec::new();
                }
                Err(error) => {
                    eprintln!(
                        "relaunchd: cannot read the events of '{}': {error}",
                        path.display()
                    );
                    continue;
                }
            }
            records.push(record);
        }
        Ok(records)
    }

    fn remove(&self, id: &str) -> std::io::Result<()> {
        let key = storage_key(id);
        for extension in ["json", "events"] {
            match std::fs::remove_file(self.dir.join(format!("{key}.{extension}"))) {
                Ok(()) => {}
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
                Err(error) => return Err(error),
            }
        }
        Ok(())
    }

    /// Keep at most `max` terminal records, dropping the oldest by finish time.
    fn prune(&self, max: usize) -> std::io::Result<()> {
        // A running record is a crash witness, not retained history; keep it until
        // startup turns it into an interrupted terminal record.
        let mut records = self
            .load()?
            .into_iter()
            .filter(|record| record.status != "running" && record.finished_at_ms > 0)
            .collect::<Vec<_>>();
        if records.len() <= max {
            return Ok(());
        }
        records.sort_by(|left, right| {
            left.finished_at_ms
                .cmp(&right.finished_at_ms)
                .then_with(|| left.id.cmp(&right.id))
        });
        let excess = records.len() - max;
        for record in records.into_iter().take(excess) {
            self.remove(&record.id)?;
        }
        Ok(())
    }
}

fn state_dir_from_environment() -> PathBuf {
    if let Ok(value) = std::env::var("RELAUNCHD_STATE_DIR") {
        if !value.trim().is_empty() {
            return PathBuf::from(value);
        }
    }
    if let Ok(value) = std::env::var("XDG_STATE_HOME") {
        if !value.trim().is_empty() {
            return PathBuf::from(value).join("relauncher/daemon");
        }
    }
    let home = std::env::var("HOME").unwrap_or_else(|_| ".".into());
    PathBuf::from(home).join(".local/state/relauncher/daemon")
}

fn persist_snapshot(operation: &Operation) -> PersistedOperation {
    let summary = operation.summary();
    let events = operation
        .history
        .lock()
        .map(|history| history.iter().cloned().collect())
        .unwrap_or_default();
    PersistedOperation {
        id: summary.operation_id,
        label: summary.label,
        status: summary.status,
        started_at_ms: summary.started_at_ms,
        finished_at_ms: summary.finished_at_ms,
        last_sequence: summary.last_sequence,
        events,
    }
}

/// Turn a persisted running record into a truthful terminal one: append an
/// explanatory log line and a `Finished` event with status `interrupted`, so the
/// replayed stream ends the same way a live operation would.
fn interrupt_record(record: &PersistedOperation) -> PersistedOperation {
    const MESSAGE: &str =
        "The daemon restarted while this operation was running; its outcome is unknown.";
    let mut events = record.events.clone();
    let occurred_at_ms = now_ms();
    let sequence = record
        .last_sequence
        .max(events.last().map(|event| event.sequence).unwrap_or(0))
        + 1;
    push_bounded_event(
        &mut events,
        Event {
            operation_id: record.id.clone(),
            sequence,
            occurred_at_ms,
            kind: Some(pb::event::Kind::Log(LogLine {
                level: "warn".into(),
                message: MESSAGE.into(),
            })),
        },
    );
    let finished_sequence = sequence + 1;
    push_bounded_event(
        &mut events,
        Event {
            operation_id: record.id.clone(),
            sequence: finished_sequence,
            occurred_at_ms,
            kind: Some(pb::event::Kind::Finished(OperationFinished {
                status: "interrupted".into(),
                error: MESSAGE.into(),
                exit_code: 1,
            })),
        },
    );
    PersistedOperation {
        id: record.id.clone(),
        label: record.label.clone(),
        status: "interrupted".into(),
        started_at_ms: record.started_at_ms,
        finished_at_ms: occurred_at_ms.max(record.started_at_ms),
        last_sequence: finished_sequence,
        events,
    }
}

fn push_bounded_event(events: &mut Vec<Event>, event: Event) {
    if events.len() >= OPERATION_EVENT_CAPACITY {
        events.remove(0);
    }
    events.push(event);
}

fn encode_events(events: &[Event]) -> Vec<u8> {
    let mut bytes = Vec::new();
    for event in events {
        let encoded = event.encode_to_vec();
        bytes.extend_from_slice(&(encoded.len() as u32).to_le_bytes());
        bytes.extend_from_slice(&encoded);
    }
    bytes
}

fn decode_events(mut bytes: &[u8]) -> Result<Vec<Event>, String> {
    let mut events = Vec::new();
    while !bytes.is_empty() {
        if bytes.len() < 4 {
            return Err("a truncated event length".into());
        }
        let length = u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]) as usize;
        bytes = &bytes[4..];
        if bytes.len() < length {
            return Err("a truncated event payload".into());
        }
        events.push(Event::decode(&bytes[..length]).map_err(|error| error.to_string())?);
        bytes = &bytes[length..];
    }
    Ok(events)
}

fn write_atomic(path: &Path, bytes: &[u8]) -> std::io::Result<()> {
    let temporary = match path.file_name().and_then(|name| name.to_str()) {
        Some(name) => path.with_file_name(format!("{name}.tmp")),
        None => path.with_extension("tmp"),
    };
    std::fs::write(&temporary, bytes)?;
    match std::fs::rename(&temporary, path) {
        Ok(()) => Ok(()),
        Err(error) => {
            let _ = std::fs::remove_file(&temporary);
            Err(error)
        }
    }
}

/// A filesystem-safe, collision-resistant key for an operation id. The readable
/// prefix keeps the journal inspectable; the digest keeps distinct ids apart.
fn storage_key(id: &str) -> String {
    use std::hash::{Hash, Hasher};
    let mut hasher = std::collections::hash_map::DefaultHasher::new();
    id.hash(&mut hasher);
    let digest = hasher.finish();
    let base = sanitize_id(id);
    if base.is_empty() {
        format!("{digest:016x}")
    } else {
        format!("{base}-{digest:016x}")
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
        let output = tokio::time::timeout(command_timeout(), command.output())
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
        let output = tokio::time::timeout(command_timeout(), command.output())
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

fn parse_prompt_line(line: &str) -> Option<PromptRequest> {
    if !line.starts_with('{') {
        return None;
    }
    let frame: PromptLine = serde_json::from_str(line).ok()?;
    if frame.frame_type != "prompt"
        || frame.prompt_id.is_empty()
        || !matches!(frame.kind.as_str(), "confirm" | "ask" | "select" | "show")
    {
        return None;
    }
    let requires_answer = frame.requires_answer.unwrap_or(frame.kind != "show");
    Some(PromptRequest {
        prompt_id: frame.prompt_id,
        kind: frame.kind,
        label: if frame.label.is_empty() { frame.title } else { frame.label },
        default_text: frame.default_text.unwrap_or_default(),
        default_confirmed: frame.default_confirmed.unwrap_or(false),
        options: frame.options,
        default_index: frame.default_index,
        lines: frame.lines,
        requires_answer,
    })
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct PromptLine {
    #[serde(rename = "type", default)]
    frame_type: String,
    #[serde(rename = "id", default)]
    prompt_id: String,
    #[serde(default)]
    kind: String,
    #[serde(default)]
    label: String,
    #[serde(default)]
    title: String,
    #[serde(default)]
    default_text: Option<String>,
    #[serde(default)]
    default_confirmed: Option<bool>,
    #[serde(default)]
    options: Vec<String>,
    #[serde(default)]
    default_index: i32,
    #[serde(default)]
    lines: Vec<String>,
    #[serde(default)]
    requires_answer: Option<bool>,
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
    let data = value.get("data").unwrap_or(&Value::Null);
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
        command_error(data, stderr)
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
    capabilities: Option<GameCapabilitiesPayload>,
    #[serde(default)]
    install_state: String,
    #[serde(default)]
    install_detail: Option<String>,
    #[serde(default)]
    install_evidence: Option<GameInstallEvidencePayload>,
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
            capabilities: Some(
                self.capabilities
                    .map(GameCapabilitiesPayload::into_proto)
                    .unwrap_or_default(),
            ),
            install_state: self.install_state,
            install_detail: self.install_detail.unwrap_or_default(),
            install_evidence: self.install_evidence.map(GameInstallEvidencePayload::into_proto),
        }
    }
}

/// Local evidence for an install state. It never proves store ownership.
#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct GameInstallEvidencePayload {
    #[serde(default)]
    source: String,
    #[serde(default)]
    build_id: Option<String>,
    #[serde(default)]
    updated_at: Option<String>,
}

impl GameInstallEvidencePayload {
    fn into_proto(self) -> GameInstallEvidence {
        GameInstallEvidence {
            source: self.source,
            build_id: self.build_id.unwrap_or_default(),
            updated_at: self.updated_at.unwrap_or_default(),
        }
    }
}

/// What the module actually fills. Absent fields stay false (or empty for the
/// external store) so a surface never infers capability from an empty list.
#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct GameCapabilitiesPayload {
    #[serde(default)]
    contributes_instances: bool,
    #[serde(default)]
    uses_accounts: bool,
    #[serde(default)]
    has_mods: bool,
    #[serde(default)]
    manages_install: bool,
    #[serde(default)]
    manages_launch: bool,
    #[serde(default)]
    external_store: Option<String>,
}

impl GameCapabilitiesPayload {
    fn into_proto(self) -> GameCapabilities {
        GameCapabilities {
            contributes_instances: self.contributes_instances,
            uses_accounts: self.uses_accounts,
            has_mods: self.has_mods,
            manages_install: self.manages_install,
            manages_launch: self.manages_launch,
            external_store: self.external_store.unwrap_or_default(),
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
    let args: Vec<String> = std::env::args().skip(1).collect();
    if args.iter().any(|arg| arg == "--version") {
        println!("relaunchd {}", env!("CARGO_PKG_VERSION"));
        return Ok(());
    }
    if args.iter().any(|arg| arg == "--help" || arg == "-h") {
        println!("relaunchd {}", env!("CARGO_PKG_VERSION"));
        println!("Usage: relaunchd [--listen HOST:PORT]");
        println!("Environment: RELAUNCHD_LISTEN, RELAUNCHD_STATE_DIR, RELAUNCH_RL");
        return Ok(());
    }

    let listen = args
        .iter()
        .map(String::as_str)
        .collect::<Vec<_>>()
        .windows(2)
        .find_map(|pair| (pair[0] == "--listen").then(|| pair[1].to_string()))
        .or_else(|| std::env::var("RELAUNCHD_LISTEN").ok())
        .unwrap_or_else(|| "127.0.0.1:47654".into());
    let address: SocketAddr = listen.parse()?;
    let core = Core::from_environment();
    let store = OperationStore::from_environment();
    match store.as_ref() {
        Some(store) => println!("journal: {}", store.dir.display()),
        None => println!("journal: disabled"),
    }
    println!("relaunchd listening on http://{address}");
    println!("protocol v{PROTOCOL_VERSION}, schema v{SCHEMA_VERSION}");
    println!("core: {}", core.rl.display());
    Server::builder()
        .add_service(LauncherServiceServer::new(RelaunchDaemon::with_store(
            core, store,
        )))
        .serve(address)
        .await?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use futures_util::StreamExt;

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

    /// Drain a `WatchEvents` stream until the terminal `Finished` event. Bounded
    /// so a regression that hangs the stream fails instead of blocking the suite.
    async fn collect_until_finished<S>(stream: &mut S) -> Vec<Event>
    where
        S: Stream<Item = Result<Event, Status>> + Unpin,
    {
        let deadline = tokio::time::Instant::now() + Duration::from_secs(30);
        let mut seen = Vec::new();
        loop {
            let item = tokio::time::timeout_at(deadline, stream.next())
                .await
                .expect("no event before deadline");
            match item {
                Some(Ok(event)) => {
                    let finished = matches!(event.kind, Some(pb::event::Kind::Finished(_)));
                    seen.push(event);
                    if finished {
                        return seen;
                    }
                }
                Some(Err(status)) => panic!("event stream failed: {status}"),
                None => panic!("event stream ended before a finished event"),
            }
        }
    }

    async fn wait_for_progress_stage(
        events: &mut broadcast::Receiver<Event>,
        stage: &str,
    ) -> Event {
        let deadline = tokio::time::Instant::now() + Duration::from_secs(30);
        loop {
            let event = tokio::time::timeout_at(deadline, events.recv())
                .await
                .expect("no event before deadline")
                .expect("event stream closed");
            if let Some(pb::event::Kind::Progress(progress)) = &event.kind {
                if progress.stage == stage {
                    return event;
                }
            }
            assert!(
                !matches!(event.kind, Some(pb::event::Kind::Finished(_))),
                "operation finished before stage '{stage}'"
            );
        }
    }

    fn assert_strictly_increasing(events: &[Event]) {
        for pair in events.windows(2) {
            assert!(
                pair[0].sequence < pair[1].sequence,
                "sequences not strictly increasing: {} then {}",
                pair[0].sequence,
                pair[1].sequence
            );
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
    async fn streamed_prompt_round_trips_through_the_answer_channel() {
        let _guard = TEST_LOCK.lock().unwrap();
        let (core, script) = fake_core(
            "#!/bin/sh\n\
             printf '%s\\n' '{\"type\":\"prompt\",\"id\":\"p1\",\"kind\":\"ask\",\"label\":\"Name\",\"requiresAnswer\":true}' >&2\n\
             IFS= read -r answer\n\
             printf 'ANSWER:%s\\n' \"$answer\" >&2\n\
             printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n",
        );
        let daemon = RelaunchDaemon::new(core);
        let mut events = daemon.events.subscribe();
        let id = daemon
            .start_cli_command(vec!["prompt".into()])
            .await
            .expect("command should start");

        let deadline = tokio::time::Instant::now() + Duration::from_secs(10);
        let prompt = loop {
            let event = tokio::time::timeout_at(deadline, events.recv())
                .await
                .expect("prompt should arrive")
                .expect("event stream closed");
            if let Some(pb::event::Kind::Prompt(prompt)) = event.kind {
                break prompt;
            }
        };
        assert_eq!(prompt.kind, "ask");
        assert_eq!(prompt.label, "Name");

        let stale = daemon
            .answer_prompt(Request::new(AnswerPromptRequest {
                operation_id: id.clone(),
                prompt_id: "other".into(),
                confirmed: false,
                text: "wrong".into(),
                selected_index: 0,
                has_selection: false,
            }))
            .await
            .expect("stale answer should be answered with a refusal")
            .into_inner();
        assert!(!stale.accepted);

        let accepted = daemon
            .answer_prompt(Request::new(AnswerPromptRequest {
                operation_id: id.clone(),
                prompt_id: prompt.prompt_id,
                confirmed: false,
                text: "Steve".into(),
                selected_index: 0,
                has_selection: false,
            }))
            .await
            .expect("answer should be accepted")
            .into_inner();
        assert!(accepted.accepted);

        let (seen, finished) = wait_for_finish(&mut events).await;
        let _ = std::fs::remove_file(script);
        assert_eq!(finished.operation_id, id);
        assert!(seen.iter().any(|event| matches!(
            &event.kind,
            Some(pb::event::Kind::Log(line)) if line.message.starts_with("ANSWER:")
                && line.message.contains("promptAnswer")
                && line.message.contains("Steve")
        )));
    }

    #[test]
    fn prompt_frames_are_separate_from_log_lines() {
        let prompt = parse_prompt_line(
            r#"{"type":"prompt","id":"p1","kind":"select","label":"Loader","options":["vanilla","fabric"],"defaultIndex":1,"requiresAnswer":true}"#,
        )
        .expect("prompt frame should parse");
        assert_eq!(prompt.prompt_id, "p1");
        assert_eq!(prompt.kind, "select");
        assert_eq!(prompt.options, ["vanilla", "fabric"]);
        assert!(prompt.requires_answer);
        assert!(parse_prompt_line("plain stderr").is_none());
        assert!(parse_prompt_line(r#"{"type":"progress"}"#).is_none());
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
    fn overview_maps_capabilities_and_accepts_null_install_detail() {
        let value: Value = serde_json::from_str(
            r#"{
                "accounts": [],
                "selectedAccountId": null,
                "games": [{
                    "id": "eco:terraria",
                    "displayName": "Terraria",
                    "ready": true,
                    "summary": "ready",
                    "next": "rl terraria play",
                    "steps": [],
                    "selectedAccountId": null,
                    "selectedInstanceId": null,
                    "instances": [],
                    "capabilities": {
                        "contributesInstances": false,
                        "usesAccounts": false,
                        "hasMods": true,
                        "managesInstall": false,
                        "managesLaunch": false,
                        "externalStore": "steam"
                    },
                    "installState": "installed",
                    "installDetail": null,
                    "installEvidence": {
                        "source": "steam-appmanifest",
                        "buildId": "26902183",
                        "updatedAt": "2026-11-20T12:00:00+00:00"
                    }
                }]
            }"#,
        )
        .expect("overview JSON should parse");

        let overview: OverviewPayload = serde_json::from_value(value)
            .expect("null installDetail is a valid overview");
        let game = overview.into_proto().games.remove(0);
        let capabilities = game.capabilities.expect("capabilities should map");
        assert!(!capabilities.contributes_instances);
        assert!(!capabilities.uses_accounts);
        assert!(capabilities.has_mods);
        assert!(!capabilities.manages_install);
        assert!(!capabilities.manages_launch);
        assert_eq!(capabilities.external_store, "steam");
        assert_eq!(game.install_state, "installed");
        assert_eq!(game.install_detail, "");
        let evidence = game.install_evidence.expect("install evidence should map");
        assert_eq!(evidence.source, "steam-appmanifest");
        assert_eq!(evidence.build_id, "26902183");
        assert_eq!(evidence.updated_at, "2026-11-20T12:00:00+00:00");
    }

    #[tokio::test]
    async fn watch_events_replays_a_finished_operation() {
        let _guard = TEST_LOCK.lock().unwrap();
        let (core, script) = fake_core(
            "#!/bin/sh\n\
             printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n",
        );
        let daemon = RelaunchDaemon::new(core);
        let mut events = daemon.events.subscribe();
        let id = daemon
            .start_cli_command(vec!["fake".into()])
            .await
            .expect("command should start");
        let (_, finished) = wait_for_finish(&mut events).await;
        let terminal_sequence = finished.sequence;
        assert_eq!(finished.operation_id, id);

        let accepted = daemon
            .cancel_operation(Request::new(CancelOperationRequest {
                operation_id: id.clone(),
            }))
            .await
            .expect("cancel call should answer")
            .into_inner()
            .accepted;
        assert!(!accepted, "cancel on a finished operation must be refused");

        let mut stream = daemon
            .watch_events(Request::new(WatchEventsRequest {
                operation_id: id.clone(),
                after_sequence: 0,
            }))
            .await
            .expect("finished operation should replay")
            .into_inner();
        let replayed = collect_until_finished(&mut stream).await;
        let _ = std::fs::remove_file(script);

        assert!(
            replayed
                .iter()
                .any(|event| matches!(event.kind, Some(pb::event::Kind::Command(_)))),
            "the Command event should be replayable"
        );
        let last = replayed.last().expect("replay should not be empty");
        assert!(
            matches!(last.kind, Some(pb::event::Kind::Finished(_))),
            "the replay should end with Finished"
        );
        assert_eq!(last.sequence, terminal_sequence);
        assert!(replayed.iter().all(|event| event.operation_id == id));
        assert_strictly_increasing(&replayed);
    }

    #[tokio::test]
    async fn watch_events_after_a_terminal_sequence_does_not_duplicate_it() {
        let _guard = TEST_LOCK.lock().unwrap();
        let (core, script) = fake_core("#!/bin/sh\nsleep 30\n");
        let daemon = RelaunchDaemon::new(core);
        let mut events = daemon.events.subscribe();
        let id = daemon
            .start_cli_command(vec!["slow".into()])
            .await
            .expect("command should start");
        tokio::time::sleep(Duration::from_millis(400)).await;
        let _ = daemon
            .cancel_operation(Request::new(CancelOperationRequest {
                operation_id: id.clone(),
            }))
            .await
            .expect("cancel call should answer");
        let (_, finished) = wait_for_finish(&mut events).await;
        let terminal_sequence = finished.sequence;
        let _ = std::fs::remove_file(script);

        let mut stream = daemon
            .watch_events(Request::new(WatchEventsRequest {
                operation_id: id.clone(),
                after_sequence: terminal_sequence,
            }))
            .await
            .expect("a retained operation should be known")
            .into_inner();
        let quiet = tokio::time::timeout(Duration::from_millis(300), stream.next()).await;
        assert!(
            quiet.is_err(),
            "a subscriber at the terminal sequence must not receive the terminal event again"
        );
    }

    #[tokio::test]
    async fn second_subscriber_after_the_last_event_gets_no_duplicate_before_live() {
        let _guard = TEST_LOCK.lock().unwrap();
        let (core, script) = fake_core(
            "#!/bin/sh\n\
             sleep 1\n\
             echo '{\"type\":\"progress\",\"status\":\"Running\",\"stage\":\"One\",\"fraction\":0.1}' >&2\n\
             sleep 1\n\
             echo '{\"type\":\"progress\",\"status\":\"Running\",\"stage\":\"Two\",\"fraction\":0.2}' >&2\n\
             printf '%s' '{\"status\":\"Success\",\"exitCode\":0,\"data\":{\"succeeded\":true}}'\n",
        );
        let daemon = RelaunchDaemon::new(core);
        let mut events = daemon.events.subscribe();
        let id = daemon
            .start_cli_command(vec!["staged".into()])
            .await
            .expect("command should start");
        let first = wait_for_progress_stage(&mut events, "One").await;
        assert_eq!(first.operation_id, id);

        let mut stream = daemon
            .watch_events(Request::new(WatchEventsRequest {
                operation_id: id.clone(),
                after_sequence: first.sequence,
            }))
            .await
            .expect("running operation should be known")
            .into_inner();
        let replayed = collect_until_finished(&mut stream).await;
        let _ = std::fs::remove_file(script);

        assert!(
            replayed.iter().all(|event| event.sequence > first.sequence),
            "no event at or before after_sequence may be delivered again"
        );
        assert_strictly_increasing(&replayed);
        assert!(replayed
            .iter()
            .any(|event| matches!(&event.kind, Some(pb::event::Kind::Progress(progress)) if progress.stage == "Two")));
    }

    #[tokio::test]
    async fn unknown_operation_id_returns_not_found() {
        let daemon = RelaunchDaemon::new(Core {
            rl: PathBuf::from("/bin/true"),
        });
        let error = daemon
            .watch_events(Request::new(WatchEventsRequest {
                operation_id: "does-not-exist".into(),
                after_sequence: 0,
            }))
            .await
            .err()
            .expect("an unknown operation id must not hang");
        assert_eq!(error.code(), tonic::Code::NotFound);

        // An empty id keeps the all-operations stream and never fails.
        assert!(daemon
            .watch_events(Request::new(WatchEventsRequest {
                operation_id: String::new(),
                after_sequence: 0,
            }))
            .await
            .is_ok());
    }

    #[test]
    fn completed_operations_are_pruned_but_running_ones_are_kept() {
        let daemon = RelaunchDaemon::new(Core {
            rl: PathBuf::from("/bin/true"),
        });
        let argv = vec!["x".to_string()];
        let mut ids = Vec::new();
        for index in 0..(COMPLETED_OPERATION_RETENTION + 5) {
            let operation = Operation::command(format!("op-{index}"), &argv);
            daemon.register_operation(&operation);
            daemon.finish_operation(&operation.id);
            ids.push(operation.id.clone());
        }
        let running = Operation::command("still-running".into(), &argv);
        daemon.register_operation(&running);

        let state = daemon.state.lock().unwrap();
        assert_eq!(
            state.operations.len(),
            COMPLETED_OPERATION_RETENTION + 1,
            "only the newest completed operations plus the running one are retained"
        );
        assert!(!state.operations.contains_key(&ids[0]));
        assert!(state.operations.contains_key(&ids[ids.len() - 1]));
        assert!(state.operations.contains_key("still-running"));
    }

    #[test]
    fn operation_history_is_bounded_per_operation() {
        let daemon = RelaunchDaemon::new(Core {
            rl: PathBuf::from("/bin/true"),
        });
        let argv = vec!["x".to_string()];
        let operation = Operation::command("bounded".into(), &argv);
        daemon.register_operation(&operation);
        for sequence in 0..(OPERATION_EVENT_CAPACITY + 10) {
            daemon.emit(&operation, Event {
                operation_id: operation.id.clone(),
                sequence: sequence as i64 + 1,
                occurred_at_ms: 0,
                kind: None,
            });
        }
        let history = operation.history.lock().unwrap();
        assert_eq!(history.len(), OPERATION_EVENT_CAPACITY);
        assert_eq!(
            history.front().map(|event| event.sequence),
            Some(11),
            "the oldest events are dropped first"
        );
        assert_eq!(
            history.back().map(|event| event.sequence),
            Some((OPERATION_EVENT_CAPACITY as i64) + 10)
        );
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

    async fn list_summaries(daemon: &RelaunchDaemon) -> Vec<OperationSummary> {
        daemon
            .list_operations(Request::new(ListOperationsRequest {}))
            .await
            .expect("list operations should answer")
            .into_inner()
            .operations
    }

    #[tokio::test]
    async fn list_operations_reports_running_then_the_terminal_state() {
        let _guard = TEST_LOCK.lock().unwrap();
        let (core, script) = fake_core("#!/bin/sh\nsleep 30\n");
        let daemon = RelaunchDaemon::new(core);
        let mut events = daemon.events.subscribe();
        let id = daemon
            .start_cli_command(vec!["sleep".into()])
            .await
            .expect("command should start");
        tokio::time::sleep(Duration::from_millis(400)).await;

        let running = list_summaries(&daemon)
            .await
            .into_iter()
            .find(|summary| summary.operation_id == id)
            .expect("a running operation should be listed");
        assert_eq!(running.status, "running");
        assert_eq!(running.finished_at_ms, 0, "a running operation has no finish time");
        assert!(running.started_at_ms > 0);
        assert!(running.last_sequence > 0, "the start log was already emitted");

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
        let terminal_sequence = finished.sequence;

        let finished_summary = list_summaries(&daemon)
            .await
            .into_iter()
            .find(|summary| summary.operation_id == id)
            .expect("the finished operation stays retained");
        assert_eq!(finished_summary.status, "cancelled");
        assert!(
            finished_summary.finished_at_ms >= finished_summary.started_at_ms,
            "the finish time follows the start time"
        );
        assert_eq!(
            finished_summary.last_sequence, terminal_sequence,
            "last_sequence is the highest emitted sequence"
        );
    }

    #[tokio::test]
    async fn list_operations_orders_newest_started_first() {
        let daemon = RelaunchDaemon::new(Core {
            rl: PathBuf::from("/bin/true"),
        });
        let argv = vec!["x".to_string()];
        let mut ids = Vec::new();
        for index in 0..3 {
            let operation = Operation::command(format!("op-{index}"), &argv);
            daemon.register_operation(&operation);
            daemon.emit(&operation, Event {
                operation_id: operation.id.clone(),
                sequence: operation.next_sequence(),
                occurred_at_ms: 0,
                kind: None,
            });
            ids.push(operation.id.clone());
        }

        let summaries = list_summaries(&daemon).await;
        let order: Vec<String> = summaries
            .iter()
            .map(|summary| summary.operation_id.clone())
            .collect();
        let mut expected = ids.clone();
        expected.reverse();
        assert_eq!(order, expected, "the newest-started operation is first");
        assert!(summaries
            .iter()
            .all(|summary| summary.status == "running" && summary.finished_at_ms == 0));
        assert!(summaries
            .iter()
            .all(|summary| summary.last_sequence == 1));
    }

    fn temp_state_dir(label: &str) -> PathBuf {
        let dir = std::env::temp_dir().join(format!(
            "relaunchd-state-{}-{}-{label}",
            std::process::id(),
            now_nanos()
        ));
        std::fs::create_dir_all(&dir).unwrap();
        dir
    }

    /// A terminal record shaped like one `finish_operation` would write.
    fn terminal_record(id: &str, status: &str, finished_at_ms: i64) -> PersistedOperation {
        let started_at_ms = finished_at_ms.saturating_sub(10);
        let log = Event {
            operation_id: id.into(),
            sequence: 1,
            occurred_at_ms: started_at_ms,
            kind: Some(pb::event::Kind::Log(LogLine {
                level: "info".into(),
                message: format!("Running {id}"),
            })),
        };
        let finished = Event {
            operation_id: id.into(),
            sequence: 2,
            occurred_at_ms: finished_at_ms,
            kind: Some(pb::event::Kind::Finished(OperationFinished {
                status: status.into(),
                error: String::new(),
                exit_code: 0,
            })),
        };
        PersistedOperation {
            id: id.into(),
            label: format!("rl {id}"),
            status: status.into(),
            started_at_ms,
            finished_at_ms,
            last_sequence: 2,
            events: vec![log, finished],
        }
    }

    #[test]
    fn operation_store_round_trips_a_terminal_record() {
        let dir = temp_state_dir("roundtrip");
        let store = OperationStore::open(dir.clone()).unwrap();
        let record = terminal_record("command-roundtrip", "succeeded", 1_000);
        store.save(&record).expect("save should succeed");

        let loaded = store.load().expect("load should succeed");
        assert_eq!(loaded.len(), 1);
        let loaded = &loaded[0];
        assert_eq!(loaded.id, record.id);
        assert_eq!(loaded.label, record.label);
        assert_eq!(loaded.status, record.status);
        assert_eq!(loaded.started_at_ms, record.started_at_ms);
        assert_eq!(loaded.finished_at_ms, record.finished_at_ms);
        assert_eq!(loaded.last_sequence, record.last_sequence);
        assert_eq!(loaded.events.len(), 2);
        assert_eq!(loaded.events[1].sequence, 2);
        assert!(matches!(
            loaded.events[1].kind,
            Some(pb::event::Kind::Finished(_))
        ));
        let _ = std::fs::remove_dir_all(dir);
    }

    #[tokio::test]
    async fn terminal_operations_replay_after_a_daemon_restart() {
        let dir = temp_state_dir("restart");
        let store = OperationStore::open(dir.clone()).unwrap();
        let first = RelaunchDaemon::with_store(
            Core {
                rl: PathBuf::from("/bin/true"),
            },
            Some(store.clone()),
        );
        let argv = vec!["fake".to_string()];
        let operation = Operation::command("command-restart".into(), &argv);
        first.register_operation(&operation);
        first.emit_log(&operation, "info", "Running rl fake".into());
        first.emit_finished(&operation, "succeeded", "", 0);
        first.finish_operation(&operation.id);

        let revived = RelaunchDaemon::with_store(
            Core {
                rl: PathBuf::from("/bin/true"),
            },
            Some(store),
        );
        let summary = list_summaries(&revived)
            .await
            .into_iter()
            .find(|summary| summary.operation_id == "command-restart")
            .expect("a persisted operation survives a restart");
        assert_eq!(summary.status, "succeeded");
        assert_eq!(summary.last_sequence, 2);

        let mut stream = revived
            .watch_events(Request::new(WatchEventsRequest {
                operation_id: "command-restart".into(),
                after_sequence: 0,
            }))
            .await
            .expect("a persisted operation is watchable")
            .into_inner();
        let replayed = collect_until_finished(&mut stream).await;
        assert_eq!(replayed.first().map(|event| event.sequence), Some(1));
        assert_eq!(replayed.last().map(|event| event.sequence), Some(2));
        assert_strictly_increasing(&replayed);
        let _ = std::fs::remove_dir_all(dir);
    }

    #[tokio::test]
    async fn a_persisted_running_record_becomes_interrupted() {
        let dir = temp_state_dir("interrupted");
        let store = OperationStore::open(dir.clone()).unwrap();
        let mut record = terminal_record("command-abandoned", "succeeded", 1_000);
        record.status = "running".into();
        record.finished_at_ms = 0;
        record.last_sequence = 1;
        record.events.truncate(1);
        store.save(&record).expect("a running record saves");

        let daemon = RelaunchDaemon::with_store(
            Core {
                rl: PathBuf::from("/bin/true"),
            },
            Some(store.clone()),
        );
        let summary = list_summaries(&daemon)
            .await
            .into_iter()
            .find(|summary| summary.operation_id == "command-abandoned")
            .expect("the interrupted operation stays listable");
        assert_eq!(summary.status, "interrupted");
        assert!(summary.finished_at_ms > 0, "the correction has a finish time");
        assert_eq!(summary.last_sequence, 3);

        let reloaded = store.load().expect("the correction is persisted");
        assert_eq!(reloaded.len(), 1);
        assert_eq!(reloaded[0].status, "interrupted");
        assert_eq!(reloaded[0].last_sequence, 3);

        let mut stream = daemon
            .watch_events(Request::new(WatchEventsRequest {
                operation_id: "command-abandoned".into(),
                after_sequence: 0,
            }))
            .await
            .expect("the interrupted operation replays")
            .into_inner();
        let replayed = collect_until_finished(&mut stream).await;
        match replayed.last().and_then(|event| event.kind.as_ref()) {
            Some(pb::event::Kind::Finished(finished)) => {
                assert_eq!(finished.status, "interrupted");
                assert!(finished.error.contains("restarted"));
            }
            _ => panic!("the replay must end with a truthful Finished event"),
        }
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn a_corrupt_journal_record_is_skipped() {
        let dir = temp_state_dir("corrupt");
        let store = OperationStore::open(dir.clone()).unwrap();
        store
            .save(&terminal_record("command-good", "succeeded", 2_000))
            .unwrap();
        std::fs::write(dir.join("command-broken-0000.json"), b"not json").unwrap();
        std::fs::write(dir.join("command-broken-0001.json"), b"{\"id\":\"x\"}").unwrap();

        let daemon = RelaunchDaemon::with_store(
            Core {
                rl: PathBuf::from("/bin/true"),
            },
            Some(store.clone()),
        );
        let state = daemon.state.lock().unwrap();
        assert_eq!(state.operations.len(), 1);
        assert!(state.operations.contains_key("command-good"));
        drop(state);
        assert_eq!(store.load().unwrap().len(), 1);
        let _ = std::fs::remove_dir_all(dir);
    }

    #[test]
    fn the_journal_keeps_only_the_newest_terminal_operations() {
        let dir = temp_state_dir("retention");
        let store = OperationStore::open(dir.clone()).unwrap();
        for index in 0..(COMPLETED_OPERATION_RETENTION + 6) {
            let record = terminal_record(
                &format!("command-{index:02}"),
                "succeeded",
                1_000 + index as i64,
            );
            store.save(&record).unwrap();
        }

        let daemon = RelaunchDaemon::with_store(
            Core {
                rl: PathBuf::from("/bin/true"),
            },
            Some(store.clone()),
        );
        {
            let state = daemon.state.lock().unwrap();
            assert_eq!(state.operations.len(), COMPLETED_OPERATION_RETENTION);
            assert!(!state.operations.contains_key("command-00"));
            assert!(state
                .operations
                .contains_key(&format!("command-{:02}", COMPLETED_OPERATION_RETENTION + 5)));
        }
        let remaining = store.load().unwrap();
        assert_eq!(remaining.len(), COMPLETED_OPERATION_RETENTION);
        assert!(!remaining.iter().any(|record| record.id == "command-00"));
        let _ = std::fs::remove_dir_all(dir);
    }

    #[tokio::test]
    async fn a_daemon_without_a_journal_still_serves() {
        let daemon = RelaunchDaemon::new(Core {
            rl: PathBuf::from("/bin/true"),
        });
        let operation = Operation::command("no-store".into(), &["fake".to_string()]);
        daemon.register_operation(&operation);
        daemon.emit_finished(&operation, "succeeded", "", 0);
        daemon.finish_operation(&operation.id);

        let summaries = list_summaries(&daemon).await;
        assert_eq!(summaries.len(), 1);
        assert_eq!(summaries[0].status, "succeeded");
    }
}
