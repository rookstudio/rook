use std::os::unix::fs::PermissionsExt;
use std::path::{Path, PathBuf};

use futures_util::StreamExt;
use serde_json::{json, Value};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::net::UnixListener;

use super::*;
use crate::backend::{read_line_bounded, socket_path, Backend, MAX_FRAME_BYTES};

fn temp_dir(label: &str) -> PathBuf {
    let dir = std::env::temp_dir().join(format!(
        "rookd-test-{label}-{}-{}",
        std::process::id(),
        now_nanos()
    ));
    std::fs::create_dir_all(&dir).unwrap();
    dir
}

fn write_script(dir: &Path, name: &str, body: &str) -> PathBuf {
    let path = dir.join(name);
    let mut file = std::fs::File::create(&path).unwrap();
    file.write_all(body.as_bytes()).unwrap();
    let mut permissions = file.metadata().unwrap().permissions();
    permissions.set_mode(0o755);
    std::fs::set_permissions(&path, permissions).unwrap();
    path
}

/// Serves exactly one real connection: a readiness probe (which disconnects without a line) is
/// skipped, the next connection's request is captured, and the scripted frames are written back.
async fn fake_core(dir: &Path, frames: Vec<Value>) -> (PathBuf, tokio::task::JoinHandle<Value>) {
    let socket = dir.join("daemon.sock");
    let listener = UnixListener::bind(&socket).unwrap();
    let handle = tokio::spawn(async move {
        loop {
            let (stream, _) = listener.accept().await.unwrap();
            let (read, mut write) = stream.into_split();
            let mut reader = BufReader::new(read);
            let mut line = String::new();
            if reader.read_line(&mut line).await.unwrap() == 0 {
                continue;
            }
            let request: Value = serde_json::from_str(line.trim_end()).unwrap();
            for frame in frames {
                write.write_all(frame.to_string().as_bytes()).await.unwrap();
                write.write_all(b"\n").await.unwrap();
            }
            write.flush().await.unwrap();
            return request;
        }
    });
    (socket, handle)
}

#[tokio::test]
async fn an_endless_backend_line_is_refused_before_it_is_buffered() {
    let (mut client, server) = tokio::io::duplex(64);
    let writer = tokio::spawn(async move {
        let block = vec![b'a'; 1024];
        while client.write_all(&block).await.is_ok() {}
    });
    let mut reader = BufReader::new(server);
    let error = read_line_bounded(&mut reader, MAX_FRAME_BYTES)
        .await
        .expect_err("a frame larger than the cap must fail closed");
    writer.abort();
    assert_eq!(error.kind(), std::io::ErrorKind::InvalidData);
    assert!(
        error.to_string().contains("frame exceeds"),
        "unexpected error: {error}"
    );
}

#[tokio::test]
async fn a_frame_exactly_at_the_bound_is_accepted_and_one_byte_over_is_refused() {
    const LIMIT: usize = 4096;
    let (mut client, server) = tokio::io::duplex(64);
    let writer = tokio::spawn(async move {
        client.write_all(&vec![b'a'; LIMIT - 1]).await.unwrap();
        client.write_all(b"\n").await.unwrap();
        client.flush().await.unwrap();
    });
    let mut reader = BufReader::new(server);
    let line = read_line_bounded(&mut reader, LIMIT)
        .await
        .expect("exactly the bound must fit")
        .expect("one line");
    writer.await.unwrap();
    assert_eq!(line.trim_end_matches('\n').len(), LIMIT - 1);

    let (mut client, server) = tokio::io::duplex(64);
    let writer = tokio::spawn(async move {
        client.write_all(&vec![b'a'; LIMIT]).await.unwrap();
        let _ = client.write_all(b"\n").await;
    });
    let mut reader = BufReader::new(server);
    let error = read_line_bounded(&mut reader, LIMIT)
        .await
        .expect_err("one byte over the bound must fail closed");
    writer.abort();
    assert_eq!(error.kind(), std::io::ErrorKind::InvalidData);
}

