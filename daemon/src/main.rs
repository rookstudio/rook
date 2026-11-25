//! The local gRPC daemon for ReLauncher surfaces.
//!
//! The transport is intentionally thin: durable state and real effects stay in
//! the existing `rl` core. This process adapts the core's JSON product contract
//! and its Unix-socket operation daemon to the versioned gRPC contract the
//! Flutter shell speaks. It never invents an installed instance or a successful
//! launch when the core did not report one.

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
use serde::{Deserialize, Serialize};
use serde_json::Value;
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::net::unix::OwnedReadHalf;
use tokio::net::UnixStream;
use tokio::process::Command;
use tokio::sync::broadcast;
use tokio_stream::wrappers::BroadcastStream;
use tonic::transport::Server;
use tonic::{Request, Response, Status};

pub mod pb {
    tonic::include_proto!("relauncher.v1");
}

use pb::launcher_service_server::{LauncherService, LauncherServiceServer};
use pb::{
    Account, AddModRequest, CancelOperationRequest, CancelOperationResponse, CreateInstanceRequest,
    CreateOfflineAccountRequest, DeleteInstanceRequest, DeleteInstanceResponse, Event, Game,
    GetInstanceRequest, GetOverviewRequest, HelloRequest, HelloResponse, InstallPlan, Instance,
    ListLoaderVersionsRequest, ListModsRequest, Loader, LoaderVersion, LoaderVersionList, LogLine,
    Mod, ModHit, ModList, ModSearchResult, OperationFinished, PlanInstallRequest, Progress,
    RemoveModRequest, RespondPromptRequest, RespondPromptResponse, SearchModsRequest,
    SelectInstanceRequest, SetModEnabledRequest, Source, Stage, StartInstallRequest,
    StartLaunchRequest, StartOperationResponse, Step, UpdateModsRequest, WatchEventsRequest,
};

const PROTOCOL_VERSION: i32 = 1;
const SCHEMA_VERSION: i32 = 1;
const EVENT_CAPACITY: usize = 512;
const COMMAND_TIMEOUT: Duration = Duration::from_secs(180);
const CORE_START_TIMEOUT: Duration = Duration::from_secs(15);
const EVENT_START_DELAY: Duration = Duration::from_millis(150);

#[derive(Clone)]
struct RelaunchDaemon {
    state: Arc<Mutex<State>>,
    events: broadcast::Sender<Event>,
    core: Core,
}

struct State {
    plans: HashMap<String, PlanRecord>,
    operations: HashMap<String, Arc<Operation>>,
}

struct PlanRecord {
    instance_id: String,
    sources: Vec<String>,
}

struct Operation {
    id: String,
    instance_name: String,
    kind: String,
    sequence: AtomicU64,
}

