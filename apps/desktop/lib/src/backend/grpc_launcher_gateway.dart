import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:fixnum/fixnum.dart';
import 'package:grpc/grpc.dart';
import 'package:rook_desktop/src/backend/launcher_gateway.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pbgrpc.dart'
    as proto;
import 'package:rook_desktop/src/version.dart';

/// Header rookd checks on every RPC. It is loopback-only auth: the token
/// keeps other local processes from driving the daemon.
const String daemonTokenHeader = 'x-rook-token';

final RegExp _daemonTokenPattern = RegExp(r'^[0-9a-fA-F]{64}$');

/// The packaged desktop tries this port when neither `ROOKD_PORT` nor an explicit
/// constructor argument selects another one.
const int defaultDaemonPort = 47654;

/// Resolves the edge port from the environment. A malformed override fails loudly
/// instead of silently connecting to the normal daemon.
int daemonPortFromEnvironment({Map<String, String>? environment}) {
  final raw = (environment ?? Platform.environment)['ROOKD_PORT']?.trim();
  if (raw == null || raw.isEmpty) return defaultDaemonPort;
  final value = int.tryParse(raw);
  if (value == null || value < 1 || value > 65535) {
    throw LauncherException(
      'DAEMON_PORT_INVALID',
      'ROOKD_PORT must be a TCP port (1-65535), got "$raw".',
    );
  }
  return value;
}

/// Reads the token rookd wrote at startup. The search order mirrors the
/// daemon: developer profile, explicit override, runtime dir, then the
/// persistent state dirs.
String readDaemonToken({Map<String, String>? environment}) {
  final env = environment ?? Platform.environment;
  String? nonEmpty(String name) {
    final value = env[name]?.trim();
    return value == null || value.isEmpty ? null : value;
  }

  final candidates = <String>[
    if (nonEmpty('RL_PROFILE') case final dir?)
      '$dir/run/rook/daemon.token',
    ?nonEmpty('ROOKD_TOKEN_FILE'),
    if (Platform.isWindows) ...[
      if (nonEmpty('LOCALAPPDATA') case final dir?)
        '$dir/rook/daemon.token',
      if (nonEmpty('APPDATA') case final dir?)
        '$dir/rook/daemon.token',
    ],
    if (nonEmpty('XDG_RUNTIME_DIR') case final dir?)
      '$dir/rook/daemon.token',
    if (nonEmpty('XDG_STATE_HOME') case final dir?)
      '$dir/rook/daemon.token',
    if (nonEmpty('HOME') case final dir?)
      '$dir/.local/state/rook/daemon.token',
  ];

  for (final path in candidates) {
    final String contents;
    try {
      contents = File(path).readAsStringSync().trim();
    } on FileSystemException {
      continue;
    }
    if (_daemonTokenPattern.hasMatch(contents)) return contents;
  }
  throw const LauncherException(
    'DAEMON_TOKEN_MISSING',
    'launcher daemon token not found; start Rook and try again',
  );
}

/// Attaches [daemonTokenHeader] to every call, streams included.
class _DaemonTokenInterceptor implements ClientInterceptor {
  _DaemonTokenInterceptor(this._token);

  final String Function() _token;

  CallOptions _stamp(CallOptions options) => options.mergedWith(
    CallOptions(metadata: {daemonTokenHeader: _token()}),
  );

  @override
  ResponseFuture<R> interceptUnary<Q, R>(
    ClientMethod<Q, R> method,
    Q request,
    CallOptions options,
    ClientUnaryInvoker<Q, R> invoker,
  ) => invoker(method, request, _stamp(options));

  @override
  ResponseStream<R> interceptStreaming<Q, R>(
    ClientMethod<Q, R> method,
    Stream<Q> requests,
    CallOptions options,
    ClientStreamingInvoker<Q, R> invoker,
  ) => invoker(method, requests, _stamp(options));
}

/// The real transport. It speaks loopback gRPC to `rookd`; widgets still
/// only see [LauncherGateway].
class GrpcLauncherGateway implements LauncherGateway {
  GrpcLauncherGateway({
    String host = '127.0.0.1',
    int? port,
    ClientChannel? channel,
  }) : _channel =
           channel ??
           ClientChannel(
             host,
             port: port ?? daemonPortFromEnvironment(),
             options: const ChannelOptions(
               credentials: ChannelCredentials.insecure(),
               idleTimeout: Duration(minutes: 5),
             ),
           ) {
    _client = proto.LauncherServiceClient(
      _channel,
      // Read the token per call: rookd writes a fresh token on every start, and
      // a reconnect after a daemon restart must not reuse the old one.
      interceptors: [_DaemonTokenInterceptor(readDaemonToken)],
    );
  }