#[tokio::test]
async fn a_frame_at_the_producer_cap_with_worst_case_escaping_is_accepted() {
    // The core retains 4 MiB of command stdout and its default JSON encoder writes `<` as the
    // six-byte escape `\u003C`, so one legitimate capture can reach 24 MiB on the wire. The old
    // 16 MiB cap refused that successful result as UNAVAILABLE; MAX_FRAME_BYTES must accept it.
    let escaped = "\\u003C".repeat(4 * 1024 * 1024);
    let payload_len = escaped.len();
    assert!(
        payload_len > 16 << 20,
        "the old 16 MiB bound must be too small for this payload"
    );
    let (mut client, server) = tokio::io::duplex(256 * 1024);
    let writer = tokio::spawn(async move {
        client.write_all(escaped.as_bytes()).await.unwrap();
        client.write_all(b"\n").await.unwrap();
        client.flush().await.unwrap();
    });
    let mut reader = BufReader::new(server);
    let line = read_line_bounded(&mut reader, MAX_FRAME_BYTES)
        .await
        .expect("a legitimate worst-case capture must not be refused")
        .expect("one line");
    writer.await.unwrap();
    assert_eq!(line.trim_end_matches('\n').len(), payload_len);
}

#[tokio::test]
async fn a_large_but_legitimate_result_frame_is_accepted() {
    let (mut client, server) = tokio::io::duplex(64 * 1024);
    let payload = 2 * 1024 * 1024;
    let writer = tokio::spawn(async move {
        client.write_all(&vec![b'a'; payload]).await.unwrap();
        client.write_all(b"\n").await.unwrap();
        client.flush().await.unwrap();
    });
    let mut reader = BufReader::new(server);
    let result = read_line_bounded(&mut reader, MAX_FRAME_BYTES).await;
    writer.await.unwrap();
    let line = result.expect("a result under the bound must parse").expect("one line");
    assert_eq!(line.trim_end().len(), payload);
}

fn backend_for(socket: PathBuf) -> Backend {
    Backend::at(
        socket,
        PathBuf::from("/bin/true"),
        Duration::from_millis(50),
    )
}

fn daemon_for(socket: PathBuf) -> RookDaemon {
    RookDaemon {
        backend: backend_for(socket),
    }
}

#[test]
fn validate_command_rejects_global_flags_and_missing_commands() {
    assert!(validate_command(&[]).is_err());
    assert!(validate_command(&["--json".into()]).is_err());
    assert!(validate_command(&["list".into(), "--json".into()]).is_err());
    assert!(validate_command(&["list".into(), "--no-color".into()]).is_err());
    let long = "x".repeat(4097);
    assert!(validate_command(std::slice::from_ref(&long)).is_err());
    assert!(validate_command(&["list".into(), long]).is_err());
    let many = (0..129).map(|_| "a".to_string()).collect::<Vec<_>>();
    assert!(validate_command(&many).is_err());
    assert!(validate_command(&["list".into()]).is_ok());
}

#[test]
fn socket_resolution_matches_product_paths() {
    assert_eq!(
        socket_path(
            Some("/custom/core.sock".into()),
            Some("/run/user/1".into()),
            Some("/data".into()),
            Some("/home/u".into()),
            None,
        ),
        PathBuf::from("/custom/core.sock")
    );
    assert_eq!(
        socket_path(
            None,
            Some("/run/user/1".into()),
            Some("/data".into()),
            Some("/home/u".into()),
            None,
        ),
        PathBuf::from("/run/user/1/rook/daemon.sock")
    );
    assert_eq!(
        socket_path(
            None,
            None,
            Some("/data".into()),
            Some("/home/u".into()),
            None,
        ),
        PathBuf::from("/data/rook/run/daemon.sock")
    );
    assert_eq!(
        socket_path(None, None, None, Some("/home/u".into()), None,),
        PathBuf::from("/home/u/.local/share/rook/run/daemon.sock")
    );
    // A profile owns its runtime root even when ambient XDG/socket overrides exist.
    assert_eq!(
        socket_path(
            Some("/custom/core.sock".into()),
            Some("/run/user/1".into()),
            Some("/data".into()),
            Some("/home/u".into()),
            Some("/profiles/dev".into()),
        ),
        PathBuf::from("/profiles/dev/run/rook/daemon.sock")
    );
    // A relative XDG value is ignored, exactly as ProductPaths ignores it.
    assert_eq!(
        socket_path(
            None,
            Some("relative".into()),
            Some("relative".into()),
            Some("/home/u".into()),
            None,
        ),
        PathBuf::from("/home/u/.local/share/rook/run/daemon.sock")
    );
}