impl Operation {
    fn new(id: String, instance_name: String, kind: String) -> Arc<Self> {
        Arc::new(Self {
            id,
            instance_name,
            kind,
            sequence: AtomicU64::new(0),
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

    async fn get_instance(
        &self,
        request: Request<GetInstanceRequest>,
    ) -> Result<Response<Instance>, Status> {
        let overview = self.core.overview().await?;
        find_instance(&overview, &request.into_inner().instance_id)
            .cloned()
            .map(Response::new)
            .ok_or_else(|| Status::not_found("instance not found"))
    }

    async fn create_offline_account(
        &self,
        request: Request<CreateOfflineAccountRequest>,
    ) -> Result<Response<Account>, Status> {
        let username = request.into_inner().username;
        if username.trim().is_empty() {
            return Err(Status::invalid_argument("an offline account needs a name"));
        }
        let payload = self
            .core
            .run_json(&["account", "login", "offline", "--name", &username])
            .await?;
        let account: AccountPayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned an account this daemon cannot read: {error}"
            ))
        })?;
        Ok(Response::new(account.into_proto()))
    }

    async fn create_instance(
        &self,
        request: Request<CreateInstanceRequest>,
    ) -> Result<Response<Instance>, Status> {
        let request = request.into_inner();
        if request.name.trim().is_empty() {
            return Err(Status::invalid_argument("an instance needs a name"));
        }
        if request.game_version.trim().is_empty() {
            return Err(Status::invalid_argument(
                "an instance needs a Minecraft version",
            ));
        }
        if !request.loader.is_empty() && request.loader_version.trim().is_empty() {
            return Err(Status::invalid_argument(
                "a loader needs an explicit loader version",
            ));
        }

        let mut args = vec![
            "minecraft".to_string(),
            "instance".to_string(),
            "create".to_string(),
            request.name.clone(),
            "--game-version".to_string(),
            request.game_version.clone(),
        ];
        if !request.loader.is_empty() {
            args.push("--loader".to_string());
            args.push(request.loader.clone());
            args.push("--loader-version".to_string());
            args.push(request.loader_version.clone());
        }
        if !request.account_id.is_empty() {
            args.push("--account".to_string());
            args.push(request.account_id.clone());
        }
        let refs: Vec<&str> = args.iter().map(String::as_str).collect();
        let payload = self.core.run_json(&refs).await?;
        let instance: InstancePayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned an instance this daemon cannot read: {error}"
            ))
        })?;
        Ok(Response::new(instance.into_proto()))
    }

    async fn list_loader_versions(
        &self,
        request: Request<ListLoaderVersionsRequest>,
    ) -> Result<Response<LoaderVersionList>, Status> {
        let request = request.into_inner();
        if request.loader.trim().is_empty() {
            return Err(Status::invalid_argument("a loader name is required"));
        }
        if request.minecraft.trim().is_empty() {
            return Err(Status::invalid_argument("a Minecraft version is required"));
        }
        let payload = self
            .core
            .run_json(&[
                "minecraft",
                "version",
                "list",
                "--loader",
                &request.loader,
                "--minecraft",
                &request.minecraft,
            ])
            .await?;
        let list: LoaderVersionListPayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned a loader catalog this daemon cannot read: {error}"
            ))
        })?;
        Ok(Response::new(list.into_proto()))
    }

    async fn select_instance(
        &self,
        request: Request<SelectInstanceRequest>,
    ) -> Result<Response<Instance>, Status> {
        let instance_id = request.into_inner().instance_id;
        if instance_id.trim().is_empty() {
            return Err(Status::invalid_argument("an instance id is required"));
        }
        let payload = self
            .core
            .run_json(&["minecraft", "instance", "use", &instance_id])
            .await?;
        let instance: InstancePayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned an instance this daemon cannot read: {error}"
            ))
        })?;
        Ok(Response::new(instance.into_proto()))
    }

    async fn delete_instance(
        &self,
        request: Request<DeleteInstanceRequest>,
    ) -> Result<Response<DeleteInstanceResponse>, Status> {
        let request = request.into_inner();
        if !request.confirmed {
            return Err(Status::permission_denied(
                "deleting an instance needs explicit confirmation",
            ));
        }
        if request.instance_id.trim().is_empty() {
            return Err(Status::invalid_argument("an instance id is required"));
        }
        self.core
            .run_ok(&[
                "minecraft",
                "instance",
                "delete",
                &request.instance_id,
                "--yes",
            ])
            .await?;
        Ok(Response::new(DeleteInstanceResponse { deleted: true }))
    }

    async fn list_mods(
        &self,
        request: Request<ListModsRequest>,
    ) -> Result<Response<ModList>, Status> {
        let instance_id = request.into_inner().instance_id;
        if instance_id.trim().is_empty() {
            return Err(Status::invalid_argument("an instance id is required"));
        }
        let payload = self
            .core
            .run_json(&["minecraft", "mod", "list", &instance_id])
            .await?;
        let list: ModListPayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned a mod list this daemon cannot read: {error}"
            ))
        })?;
        Ok(Response::new(list.into_proto()))
    }

    async fn search_mods(
        &self,
        request: Request<SearchModsRequest>,
    ) -> Result<Response<ModSearchResult>, Status> {
        let request = request.into_inner();
        if request.instance_id.trim().is_empty() {
            return Err(Status::invalid_argument("an instance id is required"));
        }
        if request.query.trim().is_empty() {
            return Err(Status::invalid_argument("a search query is required"));
        }
        let payload = self
            .core
            .run_json(&[
                "minecraft",
                "mod",
                "search",
                &request.query,
                "--instance",
                &request.instance_id,
            ])
            .await?;
        let result: ModSearchResultPayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned mod search results this daemon cannot read: {error}"
            ))
        })?;
        Ok(Response::new(result.into_proto()))
    }

    async fn add_mod(
        &self,
        request: Request<AddModRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let request = request.into_inner();
        require_mod_selector(&request.instance_id, &request.provider, &request.project_id)?;
        let selector = format!("{}:{}", request.provider, request.project_id);
        let mut args = vec!["minecraft", "mod", "add", &request.instance_id, &selector];
        if !request.version.is_empty() {
            args.push("--mod-version");
            args.push(&request.version);
        }
        args.push("--background");
        let id = self
            .start_mod_operation("mod-add", &request.instance_id, &args)
            .await?;
        Ok(Response::new(StartOperationResponse { operation_id: id }))
    }

    async fn remove_mod(
        &self,
        request: Request<RemoveModRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let request = request.into_inner();
        require_mod_selector(&request.instance_id, &request.provider, &request.project_id)?;
        let selector = format!("{}:{}", request.provider, request.project_id);
        let args = [
            "minecraft",
            "mod",
            "remove",
            &request.instance_id,
            &selector,
            "--background",
        ];
        let id = self
            .start_mod_operation("mod-remove", &request.instance_id, &args)
            .await?;
        Ok(Response::new(StartOperationResponse { operation_id: id }))
    }

    async fn set_mod_enabled(
        &self,
        request: Request<SetModEnabledRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let request = request.into_inner();
        require_mod_selector(&request.instance_id, &request.provider, &request.project_id)?;
        let selector = format!("{}:{}", request.provider, request.project_id);
        let action = if request.enabled { "enable" } else { "disable" };
        let args = [
            "minecraft",
            "mod",
            action,
            &request.instance_id,
            &selector,
            "--background",
        ];
        let id = self
            .start_mod_operation(
                if request.enabled {
                    "mod-enable"
                } else {
                    "mod-disable"
                },
                &request.instance_id,
                &args,
            )
            .await?;
        Ok(Response::new(StartOperationResponse { operation_id: id }))
    }

    async fn update_mods(
        &self,
        request: Request<UpdateModsRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let instance_id = request.into_inner().instance_id;
        if instance_id.trim().is_empty() {
            return Err(Status::invalid_argument("an instance id is required"));
        }
        let args = ["minecraft", "mod", "update", &instance_id, "--background"];
        let id = self
            .start_mod_operation("mod-update", &instance_id, &args)
            .await?;
        Ok(Response::new(StartOperationResponse { operation_id: id }))
    }

    async fn plan_install(
        &self,
        request: Request<PlanInstallRequest>,
    ) -> Result<Response<InstallPlan>, Status> {
        let instance_id = request.into_inner().instance_id;
        let payload = self
            .core
            .run_json(&["minecraft", "instance", "plan", &instance_id])
            .await?;
        let plan: PlanPayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned a plan this daemon cannot read: {error}"
            ))
        })?;
        if plan.instance_id != instance_id {
            return Err(Status::internal(
                "the core returned a plan for a different instance",
            ));
        }
        let plan_id = format!("plan-{}-{}", instance_id, now_nanos());
        let sources: Vec<String> = plan
            .sources
            .iter()
            .map(|source| source.prefix.clone())
            .collect();
        let proto = InstallPlan {
            plan_id: plan_id.clone(),
            instance_id: plan.instance_id.clone(),
            network_bytes: plan.network_bytes,
            sources: plan
                .sources
                .into_iter()
                .map(SourcePayload::into_proto)
                .collect(),
            stages: plan
                .stages
                .into_iter()
                .map(StagePayload::into_proto)
                .collect(),
        };
        self.state
            .lock()
            .map_err(|_| Status::internal("state poisoned"))?
            .plans
            .insert(
                plan_id,
                PlanRecord {
                    instance_id,
                    sources,
                },
            );
        Ok(Response::new(proto))
    }

    async fn start_install(
        &self,
        request: Request<StartInstallRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let request = request.into_inner();
        let plan = {
            let mut state = self
                .state
                .lock()
                .map_err(|_| Status::internal("state poisoned"))?;
            let plan = state
                .plans
                .remove(&request.plan_id)
                .ok_or_else(|| Status::failed_precondition("plan is stale"))?;
            if plan.instance_id != request.instance_id {
                return Err(Status::failed_precondition("plan does not match instance"));
            }
            plan
        };
        if !request.allow_all_sources {
            for source in &plan.sources {
                if !request.allow_sources.iter().any(|prefix| prefix == source) {
                    return Err(Status::permission_denied(format!(
                        "source not approved: {source}"
                    )));
                }
            }
        }
        let overview = self.core.overview().await?;
        let instance = find_instance(&overview, &request.instance_id)
            .cloned()
            .ok_or_else(|| Status::not_found("instance not found"))?;
        let allow = if request.allow_all_sources {
            Some("all".to_string())
        } else if request.allow_sources.is_empty() {
            None
        } else {
            Some(request.allow_sources.join(","))
        };
        let id = self
            .start_core_operation("install", instance, allow)
            .await?;
        Ok(Response::new(StartOperationResponse { operation_id: id }))
    }

    async fn start_launch(
        &self,
        request: Request<StartLaunchRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let request = request.into_inner();
        if !request.allow_launch {
            return Err(Status::permission_denied("launch consent is required"));
        }
        let overview = self.core.overview().await?;
        let instance = find_instance(&overview, &request.instance_id)
            .cloned()
            .ok_or_else(|| Status::not_found("instance not found"))?;
        if !instance.installed {
            return Err(Status::failed_precondition("instance is not installed"));
        }
        let id = self.start_core_operation("launch", instance, None).await?;
        Ok(Response::new(StartOperationResponse { operation_id: id }))
    }

    async fn cancel_operation(
        &self,
        request: Request<CancelOperationRequest>,
    ) -> Result<Response<CancelOperationResponse>, Status> {
        let id = request.into_inner().operation_id;
        let found = self
            .state
            .lock()
            .map_err(|_| Status::internal("state poisoned"))?
            .operations
            .contains_key(&id);
        if !found {
            return Ok(Response::new(CancelOperationResponse { accepted: false }));
        }
        let accepted = self.core.cancel(&id).await?;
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

    async fn respond_prompt(
        &self,
        request: Request<RespondPromptRequest>,
    ) -> Result<Response<RespondPromptResponse>, Status> {
        Ok(Response::new(RespondPromptResponse {
            accepted: !request.into_inner().prompt_id.is_empty(),
        }))
    }
}

