import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
import 'package:relauncher_desktop/src/state/command_catalog.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

/// One retained log line. Logs are bounded so a misbehaving operation cannot grow
/// the UI without bound.
class LauncherLogLine {
  const LauncherLogLine(this.level, this.message);

  final String level;
  final String message;
}

/// Owns the screen's state. The fake and the future gRPC client sit behind the
/// same [LauncherGateway] seam; widgets never know which one is active.
class LauncherController extends ChangeNotifier {
  LauncherController(this._gateway);

  final LauncherGateway _gateway;
  StreamSubscription<LauncherEvent>? _events;

  Overview? overview;
  bool loading = true;
  String? error;
  String? activeOperationId;
  String? activeInstanceId;
  String? activeKind;
  String? operationStatus;
  Progress? progress;
  final List<LauncherLogLine> logs = [];

  /// The terminal machine result of the most recent StartCommand event. It is
  /// retained after the operation finishes so a form can show the fields the
  /// core returned without parsing rendered text.
  CommandResult? lastCommand;
  String? commandLabel;
  List<CatalogCommand> catalog = const [];
  bool catalogLoading = false;

  /// Retained after the operation ends so the shell can show a terminal card
  /// instead of silently dropping the result.
  String? lastInstanceId;
  String? lastInstanceName;
  String? lastGameId;
  String? lastKind;

  bool get operationRunning => activeOperationId != null;
  bool get hasOperation => operationRunning || operationStatus != null;
  String get backendLabel => _gateway.backendLabel;
  bool get backendIsFake => _gateway.isFake;
  String? daemonVersion;
  String? get activeInstanceName {
    final id = activeInstanceId;
    if (id == null || id.isEmpty) return null;
    for (final game in overview?.games ?? const <Game>[]) {
      for (final instance in game.instances) {
        if (instance.id == id) return instance.name;
      }
    }
    return id;
  }

  Future<void> load() async {
    loading = true;
    error = null;
    notifyListeners();
    await _subscribe();
    try {
      final hello = await _gateway.hello();
      if (hello.protocolVersion != launcherProtocolVersion) {
        throw LauncherException(
          'PROTOCOL_MISMATCH',
          'The backend speaks protocol ${hello.protocolVersion}; '
              'this app speaks $launcherProtocolVersion.',
        );
      }
      daemonVersion = hello.daemonVersion;
      overview = await _gateway.getOverview();
    } catch (exception) {
      error = _message(exception);
    } finally {
      loading = false;
      notifyListeners();
    }
  }

  void dismissError() {
    error = null;
    notifyListeners();
  }

  void reportError(String message) {
    error = message;
    notifyListeners();
  }

  void dismissOperation() {
    operationStatus = null;
    progress = null;
    lastInstanceId = null;
    lastInstanceName = null;
    lastGameId = null;
    lastKind = null;
    lastCommand = null;
    commandLabel = null;
    logs.clear();
    notifyListeners();
  }

  Future<void> refresh() async {
    try {
      overview = await _gateway.getOverview();
      error = null;
      notifyListeners();
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
    }
  }

  /// Runs one product command through the daemon and returns its machine
  /// result. A command-level refusal stays in the result; only a transport
  /// failure is raised as a [LauncherException] message on the screen.
  Future<void> loadCommandCatalog({bool force = false}) async {
    if (catalogLoading || (!force && catalog.isNotEmpty)) return;
    catalogLoading = true;
    notifyListeners();
    final result = await runCommand(['commands']);
    if (result.succeeded) {
      catalog = catalogFromPayload(lastCommandPayloadFor(result));
    }
    catalogLoading = false;
    notifyListeners();
  }

  static Map<String, dynamic>? lastCommandPayloadFor(CommandResult result) =>
      decodeJsonObject(result.payloadJson);

  Future<CommandResult> runCommand(
    List<String> argv, {
    bool reportFailure = false,
  }) async {
    try {
      final result = await _gateway.runCommand(argv);
      if (!result.succeeded && reportFailure) {
        error = result.error.isEmpty
            ? 'The launcher core refused ${argv.join(' ')}.'
            : result.error;
        notifyListeners();
      }
      return result;
    } catch (exception) {
      final result = CommandResult(
        succeeded: false,
        error: _message(exception),
        exitCode: 1,
      );
      if (reportFailure) {
        error = result.error;
        notifyListeners();
      }
      return result;
    }
  }