#[test]
fn token_auth_rejects_missing_wrong_and_accepts_the_run_token() {
    let auth = TokenAuth {
        token: "0".repeat(TOKEN_BYTES * 2),
    };

    let missing = auth
        .authorize(&Request::new(()))
        .expect_err("a request without the token must be rejected");
    assert_eq!(missing.code(), tonic::Code::Unauthenticated);

    let mut wrong = Request::new(());
    wrong.metadata_mut().insert(
        TOKEN_METADATA_KEY,
        "f".repeat(TOKEN_BYTES * 2).parse().unwrap(),
    );
    let rejected = auth
        .authorize(&wrong)
        .expect_err("a wrong token must be rejected");
    assert_eq!(rejected.code(), tonic::Code::Unauthenticated);

    let mut accepted = Request::new(());
    accepted
        .metadata_mut()
        .insert(TOKEN_METADATA_KEY, auth.token.parse().unwrap());
    assert!(auth.authorize(&accepted).is_ok());

    assert!(constant_time_eq(b"same", b"same"));
    assert!(!constant_time_eq(b"same", b"samf"));
    assert!(!constant_time_eq(b"short", b"longer"));
}

#[test]
fn the_token_file_is_private_and_regenerated_on_every_start() {
    let dir = temp_dir("token-file");
    let path = dir.join("rook/daemon.token");
    let first = TokenAuth::create_at(&path).expect("first token");
    assert_eq!(first.token.len(), TOKEN_BYTES * 2);
    assert!(first
        .token
        .bytes()
        .all(|byte| byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte)));
    assert_eq!(
        std::fs::metadata(&path).unwrap().permissions().mode() & 0o777,
        0o600
    );
    assert_eq!(
        std::fs::metadata(path.parent().unwrap())
            .unwrap()
            .permissions()
            .mode()
            & 0o777,
        0o700
    );
    assert_eq!(std::fs::read_to_string(&path).unwrap(), first.token);

    let second = TokenAuth::create_at(&path).expect("second token");
    assert_ne!(first.token, second.token);
    assert_eq!(std::fs::read_to_string(&path).unwrap(), second.token);
    let _ = std::fs::remove_dir_all(dir);
}

#[test]
fn the_token_file_does_not_follow_a_symlink() {
    let dir = temp_dir("token-symlink");
    let parent = dir.join("rook");
    std::fs::create_dir_all(&parent).unwrap();
    let victim = dir.join("victim");
    std::fs::write(&victim, "keep").unwrap();
    let path = parent.join("daemon.token");
    std::os::unix::fs::symlink(&victim, &path).unwrap();

    let auth = TokenAuth::create_at(&path).expect("token");

    assert_eq!(std::fs::read_to_string(&victim).unwrap(), "keep");
    let metadata = std::fs::metadata(&path).unwrap();
    assert!(metadata.file_type().is_file());
    assert_eq!(metadata.permissions().mode() & 0o777, 0o600);
    assert_eq!(std::fs::read_to_string(&path).unwrap(), auth.token);
    let _ = std::fs::remove_dir_all(dir);
}

#[test]
fn listen_accepts_port_listen_and_rejects_conflicts() {
    assert_eq!(
        listen_address(&["--port".into(), "0".into()]).unwrap(),
        "127.0.0.1:0"
    );
    assert_eq!(
        listen_address(&["--port=5001".into()]).unwrap(),
        "127.0.0.1:5001"
    );
    assert_eq!(
        listen_address(&["--listen".into(), "127.0.0.1:5002".into()]).unwrap(),
        "127.0.0.1:5002"
    );
    assert!(listen_address(&[
        "--listen".into(),
        "127.0.0.1:5003".into(),
        "--port".into(),
        "5004".into(),
    ])
    .is_err());
    assert!(listen_address(&["--port".into()]).is_err());
    assert!(listen_address(&["--port".into(), "70000".into()]).is_err());
    assert!(listen_address(&["--port=not-a-port".into()]).is_err());
}