impl RelaunchDaemon {
    fn new(core: Core) -> Self {
        let (events, _) = broadcast::channel(EVENT_CAPACITY);
        Self {
            state: Arc::new(Mutex::new(State {
                plans: HashMap::new(),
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

    async fn start_core_operation(
        &self,
        kind: &str,
        instance: Instance,
        allow_sources: Option<String>,
    ) -> Result<String, Status> {
        let (id, reader) = self.core.submit(kind, &instance.id, allow_sources).await?;
        let operation = Operation::new(id.clone(), instance.name, kind.to_string());
        self.register_operation(&operation);
        let daemon = self.clone();
        tokio::spawn(async move {
            daemon.stream_operation(operation, reader).await;
        });
        Ok(id)
    }

    async fn start_mod_operation(
        &self,
        kind: &str,
        instance_id: &str,
        args: &[&str],
    ) -> Result<String, Status> {
        self.core.ensure_daemon().await?;
        let payload = self.core.run_json(args).await?;
        let submitted: OperationRefPayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned a mod operation this daemon cannot read: {error}"
            ))
        })?;
        let operation_id = submitted.operation_id;
        if operation_id.trim().is_empty() {
            return Err(Status::internal(
                "the core returned an empty mod operation id",
            ));
        }
        let overview = self.core.overview().await?;
        let instance = find_instance(&overview, instance_id)
            .cloned()
            .ok_or_else(|| Status::not_found("instance not found"))?;
        let reader = self.core.attach(&operation_id).await?;
        let operation = Operation::new(operation_id.clone(), instance.name, kind.to_string());
        self.register_operation(&operation);
        let daemon = self.clone();
        tokio::spawn(async move {
            daemon.stream_operation(operation, reader).await;
        });
        Ok(operation_id)
    }

    async fn stream_operation(
        &self,
        operation: Arc<Operation>,
        mut reader: BufReader<OwnedReadHalf>,
    ) {
        // The surface receives the operation id from StartInstall/StartLaunch only
        // after this task is spawned. Let that round trip finish before the first
        // event so the UI can associate the stream with the operation.
        tokio::time::sleep(EVENT_START_DELAY).await;
        self.emit_log(
            &operation,
            "info",
            if operation.kind == "launch" {
                format!("Starting {}", operation.instance_name)
            } else {
                format!("Preparing {}", operation.instance_name)
            },
        );

        let mut terminal = false;
        let mut terminal_status = String::new();
        let mut last_stage = String::new();
        loop {
            let mut line = String::new();
            match reader.read_line(&mut line).await {
                Ok(0) => break,
                Ok(_) => {}
                Err(error) => {
                    self.emit_finished(
                        &operation,
                        "failed",
                        &format!("The core operation stream failed: {error}"),
                        1,
                    );
                    terminal = true;
                    break;
                }
            }
            if line.trim().is_empty() {
                continue;
            }
            let frame: CoreFrame = match serde_json::from_str(&line) {
                Ok(frame) => frame,
                Err(error) => {
                    self.emit_finished(
                        &operation,
                        "failed",
                        &format!("The core daemon sent a frame this adapter cannot read: {error}"),
                        1,
                    );
                    terminal = true;
                    break;
                }
            };
            if frame.kind == "error" {
                self.emit_finished(
                    &operation,
                    "failed",
                    frame
                        .message
                        .as_deref()
                        .unwrap_or("The core daemon refused the operation."),
                    1,
                );
                terminal = true;
                break;
            }
            let Some(progress) = frame.progress else {
                continue;
            };
            let status = status_name(&progress.status);
            if is_terminal(&status) {
                let error = match status.as_str() {
                    "cancelled" => "Cancelled by the person.".to_string(),
                    "failed" => progress
                        .summary
                        .clone()
                        .or_else(|| progress.stage.clone())
                        .unwrap_or_else(|| "The operation failed.".to_string()),
                    "recovery-required" => progress
                        .summary
                        .clone()
                        .or_else(|| progress.stage.clone())
                        .map(|message| format!("{message}: the operation needs recovery."))
                        .unwrap_or_else(|| "The operation needs recovery.".to_string()),
                    _ => String::new(),
                };
                terminal_status = status.clone();
                self.emit_finished(
                    &operation,
                    &status,
                    &error,
                    if status == "succeeded" { 0 } else { 1 },
                );
                terminal = true;
                break;
            }
            if progress.stage.as_deref().unwrap_or_default() != last_stage {
                last_stage = progress.stage.clone().unwrap_or_default();
                if !last_stage.is_empty() {
                    self.emit_log(&operation, "info", last_stage.clone());
                }
            }
            self.emit(Event {
                operation_id: operation.id.clone(),
                sequence: operation.next_sequence(),
                occurred_at_ms: now_ms(),
                kind: Some(pb::event::Kind::Progress(Progress {
                    stage_key: progress.stage_key.unwrap_or_default(),
                    stage: progress.stage.unwrap_or_default(),
                    fraction: progress.fraction.clamp(0.0, 1.0),
                    completed_files: progress.completed_files,
                    total_files: progress.total_files,
                    completed_bytes: progress.completed_bytes,
                    total_bytes: progress.total_bytes,
                    current_item: progress.current_item.unwrap_or_default(),
                })),
            });
        }
        if !terminal {
            self.emit_finished(
                &operation,
                "failed",
                "The core daemon closed the operation stream before reporting a terminal state.",
                1,
            );
        }
        // A cancelled or interrupted process can leave a kernel intent that the
        // next launch correctly refuses. Resolve it now, while the operation is
        // terminal and no new process is being proposed, so the next attempt is
        // not blocked by cleanup from this one.
        if terminal_status != "succeeded" {
            if let Err(error) = self.core.recover().await {
                eprintln!(
                    "relaunchd: post-operation recovery failed: {}",
                    error.message()
                );
            }
        }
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
/// process call; every long effect is submitted to the core's own daemon so it
/// survives this adapter and can be cancelled through the same operation id.
#[derive(Clone)]
struct Core {
    rl: PathBuf,
    socket: PathBuf,
}

impl Core {
    fn from_environment() -> Self {
        Self {
            rl: rl_binary(),
            socket: core_socket_path(),
        }
    }

    async fn overview(&self) -> Result<pb::Overview, Status> {
        let payload = self.run_json(&["overview"]).await?;
        eprintln!(
            "relaunchd debug: overview payload accounts={} games={}",
            payload
                .get("accounts")
                .and_then(Value::as_array)
                .map_or(0, Vec::len),
            payload
                .get("games")
                .and_then(Value::as_array)
                .map_or(0, Vec::len)
        );
        let overview: OverviewPayload = serde_json::from_value(payload).map_err(|error| {
            Status::internal(format!(
                "the core returned an overview this daemon cannot read: {error}"
            ))
        })?;
        Ok(overview.into_proto())
    }

    async fn run_json(&self, args: &[&str]) -> Result<Value, Status> {
        let envelope = self.run_envelope(args).await?;
        envelope
            .data
            .payload
            .ok_or_else(|| Status::internal("the launcher core returned no payload"))
    }

    async fn run_ok(&self, args: &[&str]) -> Result<(), Status> {
        self.run_envelope(args).await?;
        Ok(())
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

    async fn ensure_daemon(&self) -> Result<(), Status> {
        if UnixStream::connect(&self.socket).await.is_ok() {
            return Ok(());
        }
        let output = tokio::time::timeout(
            CORE_START_TIMEOUT,
            Command::new(&self.rl)
                .arg("daemon")
                .arg("start")
                .stdin(Stdio::null())
                .stdout(Stdio::piped())
                .stderr(Stdio::piped())
                .kill_on_drop(true)
                .output(),
        )
        .await
        .map_err(|_| Status::deadline_exceeded("the launcher daemon did not start in time"))?
        .map_err(|error| {
            Status::unavailable(format!(
                "cannot run the launcher core at '{}': {error}",
                self.rl.display()
            ))
        })?;
        if !output.status.success() {
            let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
            return Err(Status::unavailable(if stderr.is_empty() {
                "the launcher daemon did not start".into()
            } else {
                stderr
            }));
        }
        for _ in 0..100 {
            if UnixStream::connect(&self.socket).await.is_ok() {
                return Ok(());
            }
            tokio::time::sleep(Duration::from_millis(100)).await;
        }
        Err(Status::unavailable(format!(
            "the launcher daemon did not open '{}'",
            self.socket.display()
        )))
    }

    async fn attach(&self, operation_id: &str) -> Result<BufReader<OwnedReadHalf>, Status> {
        self.ensure_daemon().await?;
        let stream = UnixStream::connect(&self.socket).await.map_err(|error| {
            Status::unavailable(format!("cannot connect to the launcher daemon: {error}"))
        })?;
        let (read, mut write) = stream.into_split();
        let request = AttachRequest {
            op: "attach",
            id: operation_id,
        };
        let mut line = serde_json::to_vec(&request)
            .map_err(|error| Status::internal(format!("cannot encode an attach: {error}")))?;
        line.push(b'\n');
        write.write_all(&line).await.map_err(|error| {
            Status::unavailable(format!("cannot attach to the launcher operation: {error}"))
        })?;
        write.flush().await.map_err(|error| {
            Status::unavailable(format!("cannot attach to the launcher operation: {error}"))
        })?;
        Ok(BufReader::new(read))
    }

    async fn submit(
        &self,
        kind: &str,
        target: &str,
        allow_sources: Option<String>,
    ) -> Result<(String, BufReader<OwnedReadHalf>), Status> {
        self.ensure_daemon().await?;
        let stream = UnixStream::connect(&self.socket).await.map_err(|error| {
            Status::unavailable(format!("cannot connect to the launcher daemon: {error}"))
        })?;
        let (read, mut write) = stream.into_split();
        let request = SubmitRequest {
            op: "submit",
            kind,
            target,
            allow_sources,
        };
        let mut line = serde_json::to_vec(&request)
            .map_err(|error| Status::internal(format!("cannot encode a submit: {error}")))?;
        line.push(b'\n');
        write.write_all(&line).await.map_err(|error| {
            Status::unavailable(format!("cannot submit to the launcher daemon: {error}"))
        })?;
        write.flush().await.map_err(|error| {
            Status::unavailable(format!("cannot submit to the launcher daemon: {error}"))
        })?;
        let mut reader = BufReader::new(read);
        let frame = read_frame(&mut reader).await?;
        if frame.kind == "error" {
            return Err(Status::failed_precondition(frame.message.unwrap_or_else(
                || "the launcher daemon refused the operation".into(),
            )));
        }
        let id = frame.operation_id.ok_or_else(|| {
            Status::internal("the launcher daemon did not acknowledge an operation")
        })?;
        Ok((id, reader))
    }

    async fn recover(&self) -> Result<Value, Status> {
        self.run_json(&["kernel", "recover"]).await
    }

    async fn cancel(&self, operation_id: &str) -> Result<bool, Status> {
        let stream = UnixStream::connect(&self.socket).await.map_err(|error| {
            Status::unavailable(format!("cannot connect to the launcher daemon: {error}"))
        })?;
        let (read, mut write) = stream.into_split();
        let request = CancelRequest {
            op: "cancel",
            id: operation_id,
        };
        let mut line = serde_json::to_vec(&request)
            .map_err(|error| Status::internal(format!("cannot encode a cancel: {error}")))?;
        line.push(b'\n');
        write.write_all(&line).await.map_err(|error| {
            Status::unavailable(format!("cannot cancel the launcher operation: {error}"))
        })?;
        write.flush().await.map_err(|error| {
            Status::unavailable(format!("cannot cancel the launcher operation: {error}"))
        })?;
        let mut reader = BufReader::new(read);
        let frame = read_frame(&mut reader).await?;
        Ok(frame.kind != "error")
    }
}

async fn read_frame(reader: &mut BufReader<OwnedReadHalf>) -> Result<CoreFrame, Status> {
    let mut line = String::new();
    let read = reader.read_line(&mut line).await.map_err(|error| {
        Status::unavailable(format!("cannot read the launcher daemon: {error}"))
    })?;
    if read == 0 {
        return Err(Status::unavailable(
            "the launcher daemon closed the connection without a reply",
        ));
    }
    serde_json::from_str(&line).map_err(|error| {
        Status::internal(format!(
            "the launcher daemon sent an unreadable frame: {error}"
        ))
    })
}

fn require_mod_selector(instance_id: &str, provider: &str, project_id: &str) -> Result<(), Status> {
    if instance_id.trim().is_empty() {
        return Err(Status::invalid_argument("an instance id is required"));
    }
    if provider.trim().is_empty() || project_id.trim().is_empty() {
        return Err(Status::invalid_argument(
            "a mod needs a provider and project id",
        ));
    }
    Ok(())
}

fn find_instance<'a>(overview: &'a pb::Overview, id: &str) -> Option<&'a Instance> {
    overview
        .games
        .iter()
        .flat_map(|game| game.instances.iter())
        .find(|instance| instance.id == id)
}

fn status_name(value: &Value) -> String {
    let raw = match value {
        Value::String(value) => value.clone(),
        Value::Number(value) => match value.as_i64() {
            Some(2) => "succeeded".into(),
            Some(3) => "failed".into(),
            Some(4) => "cancelled".into(),
            Some(5) => "recovery-required".into(),
            Some(1) => "running".into(),
            Some(0) => "pending".into(),
            _ => value.to_string(),
        },
        _ => value.to_string(),
    };
    let normalized = raw.to_lowercase().replace(['_', '-'], "");
    match normalized.as_str() {
        "succeeded" => "succeeded".into(),
        "failed" => "failed".into(),
        "canceled" | "cancelled" => "cancelled".into(),
        "recoveryrequired" => "recovery-required".into(),
        "running" => "running".into(),
        "pending" => "pending".into(),
        _ => normalized,
    }
}

fn is_terminal(status: &str) -> bool {
    matches!(
        status,
        "succeeded" | "failed" | "cancelled" | "recovery-required"
    )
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

fn core_socket_path() -> PathBuf {
    if let Some(runtime) = absolute_env("XDG_RUNTIME_DIR") {
        return runtime.join("relauncher").join("daemon.sock");
    }
    let data = absolute_env("XDG_DATA_HOME").unwrap_or_else(|| {
        let home = std::env::var("HOME").unwrap_or_else(|_| ".".into());
        PathBuf::from(home).join(".local").join("share")
    });
    data.join("relauncher").join("run").join("daemon.sock")
}

fn absolute_env(name: &str) -> Option<PathBuf> {
    let value = std::env::var(name).ok()?;
    let path = PathBuf::from(value);
    path.is_absolute().then_some(path)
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

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct SubmitRequest<'a> {
    op: &'a str,
    kind: &'a str,
    target: &'a str,
    #[serde(skip_serializing_if = "Option::is_none")]
    allow_sources: Option<String>,
}

#[derive(Serialize)]
struct AttachRequest<'a> {
    op: &'a str,
    id: &'a str,
}

#[derive(Serialize)]
struct CancelRequest<'a> {
    op: &'a str,
    id: &'a str,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct CoreFrame {
    #[serde(rename = "type", default)]
    kind: String,
    #[serde(default)]
    operation_id: Option<String>,
    #[serde(default)]
    message: Option<String>,
    #[serde(default)]
    progress: Option<CoreProgress>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct CoreProgress {
    #[serde(default)]
    status: Value,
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
    #[serde(default)]
    summary: Option<String>,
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

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct OperationRefPayload {
    #[serde(default)]
    operation_id: String,
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct ModListPayload {
    #[serde(default)]
    instance_id: String,
    #[serde(default)]
    mods: Vec<ModPayload>,
}

impl ModListPayload {
    fn into_proto(self) -> ModList {
        ModList {
            instance_id: self.instance_id,
            mods: self.mods.into_iter().map(ModPayload::into_proto).collect(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct ModPayload {
    #[serde(default)]
    provider: String,
    #[serde(default)]
    project_id: String,
    #[serde(default)]
    enabled: bool,
    #[serde(default)]
    version: Option<String>,
}

impl ModPayload {
    fn into_proto(self) -> Mod {
        Mod {
            provider: self.provider,
            project_id: self.project_id,
            enabled: self.enabled,
            version: self.version.unwrap_or_default(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct ModSearchResultPayload {
    #[serde(default)]
    instance_id: String,
    #[serde(default)]
    query: String,
    #[serde(default)]
    mods: Vec<ModHitPayload>,
}

impl ModSearchResultPayload {
    fn into_proto(self) -> ModSearchResult {
        ModSearchResult {
            instance_id: self.instance_id,
            query: self.query,
            mods: self
                .mods
                .into_iter()
                .map(ModHitPayload::into_proto)
                .collect(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct ModHitPayload {
    #[serde(default)]
    provider: String,
    #[serde(default)]
    project_id: String,
    #[serde(default)]
    title: String,
    #[serde(default)]
    summary: Option<String>,
}

impl ModHitPayload {
    fn into_proto(self) -> ModHit {
        ModHit {
            provider: self.provider,
            project_id: self.project_id,
            title: self.title,
            summary: self.summary.unwrap_or_default(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct LoaderVersionListPayload {
    #[serde(default)]
    loader: String,
    #[serde(default)]
    minecraft: String,
    #[serde(default)]
    versions: Vec<LoaderVersionPayload>,
}

impl LoaderVersionListPayload {
    fn into_proto(self) -> LoaderVersionList {
        LoaderVersionList {
            loader: self.loader,
            minecraft: self.minecraft,
            versions: self
                .versions
                .into_iter()
                .map(LoaderVersionPayload::into_proto)
                .collect(),
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct LoaderVersionPayload {
    #[serde(default)]
    loader: String,
    #[serde(default)]
    uid: String,
    #[serde(default)]
    version: String,
    #[serde(default)]
    name: Option<String>,
    #[serde(default)]
    release_type: String,
    #[serde(default)]
    release_time: String,
    #[serde(default)]
    minecraft_compatibility: String,
    #[serde(default)]
    recommended: bool,
    #[serde(default)]
    supported: bool,
}

impl LoaderVersionPayload {
    fn into_proto(self) -> LoaderVersion {
        LoaderVersion {
            loader: self.loader,
            uid: self.uid,
            version: self.version,
            name: self.name.unwrap_or_default(),
            release_type: self.release_type,
            release_time: self.release_time,
            minecraft_compatibility: self.minecraft_compatibility,
            recommended: self.recommended,
            supported: self.supported,
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct PlanPayload {
    #[serde(default)]
    instance_id: String,
    #[serde(default)]
    network_bytes: i64,
    #[serde(default)]
    sources: Vec<SourcePayload>,
    #[serde(default)]
    stages: Vec<StagePayload>,
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct SourcePayload {
    #[serde(default)]
    kind: String,
    #[serde(default)]
    prefix: String,
    #[serde(default)]
    purpose: String,
}

impl SourcePayload {
    fn into_proto(self) -> Source {
        Source {
            kind: self.kind,
            prefix: self.prefix,
            purpose: self.purpose,
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
struct StagePayload {
    #[serde(default)]
    stage: i32,
    #[serde(default)]
    steps: i32,
    #[serde(default)]
    payload_bytes: i64,
    #[serde(default)]
    irreversible: bool,
    #[serde(default)]
    consent: String,
    #[serde(default)]
    refusal_codes: Vec<String>,
}

impl StagePayload {
    fn into_proto(self) -> Stage {
        Stage {
            stage: self.stage,
            steps: self.steps,
            payload_bytes: self.payload_bytes,
            irreversible: self.irreversible,
            consent: self.consent,
            refusal_codes: self.refusal_codes,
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
    println!("core socket: {}", core.socket.display());
    Server::builder()
        .add_service(LauncherServiceServer::new(RelaunchDaemon::new(core)))
        .serve(address)
        .await?;
    Ok(())
}
