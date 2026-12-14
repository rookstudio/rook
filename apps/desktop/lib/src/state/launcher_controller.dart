import 'dart:async';
import 'dart:convert';

import 'package:flutter/widgets.dart';
import 'package:rook_desktop/src/backend/launcher_gateway.dart';
import 'package:rook_desktop/src/domain/appearance.dart';
import 'package:rook_desktop/src/domain/library.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/state/command_catalog.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';

/// One retained log line. Logs are bounded so a misbehaving operation cannot grow
/// the UI without bound.
class LauncherLogLine {
  const LauncherLogLine(this.level, this.message);

  final String level;
  final String message;
}

/// Owns the screen's state. The fake and the future gRPC client sit behind the
/// same [LauncherGateway] seam; widgets never know which one is active.
class LauncherController extends ChangeNotifier with WidgetsBindingObserver {
  LauncherController(
    this._gateway, {
    this.autoRefreshInterval = const Duration(seconds: 20),
  }) : assert(autoRefreshInterval > Duration.zero);

  final LauncherGateway _gateway;

  /// How often a resumed shell re-reads the overview while no operation is
  /// active. One bounded periodic timer owns every background read.
  final Duration autoRefreshInterval;
  Timer? _autoRefreshTimer;
  bool _autoRefreshEnabled = false;
  bool _refreshInFlight = false;
  bool _lifecycleObserved = false;
  bool _appInBackground = false;
  StreamSubscription<LauncherEvent>? _operationEvents;
  Timer? _reconnectTimer;
  int _reconnectAttempts = 0;
  var _disposed = false;
  int _lastDeliveredSequence = 0;

  Overview? overview;
  LauncherAppearance? appearance;
  LocalLibrary? localLibrary;
  bool loading = true;
  bool localLibraryLoading = false;
  String? localLibraryError;
  String? error;
  String? activeOperationId;
  String? activeInstanceId;
  String? activeKind;
  String? operationStatus;
  Progress? progress;
  final List<LauncherLogLine> logs = [];

  /// Transport-level retained operations, newest first. The desktop shows this
  /// instead of inventing its own list so an operation survives a GUI restart.
  List<OperationSummary> operations = const [];

  /// The terminal machine result of the most recent StartCommand event. It is
  /// retained after the operation finishes so a form can show the fields the
  /// core returned without parsing rendered text.
  CommandResult? lastCommand;