#[test]
fn the_daemon_refuses_a_non_loopback_listen_address() {
    assert!(loopback_address("127.0.0.1:0").is_ok());
    assert!(loopback_address("[::1]:0").is_ok());
    assert!(loopback_address("0.0.0.0:47654").is_err());
    assert!(loopback_address("[::]:47654").is_err());
    assert!(loopback_address("192.0.2.1:47654").is_err());
    assert!(loopback_address("not-an-address").is_err());
}

#[test]
fn the_pid_file_sits_next_to_the_token_and_is_removed_on_drop() {
    let dir = temp_dir("pid-file");
    let token_path = dir.join("rook/daemon.token");
    let pid_path = pid_path_for(&token_path);
    assert_eq!(pid_path, dir.join("rook/rookd.pid"));

    let pid = PidFile::create(&pid_path).expect("pid file");
    assert_eq!(
        std::fs::read_to_string(&pid_path).unwrap(),
        format!("{}\n", std::process::id())
    );
    assert_eq!(
        std::fs::metadata(&pid_path).unwrap().permissions().mode() & 0o777,
        0o600
    );
    drop(pid);
    assert!(!pid_path.exists());
    let _ = std::fs::remove_dir_all(dir);
}

#[test]
fn timestamps_are_positive_and_do_not_run_backwards() {
    let first = now_ms();
    std::thread::sleep(Duration::from_millis(2));
    let second = now_ms();
    assert!(first > 0);
    assert!(second >= first);
    assert!(now_nanos() > 0);
}

#[tokio::test]
async fn hello_rejects_a_protocol_mismatch_naming_both_versions() {
    let daemon = daemon_for(PathBuf::from("/nonexistent/daemon.sock"));
    let error = daemon
        .hello(Request::new(HelloRequest {
            protocol_version: PROTOCOL_VERSION + 1,
            app_version: "surface-1".into(),
        }))
        .await
        .expect_err("a newer protocol must be refused");
    assert_eq!(error.code(), tonic::Code::FailedPrecondition);
    assert!(error.message().contains(&format!("v{PROTOCOL_VERSION}")));
    assert!(error
        .message()
        .contains(&format!("v{}", PROTOCOL_VERSION + 1)));

    let response = daemon
        .hello(Request::new(HelloRequest {
            protocol_version: PROTOCOL_VERSION,
            app_version: "surface-1".into(),
        }))
        .await
        .expect("the matching protocol must be accepted")
        .into_inner();
    assert_eq!(response.protocol_version, PROTOCOL_VERSION);
    assert_eq!(response.schema_version, SCHEMA_VERSION);
}

#[tokio::test]
async fn run_command_forwards_the_argv_and_returns_the_parsed_result() {
    let dir = temp_dir("run-command");
    let (socket, server) = fake_core(
        &dir,
        vec![json!({
            "type": "result",
            "command": {
                "succeeded": true,
                "fields": [{"label": "Instance", "value": "main"}],
                "payloadJson": "{\"id\":\"main\"}",
                "dataJson": "{\"succeeded\":true}",
                "error": "",
                "exitCode": 0,
            }
        })],
    )
    .await;
    let daemon = daemon_for(socket);

    let result = daemon
        .run_command(Request::new(RunCommandRequest {
            argv: vec!["instance".into(), "list".into()],
        }))
        .await
        .expect("the command should succeed")
        .into_inner();

    assert!(result.succeeded);
    assert_eq!(result.fields[0].label, "Instance");
    assert_eq!(result.fields[0].value, "main");
    assert_eq!(result.payload_json, "{\"id\":\"main\"}");
    assert_eq!(result.exit_code, 0);
    let request = server.await.unwrap();
    assert_eq!(request["op"], "command");
    assert_eq!(request["argv"], json!(["instance", "list"]));
    assert_eq!(request["wait"], true);
    assert_eq!(request["machineReadable"], true);
    assert_eq!(request["promptStream"], false);
    assert_eq!(request["timeoutSeconds"], 180);
    let _ = std::fs::remove_dir_all(dir);
}

