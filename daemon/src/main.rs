//! A minimal local daemon for the ReLauncher v1 gRPC contract.
//!
//! This is deliberately a transport slice, not the final product host: the
//! overview and operations are in-memory, and no game process is started.
//! It exists so the Flutter shell can exercise a real socket, real protobuf
//! service stubs and a real event stream before the core is moved behind it.

#![allow(clippy::doc_lazy_continuation)]

use std::collections::HashMap;
use std::net::SocketAddr;
use std::pin::Pin;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{SystemTime, UNIX_EPOCH};

use futures_util::{Stream, StreamExt};
use tokio::sync::broadcast;
use tokio_stream::wrappers::BroadcastStream;
use tonic::{Request, Response, Status};

pub mod pb {
    tonic::include_proto!("relauncher.v1");
}

use pb::launcher_service_server::{LauncherService, LauncherServiceServer};
use pb::{
    Account, CancelOperationRequest, CancelOperationResponse, Event, Game, GetInstanceRequest,
    GetOverviewRequest, HelloRequest, HelloResponse, InstallPlan, Instance, Loader, LogLine,
    OperationFinished, PlanInstallRequest, Progress, RespondPromptRequest, RespondPromptResponse,
    Source, Stage, StartInstallRequest, StartLaunchRequest, StartOperationResponse, Step,
    WatchEventsRequest,
};

const PROTOCOL_VERSION: i32 = 1;
const SCHEMA_VERSION: i32 = 1;
const EVENT_CAPACITY: usize = 512;

#[derive(Clone)]
struct RelaunchDaemon {
    state: Arc<Mutex<State>>,
    events: broadcast::Sender<Event>,
}

struct State {
    overview: pb::Overview,
    plans: HashMap<String, InstallPlan>,
    operations: HashMap<String, Arc<AtomicBool>>,
}

struct Operation {
    id: String,
    instance_id: String,
    instance_name: String,
    game_id: String,
    sequence: AtomicU64,
    cancelled: Arc<AtomicBool>,
}