  /// Starts a streamed command. Terminal stderr arrives as log lines; the
  /// command result arrives as [lastCommand] before the finished event.
  Future<void> startCommand(List<String> argv, {String? label}) async {
    await _start(
      () => _gateway.startCommand(argv),
      instanceId: '',
      kind: 'command',
      label: label ?? 'rl ${argv.join(' ')}',
    );
  }

  Map<String, dynamic>? get lastCommandPayload =>
      decodeJsonObject(lastCommand?.payloadJson ?? '');

  Map<String, dynamic>? get lastCommandData =>
      decodeJsonObject(lastCommand?.dataJson ?? '');

  static Map<String, dynamic>? decodeJsonObject(String json) {
    if (json.trim().isEmpty) return null;
    try {
      final value = jsonDecode(json);
      return value is Map<String, dynamic> ? value : null;
    } catch (_) {
      return null;
    }
  }

  Future<void> cancel() async {
    final operation = activeOperationId;
    if (operation == null) return;
    try {
      await _gateway.cancelOperation(operation);
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
    }
  }

  Future<void> _start(
    Future<String> Function() start, {
    required String instanceId,
    required String kind,
    String? label,
  }) async {
    if (operationRunning) return;
    try {
      error = null;
      logs.clear();
      progress = null;
      operationStatus = null;
      lastCommand = null;
      lastInstanceId = instanceId;
      lastInstanceName =
          label ??
          _instanceName(instanceId) ??
          (instanceId.isEmpty ? kind : instanceId);
      lastGameId = _gameId(instanceId);
      lastKind = kind;
      commandLabel = kind == 'command' ? label : null;
      activeInstanceId = instanceId;
      activeKind = kind;
      notifyListeners();
      activeOperationId = await start();
      notifyListeners();
    } catch (exception) {
      activeOperationId = null;
      activeInstanceId = null;
      activeKind = null;
      error = _message(exception);
      notifyListeners();
    }
  }

  Future<void> _subscribe() async {
    if (_events != null) return;
    _events = _gateway.watchEvents().listen(_onEvent);
  }

  void _onEvent(LauncherEvent event) {
    if (event.operationId != activeOperationId) return;
    switch (event.whichKind()) {
      case Event_Kind.progress:
        progress = event.progress;
        operationStatus = 'running';
      case Event_Kind.log:
        logs.add(LauncherLogLine(event.log.level, event.log.message));
        if (logs.length > 160) logs.removeAt(0);
      case Event_Kind.command:
        lastCommand = event.command;
        if (event.command.error.isNotEmpty) {
          error = event.command.error;
        }
      case Event_Kind.finished:
        operationStatus = event.finished.status;
        if (event.finished.error.isNotEmpty) {
          error = event.finished.error;
        }
        activeOperationId = null;
        activeInstanceId = null;
        activeKind = null;
        progress = null;
        unawaited(_refreshAfterOperation(event.finished.status));
      case Event_Kind.notSet:
        break;
    }
    notifyListeners();
  }

  Future<void> _refreshAfterOperation(String status) async {
    if (status != 'succeeded') return;
    try {
      overview = await _gateway.getOverview();
    } catch (_) {
      // The operation already gave its typed terminal state; a failed refresh
      // must not turn a successful install into a failed one.
    }
    notifyListeners();
  }

  String? _instanceName(String id) {
    for (final game in overview?.games ?? const <Game>[]) {
      for (final instance in game.instances) {
        if (instance.id == id) return instance.name;
      }
    }
    return id;
  }

  String? _gameId(String instanceId) {
    for (final game in overview?.games ?? const <Game>[]) {
      for (final instance in game.instances) {
        if (instance.id == instanceId) return game.id;
      }
    }
    return null;
  }

  static String _message(Object exception) =>
      exception is LauncherException ? exception.message : exception.toString();

  @override
  void dispose() {
    _events?.cancel();
    _gateway.dispose();
    super.dispose();
  }
}