#[tokio::test]
async fn run_command_maps_backend_error_codes_to_transport_statuses() {
    let dir = temp_dir("run-command-error");
    let (socket, _server) = fake_core(
        &dir,
        vec![json!({
            "type": "error",
            "code": "deadline-exceeded",
            "message": "the launcher core did not answer in time",
        })],
    )
    .await;
    let daemon = daemon_for(socket);

    let error = daemon
        .run_command(Request::new(RunCommandRequest {
            argv: vec!["slow".into()],
        }))
        .await
        .expect_err("the backend refusal must travel as a status");

    assert_eq!(error.code(), tonic::Code::DeadlineExceeded);
    assert!(error.message().contains("did not answer"));
    let _ = std::fs::remove_dir_all(dir);
}

#[tokio::test]
async fn start_command_returns_the_acknowledged_operation_id() {
    let dir = temp_dir("start-command");
    let (socket, server) = fake_core(&dir, vec![json!({"type": "ack"})]).await;
    let daemon = daemon_for(socket);

    let response = daemon
        .start_command(Request::new(StartCommandRequest {
            argv: vec!["account".into(), "sign-in".into()],
        }))
        .await
        .expect("the command should be acknowledged")
        .into_inner();

    assert!(response.operation_id.starts_with("command-"));
    assert!(response.operation_id.contains("account-sign-in"));
    let request = server.await.unwrap();
    assert_eq!(request["op"], "command");
    assert_eq!(request["operationId"], response.operation_id);
    assert_eq!(request["argv"], json!(["account", "sign-in"]));
    assert_eq!(request["wait"], false);
    assert_eq!(request["promptStream"], true);
    assert_eq!(request["timeoutSeconds"], 1800);
    let _ = std::fs::remove_dir_all(dir);
}

#[tokio::test]
async fn start_command_maps_the_live_session_cap() {
    let dir = temp_dir("start-command-cap");
    let (socket, _server) = fake_core(
        &dir,
        vec![json!({
            "type": "error",
            "code": "resource-exhausted",
            "message": "the daemon allows at most 8 live operations",
        })],
    )
    .await;
    let daemon = daemon_for(socket);

    let error = daemon
        .start_command(Request::new(StartCommandRequest {
            argv: vec!["slow".into()],
        }))
        .await
        .expect_err("the ninth live session must be refused");

    assert_eq!(error.code(), tonic::Code::ResourceExhausted);
    assert!(error.message().contains("at most 8"));
    let _ = std::fs::remove_dir_all(dir);
}

#[tokio::test]
async fn list_operations_maps_the_merged_ledger() {
    let dir = temp_dir("list-operations");
    let (socket, server) = fake_core(
        &dir,
        vec![json!({
            "type": "ops",
            "ops": [
                {
                    "operationId": "instance:install:main",
                    "title": "Install instance",
                    "status": "running",
                    "fraction": 0.4,
                    "stage": "download",
                    "startedAtUnixMs": 1_000,
                    "completedAtUnixMs": 0,
                    "lastSequence": 4,
                },
                {
                    "operationId": "command-7-x",
                    "title": "rl doctor",
                    "status": "succeeded",
                    "fraction": 1,
                    "stage": null,
                    "startedAtUnixMs": 2_000,
                    "completedAtUnixMs": 2_500,
                    "lastSequence": 9,
                }
            ]
        })],
    )
    .await;
    let daemon = daemon_for(socket);

    let list = daemon
        .list_operations(Request::new(ListOperationsRequest {}))
        .await
        .expect("the list should answer")
        .into_inner();

    assert_eq!(list.operations.len(), 2);
    assert_eq!(list.operations[0].operation_id, "instance:install:main");
    assert_eq!(list.operations[0].label, "Install instance");
    assert_eq!(list.operations[0].status, "running");
    assert_eq!(list.operations[0].started_at_ms, 1_000);
    assert_eq!(list.operations[0].finished_at_ms, 0);
    assert_eq!(list.operations[0].last_sequence, 4);
    assert_eq!(list.operations[1].operation_id, "command-7-x");
    assert_eq!(list.operations[1].finished_at_ms, 2_500);
    assert_eq!(list.operations[1].last_sequence, 9);
    assert_eq!(server.await.unwrap()["op"], "list");
    let _ = std::fs::remove_dir_all(dir);
}

