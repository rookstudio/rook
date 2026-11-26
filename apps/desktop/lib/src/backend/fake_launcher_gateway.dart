import 'dart:async';
import 'dart:convert';

import 'package:fixnum/fixnum.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

/// An in-process fake of the v1 contract. It exercises the same plan -> consent
/// -> operation -> event flow as the real daemon, but never touches the network,
/// disk or a game process.
class FakeLauncherGateway implements LauncherGateway {
  FakeLauncherGateway({
    this.installStep = const Duration(milliseconds: 240),
    this.launchStep = const Duration(milliseconds: 650),
    bool seeded = true,
  }) : _overview = seeded ? _seedOverview() : _emptyOverview();

  final Duration installStep;
  final Duration launchStep;

  final StreamController<LauncherEvent> _events =
      StreamController<LauncherEvent>.broadcast();
  final Map<String, InstallPlan> _plans = {};
  final Map<String, List<Mod>> _mods = {};

  final Overview _overview;
  Timer? _timer;
  String? _operationId;
  int _sequence = 0;

  int get _nextSequence => ++_sequence;
  int get _now => DateTime.now().millisecondsSinceEpoch;

  @override
  String get backendLabel => 'FAKE BACKEND';

  @override
  bool get isFake => true;

  @override
  Future<HelloResponse> hello() async {
    return HelloResponse(
      protocolVersion: launcherProtocolVersion,
      daemonVersion: 'fake-0.1.0',
      schemaVersion: 1,
    );
  }