  /// The question a running command is waiting for, if any. The daemon replays
  /// this event, so a reconnecting shell can answer work it did not start.
  PromptRequest? pendingPrompt;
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
    var loaded = false;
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
      operations = await _gateway.listOperations();
      await loadAppearance();
      loaded = true;
    } catch (exception) {
      error = _message(exception);
    } finally {
      loading = false;
      notifyListeners();
    }
    if (loaded) startAutoRefresh();
  }

  /// Reads the selected data-only package. A missing or malformed pointer keeps
  /// the built-in theme and labels; it never blocks startup.
  Future<void> loadAppearance() async {
    try {
      final result = await runCommand(['asset', 'current']);
      if (!result.succeeded) return;
      appearance = LauncherAppearance.fromCurrentPayload(
        decodeJsonObject(result.payloadJson),
      );
      notifyListeners();
    } catch (_) {
      // Appearance is optional; the shell stays usable without it.
    }
  }

  /// Refreshes the retained operation list without touching the overview.
  Future<void> loadOperations() async {
    try {
      operations = await _gateway.listOperations();
      error = null;
    } catch (exception) {
      error = _message(exception);
    }
    notifyListeners();
  }

  void dismissError() {
    error = null;
    localLibraryError = null;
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
    pendingPrompt = null;
    commandLabel = null;
    logs.clear();
    notifyListeners();
  }

  Future<void> refresh() async {
    if (_refreshInFlight) return;
    _refreshInFlight = true;
    try {
      overview = await _gateway.getOverview();
      error = null;
      notifyListeners();
      if (localLibrary != null) {
        await loadLocalLibrary(force: true);
      }
      notifyListeners();
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
    } finally {
      _refreshInFlight = false;
    }
    if (error == null && !_autoRefreshEnabled) startAutoRefresh();
  }

  /// Whether the bounded background read is enabled for this controller.
  bool get autoRefreshActive => _autoRefreshEnabled;

  /// Starts the bounded background read state-changing pages use. It is
  /// idempotent, pauses with the app lifecycle, skips an active operation or an
  /// in-flight read, and is cancelled by [dispose].
  void startAutoRefresh() {
    if (_disposed) return;
    _autoRefreshEnabled = true;
    _observeLifecycle();
    _scheduleAutoRefresh();
  }

  void _observeLifecycle() {
    if (_lifecycleObserved) return;
    try {
      final binding = WidgetsBinding.instance;
      binding.addObserver(this);
      _lifecycleObserved = true;
      final state = binding.lifecycleState;
      _appInBackground = state != null && state != AppLifecycleState.resumed;
    } catch (_) {
      // A controller built in a headless test has no widget binding. The
      // explicit start API still works without a lifecycle source.
      return;
    }
  }

  void _scheduleAutoRefresh() {
    _autoRefreshTimer?.cancel();
    _autoRefreshTimer = null;
    if (_disposed || !_autoRefreshEnabled || _appInBackground) return;
    _autoRefreshTimer = Timer.periodic(
      autoRefreshInterval,
      (_) => unawaited(_autoRefreshTick()),
    );
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    final background = state != AppLifecycleState.resumed;
    if (background == _appInBackground) return;
    _appInBackground = background;
    if (background) {
      _autoRefreshTimer?.cancel();
      _autoRefreshTimer = null;
    } else {
      _scheduleAutoRefresh();
    }
  }

  Future<void> _autoRefreshTick() async {
    if (_disposed ||
        !_autoRefreshEnabled ||
        _appInBackground ||
        loading ||
        operationRunning ||
        _refreshInFlight) {
      return;
    }
    _refreshInFlight = true;
    try {
      overview = await _gateway.getOverview();
      try {
        operations = await _gateway.listOperations();
      } catch (_) {
        // The overview is the change that matters; keep the prior operation list.
      }
      error = null;
      notifyListeners();
      if (localLibrary != null) await loadLocalLibrary(force: true);
    } catch (_) {
      // A transient background read keeps the last good snapshot instead of
      // replacing the screen with an error the person did not ask for.
    } finally {
      _refreshInFlight = false;
    }
  }

  /// Whether the running module set exposes the local library collection.
  bool get localLibraryAvailable => catalog.any(
    (command) =>
        command.path.length == 2 &&
        command.path[0] == 'library' &&
        command.path[1] == 'list',
  );

  /// Loads the local library through the same declared command the CLI uses.
  /// A build without the library module simply leaves [localLibrary] null and
  /// keeps the module-card view working.
  Future<void> loadLocalLibrary({bool force = false}) async {
    if (localLibraryLoading) return;
    if (!force && localLibrary != null) return;
    if (catalog.isEmpty) await loadCommandCatalog();
    if (!localLibraryAvailable) {
      localLibrary = null;
      localLibraryError = null;
      notifyListeners();
      return;
    }
    localLibraryLoading = true;
    localLibraryError = null;
    notifyListeners();
    final result = await runCommand(['library', 'list', '--include-hidden']);
    final payload = decodeJsonObject(result.payloadJson);
    if (result.succeeded && payload != null) {
      localLibrary = LocalLibrary.fromJson(payload);
    } else {
      localLibraryError = result.error.isEmpty
          ? 'The local library list was not readable.'
          : result.error;
    }
    localLibraryLoading = false;
    notifyListeners();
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

  /// Finds the declared command whose path is the longest leading prefix of
  /// [argv]. Raw runners use it to route a long-running command through the
  /// streamed operation path instead of the bounded synchronous one.
  CatalogCommand? commandForArgv(List<String> argv) {
    CatalogCommand? best;
    for (final command in catalog) {
      if (command.path.length > argv.length) continue;
      var matches = true;
      for (var index = 0; index < command.path.length; index++) {
        if (command.path[index] != argv[index]) {
          matches = false;
          break;
        }
      }
      if (matches && (best == null || command.path.length > best.path.length)) {
        best = command;
      }
    }
    return best;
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

  /// Answers the currently visible prompt. The prompt id is checked on the
  /// daemon side, so an answer after a reconnect or a newer prompt is refused.
  Future<bool> answerPrompt({
    bool? confirmed,
    String? text,
    int? selectedIndex,
  }) async {
    final prompt = pendingPrompt;
    final operation = activeOperationId;
    if (prompt == null || operation == null) return false;
    try {
      final accepted = await _gateway.answerPrompt(
        operationId: operation,
        promptId: prompt.promptId,
        confirmed: confirmed,
        text: text,
        selectedIndex: selectedIndex,
      );
      if (accepted && pendingPrompt?.promptId == prompt.promptId) {
        pendingPrompt = null;
      }
      if (!accepted) {
        error = 'The prompt is no longer waiting for an answer.';
      }
      notifyListeners();
      return accepted;
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return false;
    }
  }

  /// Dismisses a read-only prompt; no command answer is sent.
  void dismissPrompt() {
    if (pendingPrompt?.requiresAnswer == false) {
      pendingPrompt = null;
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
      pendingPrompt = null;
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
      final id = await start();
      activeOperationId = id;
      if (id.isNotEmpty) await _subscribeOperation(id);
      notifyListeners();
    } catch (exception) {
      activeOperationId = null;
      activeInstanceId = null;
      activeKind = null;
      error = _message(exception);
      notifyListeners();
    }
  }

  /// Binds the screen to one daemon operation, replaying its retained events
  /// from the beginning. This works across a GUI restart because the daemon
  /// keeps 32 finished operations and their bounded event history.
  Future<void> attachOperation(String id) async {
    if (id.isEmpty || operationRunning) return;
    var summary = _summaryFor(id);
    if (summary == null) {
      await loadOperations();
      summary = _summaryFor(id);
    }
    await _cancelOperationSubscription();
    error = null;
    logs.clear();
    progress = null;
    lastCommand = null;
    pendingPrompt = null;
    operationStatus = summary?.status ?? 'running';
    final label = summary?.label ?? id;
    commandLabel = label;
    lastInstanceName = label;
    lastInstanceId = '';
    lastGameId = null;
    lastKind = 'operation';
    activeInstanceId = '';
    activeKind = 'operation';
    activeOperationId = id;
    notifyListeners();
    await _subscribeOperation(id);
    notifyListeners();
  }

  OperationSummary? _summaryFor(String id) {
    for (final summary in operations) {
      if (summary.operationId == id) return summary;
    }
    return null;
  }

  Future<void> _subscribeOperation(
    String operationId, {
    int afterSequence = 0,
  }) async {
    await _cancelOperationSubscription();
    _lastDeliveredSequence = afterSequence;
    _operationEvents = _gateway
        .watchEvents(operationId: operationId, afterSequence: afterSequence)
        .listen(
          (event) => _onEvent(operationId, event),
          onError: (Object exception) {
            if (_operationEvents == null) return;
            _scheduleOperationReconnect(operationId, exception);
          },
        );
  }

  /// A daemon restart closes the event stream and rotates its token. Retry with
  /// bounded backoff from the last delivered sequence; the daemon replays from
  /// there, so the shell neither loses nor duplicates an event.
  void _scheduleOperationReconnect(String operationId, Object exception) {
    if (_disposed ||
        operationId != activeOperationId ||
        operationStatus != null) {
      return;
    }
    _reconnectAttempts++;
    if (_reconnectAttempts > 6) {
      activeOperationId = null;
      activeInstanceId = null;
      activeKind = null;
      error = _message(exception);
      notifyListeners();
      return;
    }
    final delay = Duration(
      milliseconds: (250 * (1 << (_reconnectAttempts - 1))).clamp(250, 8000),
    );
    _reconnectTimer?.cancel();
    _reconnectTimer = Timer(delay, () async {
      if (_disposed || operationId != activeOperationId) return;
      await _subscribeOperation(
        operationId,
        afterSequence: _lastDeliveredSequence,
      );
      notifyListeners();
    });
  }

  Future<void> _cancelOperationSubscription() async {
    final subscription = _operationEvents;
    _operationEvents = null;
    _lastDeliveredSequence = 0;
    if (subscription != null) await subscription.cancel();
  }

  void _onEvent(String operationId, LauncherEvent event) {
    if (event.operationId.isNotEmpty && event.operationId != operationId) {
      return;
    }
    if (event.sequence <= _lastDeliveredSequence) return;
    _lastDeliveredSequence = event.sequence.toInt();
    _reconnectAttempts = 0;
    _reconnectTimer?.cancel();
    switch (event.whichKind()) {
      case Event_Kind.progress:
        progress = event.progress;
        operationStatus = 'running';
      case Event_Kind.log:
        logs.add(LauncherLogLine(event.log.level, event.log.message));
        if (logs.length > 160) logs.removeAt(0);
      case Event_Kind.prompt:
        pendingPrompt = event.prompt;
        operationStatus = 'waiting-for-input';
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
        pendingPrompt = null;
        progress = null;
        unawaited(_cancelOperationSubscription());
        unawaited(_refreshAfterOperation());
      case Event_Kind.notSet:
        break;
    }
    notifyListeners();
  }

  Future<void> _refreshAfterOperation() async {
    try {
      overview = await _gateway.getOverview();
    } catch (_) {
      // The operation already gave its typed terminal state; a failed refresh
      // must not turn a successful install into a failed one.
    }
    if (localLibrary != null) {
      await loadLocalLibrary(force: true);
    }
    await loadOperations();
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
    _disposed = true;
    _autoRefreshEnabled = false;
    _autoRefreshTimer?.cancel();
    _autoRefreshTimer = null;
    if (_lifecycleObserved) {
      WidgetsBinding.instance.removeObserver(this);
      _lifecycleObserved = false;
    }
    _reconnectTimer?.cancel();
    _operationEvents?.cancel();
    _gateway.dispose();
    super.dispose();
  }
}