#[tokio::test]
async fn watch_events_replays_after_sequence_and_maps_every_frame_kind() {
    let dir = temp_dir("watch-events");
    let (socket, server) = fake_core(
        &dir,
        vec![
            json!({"type": "ack", "operationId": "op-1"}),
            json!({"type": "log", "sequence": 8, "level": "info", "message": "Running rl doctor"}),
            json!({
                "type": "progress",
                "sequence": 9,
                "progress": {
                    "operationId": "op-1",
                    "status": "Running",
                    "stageKey": "download",
                    "stage": "Downloading",
                    "fraction": 0.25,
                    "completedFiles": 1,
                    "totalFiles": 4,
                    "completedBytes": 10,
                    "totalBytes": 40,
                    "currentItem": "file.jar",
                }
            }),
            json!({
                "type": "progress",
                "sequence": 10,
                "commandProgress": {
                    "stageKey": "verify",
                    "stage": "Verifying",
                    "fraction": 0.5,
                    "completedFiles": 2,
                    "totalFiles": 4,
                    "completedBytes": 20,
                    "totalBytes": 40,
                    "currentItem": "",
                }
            }),
            json!({
                "type": "prompt",
                "sequence": 11,
                "prompt": {
                    "promptId": "p1",
                    "kind": "ask",
                    "label": "Name",
                    "defaultText": "Steve",
                    "defaultConfirmed": false,
                    "options": [],
                    "defaultIndex": 0,
                    "lines": ["Choose a name"],
                    "requiresAnswer": true,
                }
            }),
            json!({
                "type": "result",
                "sequence": 12,
                "command": {
                    "succeeded": true,
                    "fields": [{"label": "Instance", "value": "main"}],
                    "payloadJson": "{\"id\":\"main\"}",
                    "dataJson": "{\"succeeded\":true}",
                    "error": "",
                    "exitCode": 0,
                }
            }),
            json!({
                "type": "finished",
                "sequence": 13,
                "status": "succeeded",
                "error": "",
                "exitCode": 0,
            }),
        ],
    )
    .await;
    let daemon = daemon_for(socket);

    let response = daemon
        .watch_events(Request::new(WatchEventsRequest {
            operation_id: "op-1".into(),
            after_sequence: 7,
        }))
        .await
        .expect("a known operation should subscribe");
    let mut stream = response.into_inner();
    let mut events = Vec::new();
    while let Some(event) = stream.next().await {
        events.push(event.expect("every frame should map"));
    }

    assert_eq!(
        events
            .iter()
            .map(|event| event.sequence)
            .collect::<Vec<_>>(),
        vec![8, 9, 10, 11, 12, 13]
    );
    match &events[0].kind {
        Some(pb::event::Kind::Log(line)) => assert_eq!(line.message, "Running rl doctor"),
        _ => panic!("log expected"),
    }
    match &events[1].kind {
        Some(pb::event::Kind::Progress(progress)) => {
            assert_eq!(progress.stage, "Downloading");
            assert_eq!(progress.fraction, 0.25);
            assert_eq!(progress.total_files, 4);
        }
        _ => panic!("kernel progress expected"),
    }
    match &events[2].kind {
        Some(pb::event::Kind::Progress(progress)) => {
            assert_eq!(progress.stage, "Verifying");
        }
        _ => panic!("command progress expected"),
    }
    match &events[3].kind {
        Some(pb::event::Kind::Prompt(prompt)) => {
            assert_eq!(prompt.prompt_id, "p1");
            assert_eq!(prompt.label, "Name");
            assert!(prompt.requires_answer);
        }
        _ => panic!("prompt expected"),
    }
    match &events[4].kind {
        Some(pb::event::Kind::Command(result)) => {
            assert!(result.succeeded);
            assert_eq!(result.fields[0].value, "main");
        }
        _ => panic!("command result expected"),
    }
    match &events[5].kind {
        Some(pb::event::Kind::Finished(finished)) => {
            assert_eq!(finished.status, "succeeded");
        }
        _ => panic!("finished expected"),
    }
    let request = server.await.unwrap();
    assert_eq!(request["op"], "watch");
    assert_eq!(request["id"], "op-1");
    assert_eq!(request["afterSequence"], 7);
    let _ = std::fs::remove_dir_all(dir);
}