impl Operation {
    fn new(id: String, instance_id: String, instance_name: String, game_id: String) -> Arc<Self> {
        Arc::new(Self {
            id,
            instance_id,
            instance_name,
            game_id,
            sequence: AtomicU64::new(0),
            cancelled: Arc::new(AtomicBool::new(false)),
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
        let state = self
            .state
            .lock()
            .map_err(|_| Status::internal("state poisoned"))?;
        Ok(Response::new(state.overview.clone()))
    }

    async fn get_instance(
        &self,
        request: Request<GetInstanceRequest>,
    ) -> Result<Response<Instance>, Status> {
        let state = self
            .state
            .lock()
            .map_err(|_| Status::internal("state poisoned"))?;
        find_instance(&state.overview, &request.into_inner().instance_id)
            .cloned()
            .map(Response::new)
            .ok_or_else(|| Status::not_found("instance not found"))
    }

    async fn plan_install(
        &self,
        request: Request<PlanInstallRequest>,
    ) -> Result<Response<InstallPlan>, Status> {
        let instance_id = request.into_inner().instance_id;
        let mut state = self
            .state
            .lock()
            .map_err(|_| Status::internal("state poisoned"))?;
        let instance = find_instance(&state.overview, &instance_id)
            .cloned()
            .ok_or_else(|| Status::not_found("instance not found"))?;
        let plan = build_plan(&instance);
        state.plans.insert(plan.plan_id.clone(), plan.clone());
        Ok(Response::new(plan))
    }

    async fn start_install(
        &self,
        request: Request<StartInstallRequest>,
    ) -> Result<Response<StartOperationResponse>, Status> {
        let request = request.into_inner();
        let (instance, plan) = {
            let state = self
                .state
                .lock()
                .map_err(|_| Status::internal("state poisoned"))?;
            let plan = state
                .plans
                .get(&request.plan_id)
                .cloned()
                .ok_or_else(|| Status::failed_precondition("plan is stale"))?;
            if plan.instance_id != request.instance_id {
                return Err(Status::failed_precondition("plan does not match instance"));
            }
            if !request.allow_all_sources {
                for source in &plan.sources {
                    if !request
                        .allow_sources
                        .iter()
                        .any(|prefix| prefix == &source.prefix)
                    {
                        return Err(Status::permission_denied(format!(
                            "source not approved: {}",
                            source.prefix
                        )));
                    }
                }
            }
            let instance = find_instance(&state.overview, &request.instance_id)
                .cloned()
                .ok_or_else(|| Status::not_found("instance not found"))?;
            (instance, plan)
        };

        let id = format!("install:{}:{}", instance.id, now_nanos());
        let operation = Operation::new(
            id.clone(),
            instance.id.clone(),
            instance.name.clone(),
            instance.game_id.clone(),
        );
        self.register_operation(&operation);
        let daemon = self.clone();
        tokio::spawn(async move {
            tokio::time::sleep(std::time::Duration::from_millis(150)).await;
            daemon.run_install(operation, plan).await;
        });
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
        let instance = {
            let state = self
                .state
                .lock()
                .map_err(|_| Status::internal("state poisoned"))?;
            find_instance(&state.overview, &request.instance_id)
                .cloned()
                .ok_or_else(|| Status::not_found("instance not found"))?
        };
        if !instance.installed {
            return Err(Status::failed_precondition("instance is not installed"));
        }
        let id = format!("launch:{}:{}", instance.id, now_nanos());
        let operation = Operation::new(
            id.clone(),
            instance.id.clone(),
            instance.name.clone(),
            instance.game_id.clone(),
        );
        self.register_operation(&operation);
        let daemon = self.clone();
        tokio::spawn(async move {
            tokio::time::sleep(std::time::Duration::from_millis(150)).await;
            daemon.run_launch(operation).await;
        });
        Ok(Response::new(StartOperationResponse { operation_id: id }))
    }

    async fn cancel_operation(
        &self,
        request: Request<CancelOperationRequest>,
    ) -> Result<Response<CancelOperationResponse>, Status> {
        let id = request.into_inner().operation_id;
        let accepted = self
            .state
            .lock()
            .map_err(|_| Status::internal("state poisoned"))?
            .operations
            .get(&id)
            .map(|cancelled| {
                cancelled.store(true, Ordering::Relaxed);
                true
            })
            .unwrap_or(false);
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
    fn new() -> Self {
        let (events, _) = broadcast::channel(EVENT_CAPACITY);
        Self {
            state: Arc::new(Mutex::new(State {
                overview: seed_overview(),
                plans: HashMap::new(),
                operations: HashMap::new(),
            })),
            events,
        }
    }

    fn register_operation(&self, operation: &Operation) {
        if let Ok(mut state) = self.state.lock() {
            state
                .operations
                .insert(operation.id.clone(), operation.cancelled.clone());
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

    async fn run_install(&self, operation: Arc<Operation>, plan: InstallPlan) {
        let total_ticks = 32_i64;
        let total_bytes = plan.network_bytes.max(0);
        self.emit(Event {
            operation_id: operation.id.clone(),
            sequence: operation.next_sequence(),
            occurred_at_ms: now_ms(),
            kind: Some(pb::event::Kind::Log(LogLine {
                level: "info".into(),
                message: format!("Preparing {}", operation.instance_name),
            })),
        });
        for tick in 1..=total_ticks {
            if operation.cancelled.load(Ordering::Relaxed) {
                self.emit_finished(&operation, "cancelled", "Cancelled by the person.", None);
                self.finish_operation(&operation.id);
                return;
            }
            let fraction = tick as f64 / total_ticks as f64;
            let stage = if fraction < 0.62 {
                ("download", "Downloading game files")
            } else if fraction < 0.86 {
                ("verify", "Verifying content")
            } else if fraction < 0.97 {
                ("materialize", "Materializing instance")
            } else {
                ("seal", "Sealing install")
            };
            self.emit(Event {
                operation_id: operation.id.clone(),
                sequence: operation.next_sequence(),
                occurred_at_ms: now_ms(),
                kind: Some(pb::event::Kind::Progress(Progress {
                    stage_key: stage.0.into(),
                    stage: stage.1.into(),
                    fraction,
                    completed_files: (4200.0 * fraction) as i64,
                    total_files: 4200,
                    completed_bytes: (total_bytes as f64 * fraction) as i64,
                    total_bytes,
                    current_item: if fraction < 0.62 {
                        format!("assets/objects/{tick:02}")
                    } else {
                        String::new()
                    },
                })),
            });
            if tick < total_ticks {
                tokio::time::sleep(std::time::Duration::from_millis(120)).await;
            }
        }
        if let Ok(mut state) = self.state.lock() {
            if let Some(instance) = find_instance_mut(&mut state.overview, &operation.instance_id) {
                instance.installed = true;
                instance.pending_install = false;
            }
            if let Some(game) = state
                .overview
                .games
                .iter_mut()
                .find(|game| game.id == operation.game_id)
            {
                game.ready = true;
                game.summary = format!("Ready to launch {}", operation.instance_name);
                game.next = format!("Launch {}", operation.instance_name);
            }
        }
        self.emit_finished(&operation, "succeeded", "", Some(0));
        self.finish_operation(&operation.id);
    }

    async fn run_launch(&self, operation: Arc<Operation>) {
        for (level, message) in [
            ("info", "Resolving Java runtime"),
            ("info", "Assembling classpath"),
            ("info", "Waiting for the game process"),
        ] {
            if operation.cancelled.load(Ordering::Relaxed) {
                self.emit_finished(&operation, "cancelled", "Cancelled by the person.", None);
                self.finish_operation(&operation.id);
                return;
            }
            self.emit(Event {
                operation_id: operation.id.clone(),
                sequence: operation.next_sequence(),
                occurred_at_ms: now_ms(),
                kind: Some(pb::event::Kind::Log(LogLine {
                    level: level.into(),
                    message: message.into(),
                })),
            });
            tokio::time::sleep(std::time::Duration::from_millis(350)).await;
        }
        self.emit(Event {
            operation_id: operation.id.clone(),
            sequence: operation.next_sequence(),
            occurred_at_ms: now_ms(),
            kind: Some(pb::event::Kind::Log(LogLine {
                level: "info".into(),
                message: "Game exited cleanly (exit code 0).".into(),
            })),
        });
        self.emit_finished(&operation, "succeeded", "", Some(0));
        self.finish_operation(&operation.id);
    }

    fn emit_finished(
        &self,
        operation: &Operation,
        status: &str,
        error: &str,
        exit_code: Option<i64>,
    ) {
        self.emit(Event {
            operation_id: operation.id.clone(),
            sequence: operation.next_sequence(),
            occurred_at_ms: now_ms(),
            kind: Some(pb::event::Kind::Finished(OperationFinished {
                status: status.into(),
                error: error.into(),
                exit_code: exit_code.unwrap_or(0),
            })),
        });
    }
}

fn find_instance<'a>(overview: &'a pb::Overview, id: &str) -> Option<&'a Instance> {
    overview
        .games
        .iter()
        .flat_map(|game| game.instances.iter())
        .find(|instance| instance.id == id)
}

fn find_instance_mut<'a>(overview: &'a mut pb::Overview, id: &str) -> Option<&'a mut Instance> {
    overview
        .games
        .iter_mut()
        .flat_map(|game| game.instances.iter_mut())
        .find(|instance| instance.id == id)
}

fn build_plan(instance: &Instance) -> InstallPlan {
    let bytes = if instance.game_version == "1.20.1" {
        428_000_000
    } else {
        608_155_425
    };
    let mut sources = vec![
        Source {
            kind: "net".into(),
            prefix: "https://piston-meta.mojang.com/".into(),
            purpose: "Minecraft version manifest".into(),
        },
        Source {
            kind: "net".into(),
            prefix: "https://piston-data.mojang.com/".into(),
            purpose: "Client and asset index".into(),
        },
        Source {
            kind: "net".into(),
            prefix: "https://libraries.minecraft.net/".into(),
            purpose: "Libraries and natives".into(),
        },
        Source {
            kind: "net".into(),
            prefix: "https://resources.download.minecraft.net/".into(),
            purpose: "Assets".into(),
        },
    ];
    if let Some(loader) = &instance.loader {
        if !loader.name.is_empty() {
            sources.push(Source {
                kind: "net".into(),
                prefix: "https://maven.fabricmc.net/".into(),
                purpose: format!("{} loader", loader.name),
            });
        }
    }
    InstallPlan {
        plan_id: format!("plan-{}-{}", instance.id, now_nanos()),
        instance_id: instance.id.clone(),
        network_bytes: bytes,
        sources,
        stages: vec![
            Stage {
                stage: 1,
                steps: 7,
                payload_bytes: 120_000_000,
                irreversible: false,
                consent: "download".into(),
                refusal_codes: vec![],
            },
            Stage {
                stage: 2,
                steps: 3,
                payload_bytes: 240_000_000,
                irreversible: false,
                consent: "verify".into(),
                refusal_codes: vec![],
            },
            Stage {
                stage: 3,
                steps: 2,
                payload_bytes: 0,
                irreversible: false,
                consent: "materialize".into(),
                refusal_codes: vec![],
            },
        ],
    }
}

fn seed_overview() -> pb::Overview {
    let survival = Instance {
        id: "survival".into(),
        name: "Survival".into(),
        game_id: "eco:minecraft".into(),
        game_version: "1.21.1".into(),
        loader: Some(Loader::default()),
        selected: true,
        installed: true,
        pending_install: false,
        account_id: "offline:steve".into(),
    };
    let fabric_lab = Instance {
        id: "fabric-lab".into(),
        name: "Fabric Lab".into(),
        game_id: "eco:minecraft".into(),
        game_version: "1.20.1".into(),
        loader: Some(Loader {
            uid: "net.fabricmc.fabric-loader".into(),
            name: "Fabric".into(),
            version: "0.16.10".into(),
        }),
        selected: false,
        installed: false,
        pending_install: false,
        account_id: "offline:steve".into(),
    };
    pb::Overview {
        schema_version: SCHEMA_VERSION,
        selected_account_id: "offline:steve".into(),
        accounts: vec![Account {
            id: "offline:steve".into(),
            provider: "offline".into(),
            username: "Steve".into(),
            offline: true,
            selected: true,
        }],
        games: vec![
            Game {
                id: "eco:minecraft".into(),
                name: "Minecraft".into(),
                ready: true,
                summary: "Ready to play Survival".into(),
                next: "Launch Survival".into(),
                steps: vec![
                    Step {
                        label: "Account".into(),
                        done: true,
                        command: String::new(),
                    },
                    Step {
                        label: "Instance".into(),
                        done: true,
                        command: String::new(),
                    },
                    Step {
                        label: "Installed".into(),
                        done: true,
                        command: String::new(),
                    },
                    Step {
                        label: "Ready to play".into(),
                        done: true,
                        command: String::new(),
                    },
                ],
                selected_account_id: "offline:steve".into(),
                selected_instance_id: "survival".into(),
                instances: vec![survival, fabric_lab],
            },
            Game {
                id: "eco:sunrise".into(),
                name: "Sunrise".into(),
                ready: false,
                summary: "No build installed".into(),
                next: "Install a build".into(),
                steps: vec![Step {
                    label: "Build installed".into(),
                    done: false,
                    command: "Download the game".into(),
                }],
                selected_account_id: String::new(),
                selected_instance_id: String::new(),
                instances: vec![],
            },
        ],
    }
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
    println!("relaunchd listening on http://{address}");
    println!("protocol v{PROTOCOL_VERSION}, schema v{SCHEMA_VERSION}");
    Server::builder()
        .add_service(LauncherServiceServer::new(RelaunchDaemon::new()))
        .serve(address)
        .await?;
    Ok(())
}

use tonic::transport::Server;
