import 'dart:async';

import 'package:fixnum/fixnum.dart';
import 'package:grpc/grpc.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pbgrpc.dart'
    as proto;
import 'package:relauncher_desktop/src/version.dart';

/// The real transport. It speaks loopback gRPC to `relaunchd`; widgets still
/// only see [LauncherGateway].
class GrpcLauncherGateway implements LauncherGateway {
  GrpcLauncherGateway({
    String host = '127.0.0.1',
    int port = 47654,
    ClientChannel? channel,
  }) : _channel =
           channel ??
           ClientChannel(
             host,
             port: port,
             options: const ChannelOptions(
               credentials: ChannelCredentials.insecure(),
               idleTimeout: Duration(minutes: 5),
             ),
           ) {
    _client = proto.LauncherServiceClient(_channel);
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
          appVersion: 'relauncher-desktop/$appVersion',
        ),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<proto.Overview> getOverview() {
    return _call(
      () => _client.getOverview(
        proto.GetOverviewRequest(),
        options: _unaryOptions,
      ),
    );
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