#[tokio::test]
async fn watch_events_of_an_unknown_operation_is_not_found() {
    let dir = temp_dir("watch-unknown");
    let (socket, _server) = fake_core(
        &dir,
        vec![json!({
            "type": "error",
            "code": "not-found",
            "message": "unknown operation 'ghost'",
        })],
    )
    .await;
    let daemon = daemon_for(socket);

    let error = match daemon
        .watch_events(Request::new(WatchEventsRequest {
            operation_id: "ghost".into(),
            after_sequence: 0,
        }))
        .await
    {
        Ok(_) => panic!("an unknown operation must be refused before streaming"),
        Err(status) => status,
    };

    assert_eq!(error.code(), tonic::Code::NotFound);
    assert!(error.message().contains("ghost"));
    let _ = std::fs::remove_dir_all(dir);
}

#[tokio::test]
async fn cancel_operation_forwards_the_decision() {
    let accepted_dir = temp_dir("cancel-yes");
    let (accepted_socket, accepted_server) =
        fake_core(&accepted_dir, vec![json!({"type": "ack"})]).await;
    let accepted = daemon_for(accepted_socket)
        .cancel_operation(Request::new(CancelOperationRequest {
            operation_id: "command-1".into(),
        }))
        .await
        .expect("an ack is not an error")
        .into_inner();
    assert!(accepted.accepted);
    let request = accepted_server.await.unwrap();
    assert_eq!(request["op"], "cancel");
    assert_eq!(request["id"], "command-1");
    let _ = std::fs::remove_dir_all(accepted_dir);

    let refused_dir = temp_dir("cancel-no");
    let (refused_socket, _refused_server) = fake_core(
        &refused_dir,
        vec![json!({"type": "error", "message": "no such operation"})],
    )
    .await;
    let refused = daemon_for(refused_socket)
        .cancel_operation(Request::new(CancelOperationRequest {
            operation_id: "ghost".into(),
        }))
        .await
        .expect("a refusal is a decision, not a transport failure")
        .into_inner();
    assert!(!refused.accepted);
    let _ = std::fs::remove_dir_all(refused_dir);
}

#[tokio::test]
async fn answer_prompt_forwards_the_answer_and_refuses_stale_ids() {
    let accepted_dir = temp_dir("answer-yes");
    let (accepted_socket, accepted_server) = fake_core(
        &accepted_dir,
        vec![json!({"type": "ack", "accepted": true})],
    )
    .await;
    let accepted = daemon_for(accepted_socket)
        .answer_prompt(Request::new(AnswerPromptRequest {
            operation_id: "command-1".into(),
            prompt_id: "p1".into(),
            confirmed: true,
            text: "Steve".into(),
            selected_index: 2,
            has_selection: true,
        }))
        .await
        .expect("a matching prompt is accepted")
        .into_inner();
    assert!(accepted.accepted);
    let request = accepted_server.await.unwrap();
    assert_eq!(request["op"], "answer");
    assert_eq!(request["id"], "command-1");
    assert_eq!(request["promptId"], "p1");
    assert_eq!(request["confirmed"], true);
    assert_eq!(request["text"], "Steve");
    assert_eq!(request["hasSelection"], true);
    assert_eq!(request["selectedIndex"], 2);
    let _ = std::fs::remove_dir_all(accepted_dir);

    let stale_dir = temp_dir("answer-stale");
    let (stale_socket, _stale_server) =
        fake_core(&stale_dir, vec![json!({"type": "ack", "accepted": false})]).await;
    let stale = daemon_for(stale_socket)
        .answer_prompt(Request::new(AnswerPromptRequest {
            operation_id: "command-1".into(),
            prompt_id: "other".into(),
            confirmed: false,
            text: "wrong".into(),
            selected_index: 0,
            has_selection: false,
        }))
        .await
        .expect("a stale id is a refusal")
        .into_inner();
    assert!(!stale.accepted);
    let _ = std::fs::remove_dir_all(stale_dir);

    let unknown_dir = temp_dir("answer-unknown");
    let (unknown_socket, _unknown_server) = fake_core(
        &unknown_dir,
        vec![json!({
            "type": "error",
            "code": "not-found",
            "message": "unknown operation 'ghost'",
        })],
    )
    .await;
    let error = daemon_for(unknown_socket)
        .answer_prompt(Request::new(AnswerPromptRequest {
            operation_id: "ghost".into(),
            prompt_id: "p1".into(),
            confirmed: false,
            text: String::new(),
            selected_index: 0,
            has_selection: false,
        }))
        .await
        .expect_err("an unknown operation must be not found");
    assert_eq!(error.code(), tonic::Code::NotFound);
    let _ = std::fs::remove_dir_all(unknown_dir);
}