  @override
  Future<Overview> getOverview() async {
    await Future<void>.delayed(const Duration(milliseconds: 220));
    return Overview.fromBuffer(_overview.writeToBuffer());
  }

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    await Future<void>.delayed(const Duration(milliseconds: 40));
    if (argv.isEmpty) {
      return CommandResult(succeeded: false, error: 'A command is required.');
    }
    final command = argv.join(' ');
    if (argv.length >= 3 &&
        argv[0] == 'account' &&
        argv[1] == 'login' &&
        argv[2] == 'offline') {
      final name = _flagValue(argv, '--name') ?? 'Player';
      final id = 'offline:${name.toLowerCase()}';
      var account = _overview.accounts
          .where((candidate) => candidate.id == id)
          .firstOrNull;
      if (account == null) {
        account = Account(
          id: id,
          provider: 'offline',
          username: name,
          offline: true,
          selected: _overview.accounts.isEmpty,
        );
        _overview.accounts.add(account);
        if (_overview.selectedAccountId.isEmpty) {
          _overview.selectedAccountId = id;
          for (final game in _overview.games) {
            game.selectedAccountId = id;
          }
        }
      }
      return _commandSuccess(
        fields: [
          CommandField(label: 'Account', value: id),
          CommandField(label: 'Username', value: name),
        ],
        payload: {
          'id': id,
          'provider': 'offline',
          'username': name,
          'offline': true,
          'selected': account.selected,
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'account' && argv[1] == 'list') {
      final accounts = _overview.accounts
          .map(
            (account) => {
              'id': account.id,
              'provider': account.provider,
              'username': account.username,
              'profileId': null,
              'offline': account.offline,
              'selected': account.selected,
              'expiresAt': null,
            },
          )
          .toList();
      return _commandSuccess(
        fields: [
          for (final account in _overview.accounts)
            CommandField(
              label: account.id,
              value:
                  '${account.username} — ${account.provider}'
                  '${account.selected ? ' (selected)' : ''}',
            ),
        ],
        payload: {
          'accounts': accounts,
          'selectedAccountId': _overview.selectedAccountId,
        },
        data: {
          'succeeded': true,
          'fields': <Object>[],
          'payload': <String, Object>{},
        },
      );
    }
    if (argv.length >= 3 && argv[0] == 'account' && argv[1] == 'use') {
      final target = _overview.accounts
          .where((account) => account.id == argv[2])
          .firstOrNull;
      if (target == null) {
        return CommandResult(
          succeeded: false,
          error: 'Account ${argv[2]} does not exist.',
        );
      }
      final consumer = _flagValue(argv, '--for');
      if (consumer == null) {
        for (final account in _overview.accounts) {
          account.selected = account.id == target.id;
        }
        _overview.selectedAccountId = target.id;
      }
      return _commandSuccess(
        payload: {'accountId': target.id, 'consumer': consumer ?? 'default'},
      );
    }
    if (argv.length >= 2 && argv[0] == 'account' && argv[1] == 'bindings') {
      return _commandSuccess(fields: const []);
    }
    if (argv.length >= 3 &&
        argv[0] == 'minecraft' &&
        argv[1] == 'java' &&
        argv[2] == 'list') {
      return _commandSuccess(
        fields: [
          for (final game in _overview.games)
            for (final instance in game.instances)
              CommandField(
                label: instance.id,
                value:
                    '${instance.java.mode.isEmpty ? 'Automatic' : instance.java.mode}'
                    ' → ${instance.java.target}'
                    '${instance.java.requiredMajor > 0 ? ' (Java ${instance.java.requiredMajor})' : ''}',
              ),
        ],
      );
    }
    if (argv.length >= 3 &&
        argv[0] == 'minecraft' &&
        argv[1] == 'version' &&
        argv[2] == 'list') {
      return _commandSuccess(
        payload: {
          'versions': [
            {
              'version': '1.21.1',
              'name': 'Minecraft',
              'releaseType': 'release',
              'releaseTime': '2024-08-08T00:00:00+00:00',
              'recommended': true,
              'supported': true,
            },
            {
              'version': '1.20.1',
              'name': 'Minecraft',
              'releaseType': 'release',
              'releaseTime': '2023-06-12T00:00:00+00:00',
              'recommended': false,
              'supported': true,
            },
          ],
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'sunrise' && argv[1] == 'status') {
      return _commandSuccess(
        fields: [
          CommandField(label: 'Installation', value: '/tmp/relauncher/sunrise'),
          CommandField(label: 'Build', value: 'dev-fake'),
          CommandField(label: 'Prepared', value: 'yes'),
          CommandField(label: 'Instances', value: '1'),
          CommandField(
            label: 'Selected instance',
            value: 'survival (survival)',
          ),
          CommandField(
            label: 'Play session',
            value: 'offline only; no compatible online account selected',
          ),
        ],
        payload: {
          'installation': '/tmp/relauncher/sunrise',
          'build': 'dev-fake',
          'prepared': true,
          'instances': [
            {
              'id': 'survival',
              'name': 'Survival',
              'kind': 'own',
              'version': 'dev-fake',
              'selected': true,
              'playedSeconds': 0,
            },
          ],
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'sunrise' && argv[1] == 'instances') {
      return _commandSuccess(
        fields: [
          CommandField(
            label: 'Survival (survival)',
            value: 'own; dev-fake; 0m',
          ),
        ],
        payload: {
          'instances': [
            {
              'id': 'survival',
              'name': 'Survival',
              'kind': 'own',
              'version': 'dev-fake',
              'selected': true,
            },
          ],
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'sunrise' && argv[1] == 'versions') {
      return _commandSuccess(
        payload: {
          'versions': [
            {
              'tag': 'dev-fake',
              'date': '2026-11-24',
              'installed': true,
              'availableHere': true,
              'selected': true,
            },
          ],
        },
      );
    }
    if (argv.isNotEmpty && argv[0] == 'doctor') {
      return _commandSuccess(
        data: {
          'succeeded': true,
          'healthy': true,
          'truncated': false,
          'diagnostics': [
            {
              'area': 'ProductState',
              'probe': 'product-state',
              'code': 'product-state-ok',
              'severity': 'Information',
              'remediation': null,
            },
          ],
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'ops' && argv[1] == 'list') {
      return _commandSuccess(fields: const []);
    }
    if (argv.length >= 3 &&
        argv[0] == 'minecraft' &&
        argv[1] == 'snapshot' &&
        argv[2] == 'list') {
      return _commandSuccess(payload: const {'snapshots': <Object>[]});
    }
    return _commandSuccess(
      fields: [CommandField(label: 'Command', value: command)],
    );
  }

  @override
  Future<String> startCommand(List<String> argv) async {
    if (operationRunning) {
      throw const LauncherException(
        'OPERATION_RUNNING',
        'Another operation is already running.',
      );
    }
    final id = 'command-$_nextSequence';
    _operationId = id;
    final command = argv.join(' ');
    var succeeded = true;
    _emitLog(id, 'Running rl $command');
    Timer(const Duration(milliseconds: 120), () {
      final login =
          argv.length >= 2 && argv[0] == 'account' && argv[1] == 'login';
      if (login) {
        final provider = argv.length >= 3 ? argv[2] : 'offline';
        if (provider == 'offline') {
          final name = _flagValue(argv, '--name') ?? 'Player';
          final accountId = 'offline:${name.toLowerCase()}';
          var account = _overview.accounts
              .where((candidate) => candidate.id == accountId)
              .firstOrNull;
          if (account == null) {
            account = Account(
              id: accountId,
              provider: 'offline',
              username: name,
              offline: true,
              selected: _overview.accounts.isEmpty,
            );
            _overview.accounts.add(account);
            if (_overview.selectedAccountId.isEmpty) {
              _overview.selectedAccountId = accountId;
              for (final game in _overview.games) {
                game.selectedAccountId = accountId;
              }
            }
          }
          _emitCommand(
            id,
            CommandResult(
              succeeded: true,
              fields: [
                CommandField(label: 'Account', value: accountId),
                CommandField(label: 'Username', value: name),
              ],
              payloadJson:
                  '{"id":"$accountId","provider":"offline",'
                  '"username":"$name","offline":true,"selected":${account.selected}}',
            ),
          );
        } else {
          _emitLog(
            id,
            'Open: https://example.invalid/device and enter code FAKE-CODE',
          );
          succeeded = false;
          _emitCommand(
            id,
            CommandResult(
              succeeded: false,
              error: 'The fake backend does not complete online sign-in.',
              exitCode: 1,
            ),
          );
        }
      } else {
        _emitCommand(
          id,
          CommandResult(
            succeeded: true,
            fields: [CommandField(label: 'Command', value: command)],
          ),
        );
      }
      _emitFinished(id, succeeded: succeeded);
    });
    return id;
  }

  bool get operationRunning => _operationId != null;

  String? _flagValue(List<String> argv, String flag) {
    final index = argv.indexOf(flag);
    return index >= 0 && index + 1 < argv.length ? argv[index + 1] : null;
  }

  CommandResult _commandSuccess({
    List<CommandField> fields = const [],
    Map<String, Object?>? payload,
    Map<String, Object?>? data,
  }) {
    final payloadJson = payload == null ? '' : jsonEncode(payload);
    final dataJson = jsonEncode(
      data ??
          {
            'succeeded': true,
            'fields': [
              for (final field in fields)
                {'label': field.label, 'value': field.value},
            ],
            'payload': ?payload,
          },
    );
    return CommandResult(
      succeeded: true,
      fields: fields,
      payloadJson: payloadJson,
      dataJson: dataJson,
    );
  }

  void _emitLog(String id, String message) {
    _emit(
      Event(
        operationId: id,
        sequence: Int64(_nextSequence),
        occurredAtMs: Int64(_now),
        log: LogLine(level: 'info', message: message),
      ),
    );
  }

  void _emitCommand(String id, CommandResult result) {
    _emit(
      Event(
        operationId: id,
        sequence: Int64(_nextSequence),
        occurredAtMs: Int64(_now),
        command: result,
      ),
    );
  }

  void _emitFinished(String id, {required bool succeeded}) {
    _operationId = null;
    _emit(
      Event(
        operationId: id,
        sequence: Int64(_nextSequence),
        occurredAtMs: Int64(_now),
        finished: OperationFinished(
          status: succeeded ? 'succeeded' : 'failed',
          exitCode: Int64(succeeded ? 0 : 1),
        ),
      ),
    );
  }

  @override
  Future<Account> createOfflineAccount(String username) async {
    final name = username.trim();
    if (name.isEmpty) {
      throw const LauncherException(
        'ACCOUNT_NAME_REQUIRED',
        'An offline account needs a name.',
      );
    }
    final existing = _overview.accounts
        .where(
          (account) => account.username.toLowerCase() == name.toLowerCase(),
        )
        .firstOrNull;
    if (existing != null) return existing;

    final account = Account(
      id: 'offline:${name.toLowerCase()}',
      provider: 'offline',
      username: name,
      offline: true,
      selected: _overview.accounts.isEmpty,
    );
    _overview.accounts.add(account);
    if (_overview.selectedAccountId.isEmpty) {
      _overview.selectedAccountId = account.id;
      for (final game in _overview.games) {
        game.selectedAccountId = account.id;
      }
    }
    return account;
  }

  @override
  Future<Instance> createInstance({
    required String name,
    required String gameVersion,
    String loader = '',
    String loaderVersion = '',
    String accountId = '',
  }) async {
    final game = _overview.games
        .where((candidate) => candidate.id == 'eco:minecraft')
        .firstOrNull;
    if (game == null) {
      throw const LauncherException(
        'ECOSYSTEM_UNAVAILABLE',
        'Minecraft is not available in this build.',
      );
    }
    final trimmed = name.trim();
    if (trimmed.isEmpty) {
      throw const LauncherException(
        'INSTANCE_NAME_REQUIRED',
        'An instance needs a name.',
      );
    }
    final base = trimmed
        .toLowerCase()
        .replaceAll(RegExp(r'[^a-z0-9]+'), '-')
        .replaceAll(RegExp(r'^-+|-+$'), '');
    var id = base.isEmpty ? 'instance' : base;
    var suffix = 2;
    while (_findInstance(id) != null) {
      id = '${base.isEmpty ? 'instance' : base}-${suffix++}';
    }
    for (final instance in game.instances) {
      instance.selected = false;
    }
    final instance = Instance(
      id: id,
      name: trimmed,
      gameId: game.id,
      gameVersion: gameVersion,
      selected: true,
      installed: false,
      accountId: accountId,
      loader: loader.isEmpty
          ? null
          : Loader(
              uid: loader,
              name: switch (loader) {
                'fabric' => 'Fabric',
                'quilt' => 'Quilt',
                'forge' => 'Forge',
                'neoforge' => 'NeoForge',
                'liteloader' => 'LiteLoader',
                _ => loader,
              },
              version: loaderVersion,
            ),
    );
    game.instances.add(instance);
    game.selectedInstanceId = id;
    game.ready = false;
    game.summary = 'Instance is not installed';
    game.next = 'Install $trimmed';
    return instance;
  }

  @override
  Future<LoaderVersionList> listLoaderVersions({
    required String loader,
    required String minecraft,
  }) async {
    final versions = switch (loader) {
      'fabric' => [
        LoaderVersion(
          loader: 'fabric',
          uid: 'net.fabricmc.fabric-loader',
          version: '0.20.1',
          releaseType: 'release',
          releaseTime: '2026-10-19T19:02:12+00:00',
          minecraftCompatibility: 'all',
          recommended: true,
          supported: true,
        ),
        LoaderVersion(
          loader: 'fabric',
          uid: 'net.fabricmc.fabric-loader',
          version: '0.19.5',
          releaseType: 'release',
          releaseTime: '2026-08-28T11:01:04+00:00',
          minecraftCompatibility: 'all',
          supported: true,
        ),
      ],
      _ => [
        LoaderVersion(
          loader: loader,
          uid: loader,
          version: '1.0.0',
          releaseType: 'release',
          recommended: true,
          supported: true,
        ),
      ],
    };
    return LoaderVersionList(
      loader: loader,
      minecraft: minecraft,
      versions: versions,
    );
  }

  @override
  Future<Instance> selectInstance(String instanceId) async {
    final instance = _findInstance(instanceId);
    if (instance == null) {
      throw LauncherException(
        'INSTANCE_NOT_FOUND',
        'No instance "$instanceId".',
      );
    }
    for (final game in _overview.games) {
      for (final candidate in game.instances) {
        candidate.selected = candidate.id == instanceId;
      }
      if (game.instances.any((candidate) => candidate.id == instanceId)) {
        game.selectedInstanceId = instanceId;
      }
    }
    return instance;
  }

  @override
  Future<bool> deleteInstance(
    String instanceId, {
    required bool confirmed,
  }) async {
    if (!confirmed) {
      throw const LauncherException(
        'DELETE_NOT_CONFIRMED',
        'Deleting an instance needs explicit confirmation.',
      );
    }
    for (final game in _overview.games) {
      final index = game.instances.indexWhere(
        (instance) => instance.id == instanceId,
      );
      if (index < 0) continue;
      final removed = game.instances.removeAt(index);
      if (game.selectedInstanceId == removed.id) {
        game.selectedInstanceId = game.instances.isEmpty
            ? ''
            : game.instances.first.id;
        if (game.instances.isNotEmpty) game.instances.first.selected = true;
      }
      if (game.instances.isEmpty) {
        game.ready = false;
        game.summary = 'No instances';
        game.next = 'Create an instance';
      }
      return true;
    }
    throw LauncherException('INSTANCE_NOT_FOUND', 'No instance "$instanceId".');
  }

  @override
  Future<ModList> listMods(String instanceId) async {
    if (_findInstance(instanceId) == null) {
      throw LauncherException(
        'INSTANCE_NOT_FOUND',
        'No instance "$instanceId".',
      );
    }
    return ModList(
      instanceId: instanceId,
      mods: List<Mod>.from(_mods[instanceId] ?? const <Mod>[]),
    );
  }

  @override
  Future<ModSearchResult> searchMods({
    required String instanceId,
    required String query,
  }) async {
    if (query.trim().isEmpty) {
      throw const LauncherException('QUERY_REQUIRED', 'Enter a mod name.');
    }
    return ModSearchResult(
      instanceId: instanceId,
      query: query,
      mods: [
        ModHit(
          provider: 'modrinth',
          projectId: 'sodium',
          title: 'Sodium',
          summary: 'A high-performance rendering engine replacement.',
        ),
        ModHit(
          provider: 'modrinth',
          projectId: 'fabric-api',
          title: 'Fabric API',
          summary: 'Essential hooks for Fabric mods.',
        ),
      ],
    );
  }

  @override
  Future<String> addMod({
    required String instanceId,
    required String provider,
    required String projectId,
    String version = '',
  }) async {
    if (_findInstance(instanceId) == null) {
      throw LauncherException(
        'INSTANCE_NOT_FOUND',
        'No instance "$instanceId".',
      );
    }
    final mods = _mods.putIfAbsent(instanceId, () => []);
    final existing = mods
        .where((mod) => mod.provider == provider && mod.projectId == projectId)
        .firstOrNull;
    if (existing == null) {
      mods.add(
        Mod(
          provider: provider,
          projectId: projectId,
          enabled: true,
          version: version.isEmpty ? '1.0.0' : version,
        ),
      );
    } else {
      existing.enabled = true;
    }
    return _startModOperation(instanceId, 'mod-add');
  }

  @override
  Future<String> removeMod({
    required String instanceId,
    required String provider,
    required String projectId,
  }) async {
    final mods = _mods[instanceId];
    final index = mods?.indexWhere(
      (mod) => mod.provider == provider && mod.projectId == projectId,
    );
    if (mods == null || index == null || index < 0) {
      throw const LauncherException(
        'MOD_NOT_FOUND',
        'That mod is not installed.',
      );
    }
    mods.removeAt(index);
    return _startModOperation(instanceId, 'mod-remove');
  }

  @override
  Future<String> setModEnabled({
    required String instanceId,
    required String provider,
    required String projectId,
    required bool enabled,
  }) async {
    final mod = _mods[instanceId]
        ?.where((mod) => mod.provider == provider && mod.projectId == projectId)
        .firstOrNull;
    if (mod == null) {
      throw const LauncherException(
        'MOD_NOT_FOUND',
        'That mod is not installed.',
      );
    }
    mod.enabled = enabled;
    return _startModOperation(
      instanceId,
      enabled ? 'mod-enable' : 'mod-disable',
    );
  }

  @override
  Future<String> updateMods(String instanceId) async {
    if (_findInstance(instanceId) == null) {
      throw LauncherException(
        'INSTANCE_NOT_FOUND',
        'No instance "$instanceId".',
      );
    }
    return _startModOperation(instanceId, 'mod-update');
  }

  String _startModOperation(String instanceId, String kind) {
    _timer?.cancel();
    final operationId =
        '$kind:$instanceId:${DateTime.now().microsecondsSinceEpoch}';
    _operationId = operationId;
    _sequence = 0;
    _timer = Timer(const Duration(milliseconds: 180), () {
      _emit(
        Event(
          operationId: operationId,
          sequence: Int64(_nextSequence),
          occurredAtMs: Int64(_now),
          log: LogLine(level: 'info', message: 'Updating mods on $instanceId'),
        ),
      );
      _emit(
        Event(
          operationId: operationId,
          sequence: Int64(_nextSequence),
          occurredAtMs: Int64(_now),
          progress: Progress(
            stageKey: 'mods',
            stage: 'Mods applied',
            fraction: 1,
            completedFiles: Int64(1),
            totalFiles: Int64(1),
          ),
        ),
      );
      _emit(
        Event(
          operationId: operationId,
          sequence: Int64(_nextSequence),
          occurredAtMs: Int64(_now),
          finished: OperationFinished(status: 'succeeded'),
        ),
      );
      _operationId = null;
    });
    return operationId;
  }

  @override
  Future<InstallPlan> planInstall(String instanceId) async {
    await Future<void>.delayed(const Duration(milliseconds: 180));
    final instance = _findInstance(instanceId);
    if (instance == null) {
      throw LauncherException(
        'INSTANCE_NOT_FOUND',
        'No instance "$instanceId".',
      );
    }
    final plan = InstallPlan(
      planId: 'plan-${instance.id}-${DateTime.now().microsecondsSinceEpoch}',
      instanceId: instance.id,
      networkBytes: Int64(
        instance.gameVersion == '1.20.1' ? 428000000 : 608155425,
      ),
      sources: [
        Source(
          kind: 'net',
          prefix: 'https://piston-meta.mojang.com/',
          purpose: 'Minecraft version manifest',
        ),
        Source(
          kind: 'net',
          prefix: 'https://piston-data.mojang.com/',
          purpose: 'Client and asset index',
        ),
        Source(
          kind: 'net',
          prefix: 'https://libraries.minecraft.net/',
          purpose: 'Libraries and natives',
        ),
        Source(
          kind: 'net',
          prefix: 'https://resources.download.minecraft.net/',
          purpose: 'Assets',
        ),
        if (instance.loader.name.isNotEmpty)
          Source(
            kind: 'net',
            prefix: 'https://maven.fabricmc.net/',
            purpose: '${instance.loader.name} loader',
          ),
      ],
      stages: [
        Stage(
          stage: 1,
          steps: 7,
          payloadBytes: Int64(120000000),
          consent: 'download',
        ),
        Stage(
          stage: 2,
          steps: 3,
          payloadBytes: Int64(240000000),
          consent: 'verify',
        ),
        Stage(
          stage: 3,
          steps: 2,
          payloadBytes: Int64(0),
          consent: 'materialize',
        ),
      ],
    );
    _plans[plan.planId] = plan;
    return plan;
  }

  @override
  Future<String> startInstall({
    required InstallPlan plan,
    required Set<String> allowSources,
    required bool allowAllSources,
  }) async {
    if (!_plans.containsKey(plan.planId)) {
      throw const LauncherException(
        'PLAN_STALE',
        'This plan is no longer valid.',
      );
    }
    if (!allowAllSources && allowSources.isEmpty) {
      throw const LauncherException(
        'CONSENT_REQUIRED',
        'No download source was approved.',
      );
    }
    if (_findInstance(plan.instanceId) == null) {
      throw LauncherException(
        'INSTANCE_NOT_FOUND',
        'No instance "${plan.instanceId}".',
      );
    }
    return _startOperation(plan.instanceId, 'install');
  }

  @override
  Future<String> startLaunch({
    required String instanceId,
    required bool allowLaunch,
  }) async {
    final instance = _findInstance(instanceId);
    if (instance == null) {
      throw LauncherException(
        'INSTANCE_NOT_FOUND',
        'No instance "$instanceId".',
      );
    }
    if (!allowLaunch) {
      throw const LauncherException(
        'LAUNCH_CONSENT_REQUIRED',
        'Starting the game needs explicit approval.',
      );
    }
    if (!instance.installed) {
      throw const LauncherException(
        'NOT_INSTALLED',
        'Install this instance before launching it.',
      );
    }
    return _startOperation(instanceId, 'launch');
  }

  @override
  Future<bool> cancelOperation(String operationId) async {
    if (_operationId != operationId) return false;
    _timer?.cancel();
    _timer = null;
    _emit(
      Event(
        operationId: operationId,
        sequence: Int64(_nextSequence),
        occurredAtMs: Int64(_now),
        finished: OperationFinished(
          status: 'cancelled',
          error: 'Cancelled by the person.',
        ),
      ),
    );
    _operationId = null;
    return true;
  }

  @override
  Future<bool> respondPrompt({
    required String promptId,
    required bool confirmed,
    String value = '',
    int selectedIndex = -1,
  }) async {
    return promptId.isNotEmpty;
  }

  @override
  Stream<LauncherEvent> watchEvents() => _events.stream;

  @override
  Future<void> dispose() async {
    _timer?.cancel();
    await _events.close();
  }

  String _startOperation(String instanceId, String kind) {
    _timer?.cancel();
    final operationId =
        '$kind:$instanceId:${DateTime.now().microsecondsSinceEpoch}';
    _operationId = operationId;
    _sequence = 0;

    // Let the caller retain the returned operation id before the first event
    // arrives; a real stream can replay it, but the in-process fake should not
    // exercise a race the UI is not supposed to see.
    Timer.run(() {
      _emit(
        Event(
          operationId: operationId,
          sequence: Int64(_nextSequence),
          occurredAtMs: Int64(_now),
          log: LogLine(
            level: 'info',
            message: kind == 'install'
                ? 'Preparing ${_findInstance(instanceId)!.name}'
                : 'Starting ${_findInstance(instanceId)!.name}',
          ),
        ),
      );
    });

    if (kind == 'launch') {
      _runLaunch(operationId, instanceId);
    } else {
      _runInstall(operationId, instanceId);
    }
    return operationId;
  }

  void _runInstall(String operationId, String instanceId) {
    var tick = 0;
    const totalTicks = 28;
    _timer = Timer.periodic(installStep, (timer) {
      tick++;
      final fraction = (tick / totalTicks).clamp(0.0, 1.0);
      final plan = _plans.values
          .where((candidate) => candidate.instanceId == instanceId)
          .lastOrNull;
      final totalBytes = plan?.networkBytes.toInt() ?? 0;
      final stage = fraction < 0.62
          ? 'Downloading game files'
          : fraction < 0.86
          ? 'Verifying content'
          : fraction < 0.97
          ? 'Materializing instance'
          : 'Sealing install';
      _emit(
        Event(
          operationId: operationId,
          sequence: Int64(_nextSequence),
          occurredAtMs: Int64(_now),
          progress: Progress(
            stageKey: fraction < 0.62
                ? 'download'
                : fraction < 0.86
                ? 'verify'
                : 'materialize',
            stage: stage,
            fraction: fraction,
            completedFiles: Int64((4200 * fraction).round()),
            totalFiles: Int64(4200),
            completedBytes: Int64((totalBytes * fraction).round()),
            totalBytes: Int64(totalBytes),
            currentItem: fraction < 0.62
                ? 'assets/objects/${tick.toString().padLeft(2, '0')}'
                : null,
          ),
        ),
      );
      if (fraction >= 1.0) {
        timer.cancel();
        _timer = null;
        _markInstalled(instanceId);
        _emit(
          Event(
            operationId: operationId,
            sequence: Int64(_nextSequence),
            occurredAtMs: Int64(_now),
            finished: OperationFinished(status: 'succeeded'),
          ),
        );
        _operationId = null;
      }
    });
  }

  void _runLaunch(String operationId, String instanceId) {
    var tick = 0;
    _timer = Timer.periodic(launchStep, (timer) {
      tick++;
      if (tick <= 3) {
        final messages = [
          'Resolving Java runtime',
          'Assembling classpath',
          'Waiting for the game process',
        ];
        _emit(
          Event(
            operationId: operationId,
            sequence: Int64(_nextSequence),
            occurredAtMs: Int64(_now),
            log: LogLine(level: 'info', message: messages[tick - 1]),
          ),
        );
        return;
      }
      timer.cancel();
      _timer = null;
      _emit(
        Event(
          operationId: operationId,
          sequence: Int64(_nextSequence),
          occurredAtMs: Int64(_now),
          log: LogLine(
            level: 'info',
            message: 'Game exited cleanly (exit code 0).',
          ),
        ),
      );
      _emit(
        Event(
          operationId: operationId,
          sequence: Int64(_nextSequence),
          occurredAtMs: Int64(_now),
          finished: OperationFinished(status: 'succeeded', exitCode: Int64(0)),
        ),
      );
      _operationId = null;
    });
  }

  void _emit(Event event) {
    if (!_events.isClosed) _events.add(event);
  }

  Instance? _findInstance(String id) {
    for (final game in _overview.games) {
      for (final instance in game.instances) {
        if (instance.id == id) return instance;
      }
    }
    return null;
  }

  void _markInstalled(String id) {
    for (final game in _overview.games) {
      for (final instance in game.instances) {
        if (instance.id != id) continue;
        instance.installed = true;
        instance.pendingInstall = false;
        if (game.selectedInstanceId == id || game.selectedInstanceId.isEmpty) {
          game.selectedInstanceId = id;
          game.ready = true;
          game.summary = 'Ready to launch ${instance.name}';
          game.next = 'Launch ${instance.name}';
        }
      }
    }
  }

  static Overview _emptyOverview() {
    return Overview(
      schemaVersion: 1,
      games: [
        Game(
          id: 'eco:minecraft',
          name: 'Minecraft',
          ready: false,
          summary: 'No account',
          next: 'Create an offline account',
          steps: [
            Step(
              label: 'Account',
              done: false,
              command: 'Create an offline account',
            ),
          ],
        ),
        Game(
          id: 'eco:sunrise',
          name: 'Sunrise',
          ready: false,
          summary: 'No build installed',
          next: 'Install a build',
        ),
      ],
    );
  }

  static Overview _seedOverview() {
    final survival = Instance(
      id: 'survival',
      name: 'Survival',
      gameId: 'eco:minecraft',
      gameVersion: '1.21.1',
      selected: true,
      installed: true,
      accountId: 'offline:steve',
    );
    final fabricLab = Instance(
      id: 'fabric-lab',
      name: 'Fabric Lab',
      gameId: 'eco:minecraft',
      gameVersion: '1.20.1',
      selected: false,
      installed: false,
      accountId: 'offline:steve',
      loader: Loader(
        uid: 'net.fabricmc.fabric-loader',
        name: 'Fabric',
        version: '0.16.10',
      ),
    );
    return Overview(
      schemaVersion: 1,
      selectedAccountId: 'offline:steve',
      accounts: [
        Account(
          id: 'offline:steve',
          provider: 'offline',
          username: 'Steve',
          offline: true,
          selected: true,
        ),
      ],
      games: [
        Game(
          id: 'eco:minecraft',
          name: 'Minecraft',
          ready: true,
          summary: 'Ready to play Survival',
          next: 'Launch Survival',
          selectedAccountId: 'offline:steve',
          selectedInstanceId: 'survival',
          steps: [
            Step(label: 'Account', done: true),
            Step(label: 'Instance', done: true),
            Step(label: 'Installed', done: true),
            Step(label: 'Ready to play', done: true),
          ],
          instances: [survival, fabricLab],
        ),
        Game(
          id: 'eco:sunrise',
          name: 'Sunrise',
          ready: false,
          summary: 'No build installed',
          next: 'Install a build',
          steps: [
            Step(
              label: 'Build installed',
              done: false,
              command: 'Download the game',
            ),
          ],
        ),
      ],
    );
  }
}

extension<T> on Iterable<T> {
  T? get firstOrNull => isEmpty ? null : first;
  T? get lastOrNull => isEmpty ? null : last;
}