  final ClientChannel _channel;
  late final proto.LauncherServiceClient _client;

  static const _unaryTimeout = Duration(seconds: 60);
  static const _commandTimeout = Duration(minutes: 5);

  @override
  String get backendLabel => 'GRPC DAEMON';

  @override
  bool get isFake => false;

  @override
  Future<proto.HelloResponse> hello() {
    return _call(
      () => _client.hello(
        proto.HelloRequest(
          protocolVersion: launcherProtocolVersion,
          appVersion: 'rook-desktop/$appVersion',
        ),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<Overview> getOverview() async {
    final result = await runCommand(const ['overview']);
    if (!result.succeeded) {
      throw LauncherException(
        'OVERVIEW_FAILED',
        result.error.trim().isEmpty
            ? 'The launcher core refused the overview read.'
            : result.error,
      );
    }
    final String raw = result.dataJson;
    if (raw.trim().isEmpty) return Overview();
    try {
      return Overview.fromJson(jsonDecode(raw));
    } on FormatException catch (error) {
      throw LauncherException(
        'OVERVIEW_INVALID',
        'The launcher core returned unreadable overview data: ${error.message}',
      );
    }
  }

  @override
  Future<proto.CommandResult> runCommand(List<String> argv) {
    return _call(
      () => _client.runCommand(
        proto.RunCommandRequest(argv: argv),
        options: CallOptions(timeout: _commandTimeout),
      ),
    );
  }

  @override
  Future<String> startCommand(List<String> argv) async {
    final response = await _call(
      () => _client.startCommand(
        proto.StartCommandRequest(argv: argv),
        options: _unaryOptions,
      ),
    );
    return response.operationId;
  }

  @override
  Future<bool> cancelOperation(String operationId) async {
    final response = await _call(
      () => _client.cancelOperation(
        proto.CancelOperationRequest(operationId: operationId),
        options: _unaryOptions,
      ),
    );
    return response.accepted;
  }

  @override
  Future<bool> answerPrompt({
    required String operationId,
    required String promptId,
    bool? confirmed,
    String? text,
    int? selectedIndex,
  }) async {
    final response = await _call(
      () => _client.answerPrompt(
        proto.AnswerPromptRequest(
          operationId: operationId,
          promptId: promptId,
          confirmed: confirmed ?? false,
          text: text ?? '',
          selectedIndex: selectedIndex ?? 0,
          hasSelection: selectedIndex != null,
        ),
        options: _unaryOptions,
      ),
    );
    return response.accepted;
  }

  @override
  Future<List<proto.OperationSummary>> listOperations() async {
    final response = await _call(
      () => _client.listOperations(
        proto.ListOperationsRequest(),
        options: _unaryOptions,
      ),
    );
    return response.operations;
  }

  @override
  Stream<proto.Event> watchEvents({
    String operationId = '',
    int afterSequence = 0,
  }) async* {
    try {
      await for (final event in _client.watchEvents(
        proto.WatchEventsRequest(
          operationId: operationId,
          afterSequence: Int64(afterSequence),
        ),
      )) {
        yield event;
      }
    } catch (error) {
      throw _translate(error);
    }
  }

  @override
  Future<void> dispose() => _channel.terminate();

  CallOptions get _unaryOptions => CallOptions(timeout: _unaryTimeout);

  Future<T> _call<T>(Future<T> Function() call) async {
    try {
      return await call();
    } catch (error) {
      throw _translate(error);
    }
  }

  static LauncherException _translate(Object error) {
    if (error is LauncherException) return error;
    if (error is GrpcError) {
      final message = error.message?.trim();
      return LauncherException(
        'GRPC_${error.code}',
        message == null || message.isEmpty
            ? 'The local daemon rejected the request (${error.code}).'
            : message,
      );
    }
    if (error is TimeoutException) {
      return const LauncherException(
        'GRPC_TIMEOUT',
        'The local daemon did not answer in time.',
      );
    }
    return LauncherException('GRPC_TRANSPORT', error.toString());
  }
}