#[tokio::test]
async fn a_missing_core_daemon_is_unavailable_after_the_autostart_wait() {
    let dir = temp_dir("autostart-missing");
    write_script(&dir, "rl", "#!/bin/sh\nexit 0\n");
    let daemon = RookDaemon {
        backend: Backend::at(
            dir.join("daemon.sock"),
            dir.join("rl"),
            Duration::from_millis(300),
        ),
    };

    let error = daemon
        .list_operations(Request::new(ListOperationsRequest {}))
        .await
        .expect_err("no daemon should read as unavailable");

    assert_eq!(error.code(), tonic::Code::Unavailable);
    assert!(error.message().contains("not running"));
    let _ = std::fs::remove_dir_all(dir);
}

#[tokio::test]
async fn the_live_server_rejects_a_missing_token_and_accepts_the_token_file_value() {
    let dir = temp_dir("live-auth");
    let token_path = dir.join("rook/daemon.token");
    let auth = TokenAuth::create_at(&token_path).expect("token");
    let token = std::fs::read_to_string(&token_path).unwrap();

    let interceptor = tonic::service::InterceptorLayer::new(move |request: Request<()>| {
        auth.authorize(&request)?;
        Ok(request)
    });
    let router = Server::builder()
        .layer(interceptor)
        .add_service(LauncherServiceServer::new(daemon_for(PathBuf::from(
            "/nonexistent/daemon.sock",
        ))));
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0")
        .await
        .expect("bind loopback");
    let address = listener.local_addr().unwrap();
    let server = tokio::spawn(async move {
        router
            .serve_with_incoming(tokio_stream::wrappers::TcpListenerStream::new(listener))
            .await
    });

    let channel = tonic::transport::Channel::from_shared(format!("http://{address}"))
        .unwrap()
        .connect()
        .await
        .expect("connect to the test server");
    let mut grpc = tonic::client::Grpc::new(channel);
    grpc.ready().await.expect("client ready");
    let path = tonic::codegen::http::uri::PathAndQuery::from_static(
        "/rook.v1.LauncherService/Hello",
    );
    let codec = tonic_prost::ProstCodec::default();

    let missing = grpc
        .unary::<HelloRequest, HelloResponse, _>(
            Request::new(HelloRequest {
                protocol_version: PROTOCOL_VERSION,
                app_version: "test".into(),
            }),
            path.clone(),
            codec.clone(),
        )
        .await
        .expect_err("a tokenless RPC must be rejected");
    assert_eq!(missing.code(), tonic::Code::Unauthenticated);

    let mut authorized = Request::new(HelloRequest {
        protocol_version: PROTOCOL_VERSION,
        app_version: "test".into(),
    });
    authorized
        .metadata_mut()
        .insert(TOKEN_METADATA_KEY, token.trim().parse().unwrap());
    grpc.ready()
        .await
        .expect("client ready for the authorized call");
    let response = grpc
        .unary::<HelloRequest, HelloResponse, _>(authorized, path, codec)
        .await
        .expect("an authorized RPC must reach the service")
        .into_inner();
    assert_eq!(response.protocol_version, PROTOCOL_VERSION);

    server.abort();
    let _ = std::fs::remove_dir_all(dir);
}
