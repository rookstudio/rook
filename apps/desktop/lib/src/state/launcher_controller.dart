import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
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
  PromptRequest? pendingPrompt;
  final List<LauncherLogLine> logs = [];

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
    if (id == null) return null;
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
    pendingPrompt = null;
    lastInstanceId = null;
    lastInstanceName = null;
    lastGameId = null;
    lastKind = null;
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

  Future<bool> createOfflineAccount(String username) async {
    try {
      error = null;
      notifyListeners();
      await _gateway.createOfflineAccount(username);
      overview = await _gateway.getOverview();
      notifyListeners();
      return true;
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return false;
    }
  }

  Future<bool> createInstance({
    required String name,
    required String version,
    String loader = '',
    String loaderVersion = '',
  }) async {
    try {
      error = null;
      notifyListeners();
      await _gateway.createInstance(
        name: name,
        gameVersion: version,
        loader: loader,
        loaderVersion: loaderVersion,
        accountId: _selectedAccountId() ?? '',
      );
      overview = await _gateway.getOverview();
      notifyListeners();
      return true;
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return false;
    }
  }

  String? _selectedAccountId() {
    final accounts = overview?.accounts ?? const <Account>[];
    for (final account in accounts) {
      if (account.selected || account.id == overview?.selectedAccountId) {
        return account.id;
      }
    }
    return accounts.isEmpty ? null : accounts.first.id;
  }

  Future<LoaderVersionList?> loadLoaderVersions({
    required String loader,
    required String minecraft,
  }) async {
    try {
      error = null;
      notifyListeners();
      return await _gateway.listLoaderVersions(
        loader: loader,
        minecraft: minecraft,
      );
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return null;
    }
  }

  Future<bool> selectInstance(Instance instance) async {
    try {
      error = null;
      notifyListeners();
      await _gateway.selectInstance(instance.id);
      overview = await _gateway.getOverview();
      notifyListeners();
      return true;
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return false;
    }
  }

  Future<bool> deleteInstance(Instance instance) async {
    try {
      error = null;
      notifyListeners();
      await _gateway.deleteInstance(instance.id, confirmed: true);
      overview = await _gateway.getOverview();
      notifyListeners();
      return true;
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return false;
    }
  }

  Future<ModList?> loadMods(Instance instance) async {
    try {
      error = null;
      notifyListeners();
      return await _gateway.listMods(instance.id);
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return null;
    }
  }

  Future<ModSearchResult?> searchMods(Instance instance, String query) async {
    try {
      error = null;
      notifyListeners();
      return await _gateway.searchMods(instanceId: instance.id, query: query);
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return null;
    }
  }

  Future<void> addMod(Instance instance, ModHit hit) async {
    await _start(
      () => _gateway.addMod(
        instanceId: instance.id,
        provider: hit.provider,
        projectId: hit.projectId,
      ),
      instanceId: instance.id,
      kind: 'mod-add',
    );
  }

  Future<void> removeMod(Instance instance, Mod mod) async {
    await _start(
      () => _gateway.removeMod(
        instanceId: instance.id,
        provider: mod.provider,
        projectId: mod.projectId,
      ),
      instanceId: instance.id,
      kind: 'mod-remove',
    );
  }

  Future<void> setModEnabled(Instance instance, Mod mod, bool enabled) async {
    await _start(
      () => _gateway.setModEnabled(
        instanceId: instance.id,
        provider: mod.provider,
        projectId: mod.projectId,
        enabled: enabled,
      ),
      instanceId: instance.id,
      kind: enabled ? 'mod-enable' : 'mod-disable',
    );
  }

  Future<void> updateMods(Instance instance) async {
    await _start(
      () => _gateway.updateMods(instance.id),
      instanceId: instance.id,
      kind: 'mod-update',
    );
  }

  Future<InstallPlan?> planInstall(Instance instance) async {
    try {
      error = null;
      notifyListeners();
      return await _gateway.planInstall(instance.id);
    } catch (exception) {
      error = _message(exception);
      notifyListeners();
      return null;
    }
  }

  Future<void> install(
    InstallPlan plan, {
    required Set<String> allowSources,
  }) async {
    await _start(
      () => _gateway.startInstall(
        plan: plan,
        allowSources: allowSources,
        allowAllSources: false,
      ),
      instanceId: plan.instanceId,
      kind: 'install',
    );
  }

  Future<void> launch(Instance instance) async {
    await _start(
      () => _gateway.startLaunch(instanceId: instance.id, allowLaunch: true),
      instanceId: instance.id,
      kind: 'launch',
    );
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

  Future<void> respondPrompt({
    required bool confirmed,
    String value = '',
    int selectedIndex = -1,
  }) async {
    final prompt = pendingPrompt;
    if (prompt == null) return;
    await _gateway.respondPrompt(
      promptId: prompt.promptId,
      confirmed: confirmed,
      value: value,
      selectedIndex: selectedIndex,
    );
    pendingPrompt = null;
    notifyListeners();
  }

  Future<void> _start(
    Future<String> Function() start, {
    required String instanceId,
    required String kind,
  }) async {
    if (operationRunning) return;
    try {
      error = null;
      logs.clear();
      progress = null;
      operationStatus = null;
      lastInstanceId = instanceId;
      lastInstanceName = _instanceName(instanceId);
      lastGameId = _gameId(instanceId);
      lastKind = kind;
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
      case Event_Kind.prompt:
        pendingPrompt = event.prompt;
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
