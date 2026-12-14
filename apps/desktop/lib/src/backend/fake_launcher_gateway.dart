import 'dart:async';
import 'dart:convert';

import 'package:fixnum/fixnum.dart';
import 'package:rook_desktop/src/backend/launcher_gateway.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';

/// An in-process fake of the v2 protocol. It exercises the same overview ->
/// command -> event flow as the real daemon, but never touches the network,
/// disk or a game process. It intentionally simulates three modules so the
/// shell's module-neutral behavior is testable.
class FakeLauncherGateway implements LauncherGateway {
  FakeLauncherGateway({
    this.commandStep = const Duration(milliseconds: 160),
    this.doctorHealthy = true,
    bool seeded = true,
    Overview? overview,
  }) : _overview = overview ?? (seeded ? _seedOverview() : _emptyOverview());

  final Duration commandStep;
  final bool doctorHealthy;
  final StreamController<LauncherEvent> _events =
      StreamController<LauncherEvent>.broadcast();
  final Map<String, String> _bindings = {};
  final Map<String, String> _settings = {};
  String? _appliedAssetId;
  final List<List<String>> startedCommands = [];
  final List<List<String>> runCommands = [];
  final List<Map<String, Object?>> promptAnswers = [];
  String? _pendingPromptId;
  final Overview _overview;

  /// Retained operations in insertion order (oldest first) plus their retained
  /// event history, mirroring the daemon's bounded replay cache.
  static const int _maxOperations = 32;
  static const int _maxEventsPerOperation = 128;
  final Map<String, OperationSummary> _summaries = {};
  final Map<String, List<LauncherEvent>> _history = {};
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
      daemonVersion: 'fake-0.2.0',
      schemaVersion: 1,
    );
  }

  @override
  Future<Overview> getOverview() async {
    await Future<void>.delayed(const Duration(milliseconds: 220));
    return _overview.copy();
  }

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    runCommands.add(List<String>.from(argv));
    await Future<void>.delayed(const Duration(milliseconds: 40));
    if (argv.isEmpty) {
      return CommandResult(succeeded: false, error: 'A command is required.');
    }
    final command = argv.join(' ');
    if (argv.length == 1 && argv[0] == 'commands') {
      return _commandSuccess(
        fields: [
          CommandField(label: 'Commands', value: '${_fakeCatalog().length}'),
          for (final entry in _fakeCatalog())
            CommandField(
              label: (entry['path'] as List).join(' '),
              value: entry['summary'] as String? ?? '',
            ),
        ],
        payload: {'commands': _fakeCatalog()},
      );
    }
    if (argv.length >= 2 && argv[0] == 'library') {
      return _fakeLibraryCommand(argv);
    }
    if (argv.length >= 2 && argv[0] == 'stats') {
      return _fakeStatsCommand(argv);
    }
    if (argv.length >= 2 && argv[0] == 'asset') {
      const themePayload =
          '{"colors":{"primary":"#7CE7A0","surface":"#090C0A"}}';
      const localePayload =
          '{"locale":"de-DE","strings":{"back":"Zurück","cancel":"Abbrechen"}}';
      final assets = [
        {
          'id': 'theme.night',
          'version': '1.0.0',
          'kind': 'theme',
          'displayName': 'Night',
          'root': '/tmp/rook/assets/theme.night/1.0.0',
          'entry': 'theme.json',
          'payloadJson': themePayload,
        },
        {
          'id': 'locale.de',
          'version': '1.0.0',
          'kind': 'locale',
          'displayName': 'Deutsch',
          'root': '/tmp/rook/assets/locale.de/1.0.0',
          'entry': 'locale.json',
          'payloadJson': localePayload,
        },
      ];
      Map<String, Object?>? current() {
        final id = _appliedAssetId;
        if (id == null) return null;
        for (final asset in assets) {
          if (asset['id'] == id) return asset;
        }
        return null;
      }

      if (argv.length == 2 && argv[1] == 'list') {
        return _commandSuccess(
          fields: [CommandField(label: 'Assets', value: '${assets.length}')],
          payload: {'assets': assets, 'current': current()},
          payloadType: 'AssetPackageList',
        );
      }
      if (argv.length == 2 && argv[1] == 'current') {
        return _commandSuccess(
          fields: [
            CommandField(label: 'Current', value: _appliedAssetId ?? 'none'),
          ],
          payload: {'current': current()},
          payloadType: 'AssetPackageInfo',
        );
      }
      if (argv.length == 3 && argv[1] == 'apply') {
        final id = argv[2];
        if (!assets.any((asset) => asset['id'] == id)) {
          return CommandResult(
            succeeded: false,
            error: 'No installed asset package has id \'$id\'.',
          );
        }
        _appliedAssetId = id;
        return _commandSuccess(
          fields: [CommandField(label: 'Applied', value: id)],
          payload: current(),
          payloadType: 'AssetPackageInfo',
        );
      }
    }
    if (argv.length >= 2 && argv[0] == 'settings') {
      const defaults = <String, (String, String, List<String>, String)>{
        'modules.trust-mode': (
          'permissive',
          'Module trust policy applied at startup.',
          ['permissive', 'pinned'],
          'permissive',
        ),
        'registry.url': (
          '',
          'Registry index URL; empty uses the official primary and mirror.',
          [],
          '',
        ),
        'updates.channel': (
          'stable',
          'Launcher update channel.',
          ['stable', 'beta'],
          'stable',
        ),
        'launch.consent': (
          'required',
          'Whether launching a game asks for explicit consent.',
          ['required', 'off'],
          'required',
        ),
      };
      Map<String, Object?> view(String key) {
        final definition = defaults[key]!;
        final value = _settings[key] ?? definition.$1;
        return {
          'key': key,
          'value': value,
          'source': _settings.containsKey(key) ? 'store' : 'default',
          'default': definition.$4,
          'description': definition.$2,
          'allowed': definition.$3,
        };
      }

      if (argv.length >= 2 && argv[1] == 'list') {
        return _commandSuccess(
          fields: [
            for (final key in defaults.keys)
              CommandField(label: key, value: view(key)['value']! as String),
          ],
          payload: {
            'settings': [for (final key in defaults.keys) view(key)],
          },
          payloadType: 'LauncherSettingsList',
        );
      }
      if (argv.length >= 3 && argv[1] == 'get') {
        final key = argv[2];
        if (!defaults.containsKey(key)) {
          return CommandResult(
            succeeded: false,
            error: 'Unknown setting: $key',
            diagnostics: [
              Diagnostic(
                code: 'SETTINGS_UNKNOWN_KEY',
                severity: 'error',
                message: 'Unknown setting: $key',
              ),
            ],
          );
        }
        return _commandSuccess(
          fields: [
            CommandField(label: key, value: view(key)['value']! as String),
          ],
          payload: view(key),
          payloadType: 'LauncherSettingView',
        );
      }
      if (argv.length >= 4 && argv[1] == 'set') {
        final key = argv[2];
        final value = argv[3];
        final definition = defaults[key];
        if (definition == null) {
          return CommandResult(
            succeeded: false,
            error: 'Unknown setting: $key',
            diagnostics: [
              Diagnostic(
                code: 'SETTINGS_UNKNOWN_KEY',
                severity: 'error',
                message: 'Unknown setting: $key',
              ),
            ],
          );
        }
        if (definition.$3.isNotEmpty && !definition.$3.contains(value)) {
          return CommandResult(
            succeeded: false,
            error: 'Invalid value for $key',
            diagnostics: [
              Diagnostic(
                code: 'SETTINGS_INVALID_VALUE',
                severity: 'error',
                message: 'Invalid value for $key',
                hint: 'Expected one of: ${definition.$3.join(', ')}.',
              ),
            ],
          );
        }
        _settings[key] = value;
        return _commandSuccess(
          fields: [CommandField(label: key, value: value)],
          payload: view(key),
          payloadType: 'LauncherSettingView',
        );
      }
    }
    if (argv.length >= 3 &&
        argv[0] == 'account' &&
        argv[1] == 'login' &&
        argv[2] == 'offline') {
      final name = _flagValue(argv, '--name') ?? 'Player';
      final account = _ensureOfflineAccount(name);
      return _commandSuccess(
        fields: [
          CommandField(label: 'Account', value: account.id),
          CommandField(label: 'Username', value: account.username),
        ],
        payload: {
          'id': account.id,
          'provider': account.provider,
          'username': account.username,
          'offline': true,
          'selected': account.selected,
          'expiresAt': null,
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'account' && argv[1] == 'list') {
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
          'accounts': [
            for (final account in _overview.accounts)
              {
                'id': account.id,
                'provider': account.provider,
                'username': account.username,
                'profileId': null,
                'offline': account.offline,
                'selected': account.selected,
                'expiresAt': null,
              },
          ],
          'selectedAccountId': _overview.selectedAccountId,
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'account' && argv[1] == 'bindings') {
      return _commandSuccess(
        fields: [
          if (_overview.selectedAccountId.isNotEmpty)
            CommandField(label: 'default', value: _overview.selectedAccountId),
          for (final entry in _bindings.entries)
            CommandField(label: entry.key, value: entry.value),
        ],
        payload: {
          'bindings': [
            if (_overview.selectedAccountId.isNotEmpty)
              {'consumer': 'default', 'accountId': _overview.selectedAccountId},
            for (final entry in _bindings.entries)
              {'consumer': entry.key, 'accountId': entry.value},
          ],
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'daemon' && argv[1] == 'status') {
      return _commandSuccess(
        fields: [
          CommandField(label: 'Daemon', value: 'running'),
          CommandField(label: 'Socket', value: '/tmp/rook-fake.sock'),
        ],
        payload: {
          'listening': true,
          'socketPath': '/tmp/rook-fake.sock',
          'pid': null,
          'pidAlive': false,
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
      } else {
        _bindings[consumer] = target.id;
      }
      return _commandSuccess(
        payload: {'accountId': target.id, 'consumer': consumer ?? 'default'},
      );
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
                    'Automatic → /usr/lib/jvm/java-21-openjdk/bin/java'
                    '${instance.javaLabel.isNotEmpty ? ' (${instance.javaLabel})' : ''}',
              ),
        ],
      );
    }
    if (argv.isNotEmpty && argv[0] == 'doctor') {
      final doctor = <String, Object?>{
        'succeeded': doctorHealthy,
        'healthy': doctorHealthy,
        'truncated': false,
        'diagnostics': [
          {
            'area': 'product-state',
            'probe': 'product-state',
            'code': doctorHealthy
                ? 'product-state-ok'
                : 'product-state-warning',
            'severity': doctorHealthy ? 'information' : 'error',
            'remediation': null,
            'repairDisposition': 'none',
          },
        ],
      };
      if (doctorHealthy) {
        return _commandSuccess(data: doctor, payload: doctor);
      }
      return CommandResult(
        succeeded: false,
        error: 'the launcher core refused the command',
        payloadJson: jsonEncode(doctor),
        dataJson: jsonEncode(doctor),
        exitCode: 1,
      );
    }
    if (argv.length >= 2 && argv[0] == 'ops' && argv[1] == 'list') {
      return _commandSuccess(fields: const []);
    }
    if (argv.length >= 2 && argv[0] == 'module' && argv[1] == 'list') {
      return _commandSuccess(
        fields: [
          for (final module in _fakeModules())
            CommandField(
              label: module['id'] as String,
              value: module['version'] as String,
            ),
        ],
        payload: {
          'modules': _fakeModules(),
          'trustMode': 'permissive',
          'root': '/var/lib/rook/modules',
          'diagnostics': <String>[],
          'warning': 'Modules run as trusted code in the launcher process; signatures are admission control, not a sandbox.',
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'module' && argv[1] == 'audit') {
      return _commandSuccess(
        fields: [
          CommandField(label: 'Trust', value: 'permissive'),
          CommandField(label: 'Modules', value: '3'),
          CommandField(label: 'Healthy', value: 'yes'),
        ],
        payload: {
          'trustMode': 'permissive',
          'healthy': true,
          'warning': 'Modules run as trusted code in the launcher process; signatures are admission control, not a sandbox.',
          'modules': [
            {
              'id': 're:core',
              'verification': 'digest-only',
              'permissions': ['process', 'write'],
              'capabilities': ['launcher:runtime'],
            },
            {
              'id': 'eco:alpha',
              'verification': 'signed',
              'permissions': ['network', 'process'],
              'capabilities': ['game:alpha'],
            },
            {
              'id': 'eco:beta',
              'verification': 'unsigned',
              'permissions': <String>[],
            },
          ],
          'errors': <String>[],
        },
      );
    }
    if (argv.length >= 3 &&
        argv[0] == 'module' &&
        argv[1] == 'registry' &&
        argv[2] == 'list') {
      return _commandSuccess(
        fields: [
          CommandField(label: 'Registry', value: 'Fake official registry'),
          CommandField(label: 'Entries', value: '3'),
        ],
        payload: {
          'source': 'fake://registry',
          'name': 'Fake official registry',
          'issuedAt': '2026-11-28T00:00:00Z',
          'expiresAt': '2027-11-28T00:00:00Z',
          'stale': false,
          'warning': '',
          'sources': [
            {
              'name': 'Fake game source',
              'source': 'fake://registry/games',
              'stale': false,
              'warning': '',
            },
          ],
          'modules': _fakeRegistryModules(),
        },
      );
    }
    if (argv.length >= 2 && argv[0] == 'module' && argv[1] == 'verify') {
      final source = argv.length >= 3 ? argv[2] : '';
      return _commandSuccess(
        fields: [
          CommandField(label: 'Module', value: source),
          CommandField(label: 'Signature', value: 'valid'),
        ],
        payload: {'source': source, 'valid': true},
      );
    }
    return _commandSuccess(
      fields: [CommandField(label: 'Command', value: command)],
    );
  }

  @override
  Future<String> startCommand(List<String> argv) async {
    startedCommands.add(List<String>.from(argv));
    if (_operationId != null) {
      throw const LauncherException(
        'OPERATION_RUNNING',
        'Another operation is already running.',
      );
    }
    final id = 'command-$_nextSequence';
    _operationId = id;
    final command = argv.join(' ');
    _recordStart(id, 'rl $command');
    _emit(
      Event(
        operationId: id,
        sequence: Int64(_nextSequence),
        occurredAtMs: Int64(_now),
        log: LogLine(level: 'info', message: 'Running rl $command'),
      ),
    );
    if (argv.isNotEmpty && argv[0] == 'prompt') {
      _pendingPromptId = 'prompt-1';
      _emit(
        Event(
          operationId: id,
          sequence: Int64(_nextSequence),
          occurredAtMs: Int64(_now),
          prompt: PromptRequest(
            promptId: 'prompt-1',
            kind: argv.length > 1 ? argv[1] : 'ask',
            label: 'Pick a loader',
            defaultText: 'Steve',
            defaultIndex: 1,
            options: ['vanilla', 'fabric'],
            requiresAnswer: true,
          ),
        ),
      );
      return id;
    }
    _timer = Timer(commandStep, () {
      if (_operationId != id) return;
      final login =
          argv.length >= 3 && argv[0] == 'account' && argv[1] == 'login';
      CommandResult result;
      if (login) {
        final provider = argv[2];
        if (provider == 'offline') {
          final account = _ensureOfflineAccount(
            _flagValue(argv, '--name') ?? 'Player',
          );
          result = CommandResult(
            succeeded: true,
            fields: [
              CommandField(label: 'Account', value: account.id),
              CommandField(label: 'Username', value: account.username),
            ],
            payloadJson: jsonEncode({
              'id': account.id,
              'provider': 'offline',
              'username': account.username,
              'offline': true,
              'selected': account.selected,
            }),
          );
        } else {
          _emit(
            Event(
              operationId: id,
              sequence: Int64(_nextSequence),
              occurredAtMs: Int64(_now),
              log: LogLine(
                level: 'info',
                message:
                    'Open: https://example.invalid/device and enter FAKE-CODE',
              ),
            ),
          );
          result = CommandResult(
            succeeded: false,
            error: 'The fake backend does not complete online sign-in.',
            exitCode: 1,
          );
        }
      } else {
        result = CommandResult(
          succeeded: true,
          fields: [CommandField(label: 'Command', value: command)],
        );
      }
      _emitCommand(id, result);
      _finish(id, result.succeeded);
    });
    return id;
  }

  @override
  Future<bool> cancelOperation(String operationId) async {
    if (_operationId != operationId) return false;
    _timer?.cancel();
    _timer = null;
    _operationId = null;
    _emit(
      Event(
        operationId: operationId,
        sequence: Int64(_nextSequence),
        occurredAtMs: Int64(_now),
        finished: OperationFinished(
          status: 'cancelled',
          error: 'Cancelled by the person.',
          exitCode: Int64(1),
        ),
      ),
    );
    _completeSummary(operationId, 'cancelled');
    return true;
  }

  @override
  Future<bool> answerPrompt({
    required String operationId,
    required String promptId,
    bool? confirmed,
    String? text,
    int? selectedIndex,
  }) async {
    promptAnswers.add({
      'operationId': operationId,
      'promptId': promptId,
      'confirmed': confirmed,
      'text': text,
      'selectedIndex': selectedIndex,
    });
    if (_pendingPromptId != promptId || _operationId != operationId) {
      return false;
    }
    _pendingPromptId = null;
    _timer?.cancel();
    _timer = null;
    _operationId = null;
    _emitCommand(
      operationId,
      CommandResult(
        succeeded: true,
        fields: [CommandField(label: 'Answer', value: text ?? '')],
      ),
    );
    _finish(operationId, true);
    return true;
  }

  @override
  Future<List<OperationSummary>> listOperations() async {
    return [
      for (final summary in _summaries.values.toList().reversed)
        OperationSummary.fromBuffer(summary.writeToBuffer()),
    ];
  }

  @override
  Stream<LauncherEvent> watchEvents({
    String operationId = '',
    int afterSequence = 0,
  }) {
    if (operationId.isEmpty) {
      return _events.stream.where((event) => event.sequence > afterSequence);
    }
    final replay = (_history[operationId] ?? const <LauncherEvent>[])
        .where((event) => event.sequence > afterSequence)
        .toList(growable: false);
    final live = _events.stream.where(
      (event) =>
          event.operationId == operationId && event.sequence > afterSequence,
    );
    return _replayThenLive(replay, live);
  }

  static Stream<LauncherEvent> _replayThenLive(
    List<LauncherEvent> replay,
    Stream<LauncherEvent> live,
  ) async* {
    yield* Stream<LauncherEvent>.fromIterable(replay);
    yield* live;
  }

  @override
  Future<void> dispose() async {
    _timer?.cancel();
    await _events.close();
  }

  Account _ensureOfflineAccount(String name) {
    final id = 'offline:${name.toLowerCase()}';
    var account = _overview.accounts
        .where((candidate) => candidate.id == id)
        .firstOrNull;
    if (account != null) return account;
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
    return account;
  }

  void _emit(Event event) {
    final history = _history.putIfAbsent(
      event.operationId,
      () => <LauncherEvent>[],
    );
    history.add(event);
    if (history.length > _maxEventsPerOperation) history.removeAt(0);
    final summary = _summaries[event.operationId];
    if (summary != null && event.sequence > summary.lastSequence) {
      summary.lastSequence = event.sequence;
    }
    if (!_events.isClosed) _events.add(event);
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

  void _finish(String id, bool succeeded) {
    _operationId = null;
    _timer = null;
    final status = succeeded ? 'succeeded' : 'failed';
    _emit(
      Event(
        operationId: id,
        sequence: Int64(_nextSequence),
        occurredAtMs: Int64(_now),
        finished: OperationFinished(
          status: status,
          exitCode: Int64(succeeded ? 0 : 1),
        ),
      ),
    );
    _completeSummary(id, status);
  }

  void _recordStart(String id, String label) {
    _summaries[id] = OperationSummary(
      operationId: id,
      label: label,
      status: 'running',
      startedAtMs: Int64(_now),
      finishedAtMs: Int64(0),
      lastSequence: Int64(0),
    );
    if (_summaries.length > _maxOperations) {
      final oldest = _summaries.keys.first;
      _summaries.remove(oldest);
      _history.remove(oldest);
    }
  }

  void _completeSummary(String id, String status) {
    final summary = _summaries[id];
    if (summary == null) return;
    summary.status = status;
    summary.finishedAtMs = Int64(_now);
  }

  String? _flagValue(List<String> argv, String flag) {
    final index = argv.indexOf(flag);
    return index >= 0 && index + 1 < argv.length ? argv[index + 1] : null;
  }

  CommandResult _fakeStatsCommand(List<String> argv) {
    final action = argv.length > 1 ? argv[1] : 'summary';
    final games = _overview.games
        .where((game) => game.playStats != null)
        .toList();
    final payloadGames = [
      for (final game in games)
        {
          'gameId': game.id,
          'gameName': game.name,
          'totalSeconds': game.playStats!.totalSeconds,
          'sessionCount': game.playStats!.sessionCount,
          'firstPlayedAt': game.playStats!.firstPlayedAt,
          'lastPlayedAt': game.playStats!.lastPlayedAt,
          'lastSessionSeconds': game.playStats!.lastSessionSeconds,
          'longestSessionSeconds': game.playStats!.longestSessionSeconds,
          'instances': const <Object>[],
          'currentSession': null,
        },
    ];
    if (action == 'game') {
      final id = argv.length > 2 ? argv[2] : '';
      final game = games.where((item) => item.id == id).firstOrNull;
      if (game == null) {
        return CommandResult(succeeded: false, error: 'No play time for $id.');
      }
      return _commandSuccess(
        fields: [CommandField(label: 'Game', value: game.name)],
        payload: payloadGames.firstWhere((item) => item['gameId'] == id),
        payloadType: 'GameStats',
      );
    }
    if (action == 'sessions' || action == 'current') {
      return _commandSuccess(
        fields: [CommandField(label: 'Sessions', value: '0')],
        payload: {'sessions': const <Object>[]},
        payloadType: 'PlaySessionList',
      );
    }
    if (action == 'clear') {
      return _commandSuccess(
        fields: [CommandField(label: 'Cleared', value: 'play-time history')],
        payload: {'sessions': 0, 'games': 0},
        payloadType: 'PlayStatsClearView',
      );
    }
    return _commandSuccess(
      fields: [
        CommandField(
          label: 'Total',
          value: formatPlaySeconds(
            payloadGames.fold<int>(
              0,
              (sum, item) => sum + (item['totalSeconds']! as int),
            ),
          ),
        ),
      ],
      payload: {
        'totalSeconds': payloadGames.fold<int>(
          0,
          (sum, item) => sum + (item['totalSeconds']! as int),
        ),
        'todaySeconds': 0,
        'weekSeconds': 3600,
        'monthSeconds': 7320,
        'gameCount': payloadGames.length,
        'sessionCount': payloadGames.fold<int>(
          0,
          (sum, item) => sum + (item['sessionCount']! as int),
        ),
        'games': payloadGames,
        'running': const <Object>[],
      },
      payloadType: 'PlayStatsSummary',
    );
  }

  CommandResult _fakeLibraryCommand(List<String> argv) {
    final action = argv.length > 1 ? argv[1] : '';
    if (action == 'list') {
      final games = _fakeLibraryGames();
      return _commandSuccess(
        fields: [CommandField(label: 'Games', value: '${games.length}')],
        payload: {'games': games, 'total': games.length},
        payloadType: 'LocalGameList',
      );
    }
    if (action == 'status') {
      final id = argv.length > 2 ? argv[2] : '';
      final game = _fakeLibraryGames()
          .where((entry) => entry['id'] == id)
          .firstOrNull;
      if (game == null) {
        return CommandResult(
          succeeded: false,
          error: 'No local game with id $id.',
          diagnostics: [
            Diagnostic(
              code: 'library.not-found',
              severity: 'error',
              message: 'No local game with id $id.',
            ),
          ],
        );
      }
      return _commandSuccess(
        fields: [CommandField(label: 'Name', value: '${game['name']}')],
        payload: _fakeLibraryDetail(game),
        payloadType: 'LocalGameStatus',
      );
    }
    if (action == 'play') {
      final id = argv.length > 2 ? argv[2] : '';
      return _commandSuccess(
        fields: [
          CommandField(label: 'Game', value: id),
          CommandField(label: 'Supervised', value: 'true'),
        ],
        payload: {
          'accepted': true,
          'preview': false,
          'action': 'play',
          'id': id,
          'supervised': true,
          'operationId': 'fake-library-play',
        },
        payloadType: 'LocalGameActionResult',
      );
    }
    if (action == 'set') {
      return _commandSuccess(
        fields: [
          CommandField(label: 'Game', value: argv.length > 2 ? argv[2] : ''),
        ],
        payload: {'accepted': true, 'preview': false, 'action': 'set'},
        payloadType: 'LocalGameActionResult',
      );
    }
    return _commandSuccess(
      fields: [CommandField(label: 'Action', value: action)],
      payload: {'accepted': true, 'preview': false, 'action': action},
    );
  }

  List<Map<String, Object?>> _fakeLibraryGames() => const [
    {
      'id': 'hades',
      'name': 'Hades',
      'sortName': 'Hades',
      'year': 2020,
      'developer': 'Supergiant Games',
      'platform': 'Linux',
      'genres': ['Action', 'Roguelike'],
      'categories': ['Action'],
      'tags': ['favorite'],
      'runner': 'native',
      'runnerKind': 'native',
      'profileCount': 2,
      'favorite': true,
      'hidden': false,
      'ready': true,
      'summary': 'Ready; starts the executable directly.',
      'lastLaunchedAt': '2026-11-30T19:20:00+00:00',
      'playtimeSeconds': 7320,
      'artworkPath': '',
    },
    {
      'id': 'skyrim',
      'name': 'Skyrim',
      'sortName': 'Skyrim',
      'year': 2011,
      'developer': 'Bethesda Game Studios',
      'platform': 'Windows',
      'genres': ['RPG'],
      'categories': ['RPG'],
      'tags': ['wine'],
      'runner': 'wine',
      'runnerKind': 'wine',
      'profileCount': 1,
      'favorite': false,
      'hidden': false,
      'ready': true,
      'summary': 'Ready; starts through wine.',
      'lastLaunchedAt': '',
      'playtimeSeconds': 0,
      'artworkPath': '',
    },
    {
      'id': 'retro-rom',
      'name': 'Retro ROM',
      'sortName': 'Retro ROM',
      'year': 1994,
      'developer': '',
      'platform': 'SNES',
      'genres': ['Platformer'],
      'categories': ['RetroArch'],
      'tags': ['emulator'],
      'runner': 'retroarch',
      'runnerKind': 'emulator',
      'profileCount': 1,
      'favorite': false,
      'hidden': false,
      'ready': false,
      'summary': 'ROM or core is missing.',
      'lastLaunchedAt': '',
      'playtimeSeconds': 0,
      'artworkPath': '',
    },
  ];

  Map<String, Object?> _fakeLibraryDetail(Map<String, Object?> game) {
    final wine = game['id'] == 'skyrim';
    final id = game['id'] as String;
    return {
      ...game,
      'description': wine
          ? 'A local Wine recipe imported for the fake surface.'
          : 'A local library recipe shown by the desktop fake.',
      'notes': '',
      'logoPath': '',
      'logoFound': false,
      'coverPath': '',
      'coverFound': false,
      'publisher': '',
      'runnerId': '',
      'wineArch': wine ? 'win64' : '',
      'dllOverrides': wine ? ['d3d11'] : <String>[],
      'wrappers': <String>[],
      'executable': wine ? r'C:\Games\Skyrim\TESV.exe' : '/bin/true',
      'workingDirectory': wine ? r'C:\Games\Skyrim' : '/tmp',
      'prefix': wine ? '~/.wine/skyrim' : '',
      'arguments': wine ? '-windowed' : '--fake',
      'environmentKeys': wine ? ['WINEPREFIX', 'WINEARCH'] : <String>[],
      'executableFound': true,
      'runnerFound': true,
      'workingDirectoryFound': true,
      'prefixFound': wine,
      'ready': game['ready'],
      'next': wine ? 'rl library play skyrim --allow-launch' : '',
      'command': wine
          ? r'wine C:\Games\Skyrim\TESV.exe -windowed'
          : '/bin/true --fake',
      'defaultProfileId': 'default',
      'selectedProfileId': 'default',
      'addedAt': '2026-11-20T12:00:00+00:00',
      'launchCount': game['playtimeSeconds'] == 0 ? 0 : 3,
      'profiles': [
        {
          'id': 'default',
          'name': 'Default',
          'runner': game['runner'],
          'runnerKind': game['runnerKind'],
          'runnerId': '',
          'wineArch': wine ? 'win64' : '',
          'dllOverrides': wine ? ['d3d11'] : <String>[],
          'wrappers': <String>[],
          'executable': wine ? r'C:\Games\Skyrim\TESV.exe' : '/bin/true',
          'workingDirectory': wine ? r'C:\Games\Skyrim' : '/tmp',
          'prefix': wine ? '~/.wine/skyrim' : '',
          'arguments': wine ? '-windowed' : '--fake',
          'environmentKeys': wine ? ['WINEPREFIX', 'WINEARCH'] : <String>[],
          'executableFound': true,
          'runnerFound': true,
          'workingDirectoryFound': true,
          'prefixFound': wine,
          'ready': game['ready'],
          'isDefault': true,
          'summary': game['summary'],
          'command': wine
              ? r'wine C:\Games\Skyrim\TESV.exe -windowed'
              : '/bin/true --fake',
        },
        if (id == 'hades')
          {
            'id': 'modded',
            'name': 'Modded',
            'runner': 'native',
            'runnerKind': 'native',
            'runnerId': '',
            'wineArch': '',
            'dllOverrides': <String>[],
            'wrappers': <String>[],
            'executable': '/bin/true',
            'workingDirectory': '/tmp',
            'prefix': '',
            'arguments': '--modded',
            'environmentKeys': <String>[],
            'executableFound': true,
            'runnerFound': true,
            'workingDirectoryFound': true,
            'prefixFound': false,
            'ready': true,
            'isDefault': false,
            'summary': 'Ready; starts the executable directly.',
            'command': '/bin/true --modded',
          },
      ],
    };
  }

  CommandResult _commandSuccess({
    List<CommandField> fields = const [],
    Map<String, Object?>? payload,
    Map<String, Object?>? data,
    String payloadType = '',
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
      payloadType: payloadType,
      schemaVersion: payloadType.isEmpty ? 0 : 2,
    );
  }

  List<Map<String, Object?>> _fakeCatalog() => [
    {
      'id': 're.modules/asset.list',
      'path': ['asset', 'list'],
      'summary': 'List installed theme and locale packages',
      'description': 'Read data-only packages and the selected one.',
      'examples': ['rl asset list'],
      'execution': 'read-only',
      'params': <Object>[],
    },
    {
      'id': 're.modules/asset.apply',
      'path': ['asset', 'apply'],
      'summary': 'Apply a theme or locale package',
      'description': 'Select a data-only package for the desktop to apply.',
      'examples': ['rl asset apply theme.night'],
      'execution': 'write',
      'params': [
        _param('id', 'Argument', required: true, help: 'Installed asset package id.'),
      ],
    },
    {
      'id': 're.product/library.list',
      'path': ['library', 'list'],
      'summary': 'List local games',
      'description': 'Read the local library collection.',
      'examples': ['rl library list'],
      'execution': 'read-only',
      'params': <Object>[],
    },
    {
      'id': 're.product/library.status',
      'path': ['library', 'status'],
      'summary': 'Show a local game',
      'description': 'Read one local recipe, its profiles and readiness.',
      'examples': ['rl library status hades'],
      'execution': 'read-only',
      'params': [
        _param(
          'id',
          'Argument',
          required: true,
          position: 0,
          help: 'Local game id.',
        ),
      ],
    },
    {
      'id': 're.product/library.play',
      'path': ['library', 'play'],
      'summary': 'Play a local game',
      'description': 'Submit a supervised launch to the daemon.',
      'examples': ['rl library play hades --allow-launch'],
      'execution': 'long-running',
      'params': [
        _param(
          'id',
          'Argument',
          required: true,
          position: 0,
          help: 'Local game id.',
        ),
        _param(
          'allow-launch',
          'Flag',
          longName: '--allow-launch',
          help: 'Actually launch the game.',
          effect: 'process',
        ),
        _param(
          'background',
          'Flag',
          longName: '--background',
          help: 'Return after the daemon accepts the launch.',
        ),
      ],
    },
    {
      'id': 're.product/library.add',
      'path': ['library', 'add'],
      'summary': 'Add a local game',
      'description': 'Store a local launch recipe.',
      'examples': ['rl library add demo --name Demo --executable /bin/true'],
      'params': [
        _param(
          'id',
          'Argument',
          required: true,
          position: 0,
          help: 'Local game id.',
        ),
        _param(
          'name',
          'Option',
          required: true,
          longName: '--name',
          help: 'Display name.',
        ),
        _param(
          'executable',
          'Option',
          required: true,
          longName: '--executable',
          help: 'Game executable.',
          effect: 'process',
        ),
      ],
    },
    {
      'id': 're.product/library.import',
      'path': ['library', 'import'],
      'summary': 'Import local games',
      'description': 'Scan another launcher without modifying it.',
      'examples': ['rl library import --from heroic'],
      'params': [
        _param(
          'from',
          'Option',
          required: true,
          longName: '--from',
          help: 'Import source.',
        ),
        _param('yes', 'Flag', longName: '--yes', help: 'Write the recipes.'),
      ],
    },
    {
      'id': 're.product/library.install.run',
      'path': ['library', 'install', 'run'],
      'summary': 'Run an installer recipe',
      'description': 'Plan, consent and execute an installer recipe.',
      'examples': [
        'rl library install run recipe.yaml --install-dir ~/Games/Demo --yes',
      ],
      'params': [
        _param(
          'recipe',
          'Argument',
          required: true,
          position: 0,
          help: 'Recipe file.',
        ),
        _param(
          'install-dir',
          'Option',
          longName: '--install-dir',
          help: 'Install root.',
          effect: 'write',
        ),
        _param(
          'yes',
          'Flag',
          longName: '--yes',
          help: 'Execute the plan.',
          effect: 'write',
        ),
      ],
    },
    {
      'id': 're.product/library.set',
      'path': ['library', 'set'],
      'summary': 'Update a local game',
      'description': 'Update only the recipe fields supplied.',
      'examples': ['rl library set hades --favorite'],
      'params': [
        _param(
          'id',
          'Argument',
          required: true,
          position: 0,
          help: 'Local game id.',
        ),
        _param(
          'favorite',
          'Flag',
          longName: '--favorite',
          help: 'Mark as favorite.',
        ),
        _param(
          'no-favorite',
          'Flag',
          longName: '--no-favorite',
          help: 'Clear favorite.',
        ),
        _param(
          'runner',
          'Option',
          longName: '--runner',
          help: 'Runner command.',
        ),
        _param('prefix', 'Option', longName: '--prefix', help: 'Wine prefix.'),
      ],
    },
    {
      'id': 're.product/minecraft.instance.create',
      'path': ['minecraft', 'instance', 'create'],
      'summary': 'Create a named Minecraft instance',
      'description': 'Records desired state only.',
      'examples': ['rl minecraft instance create Main --game-version 1.21.1'],
      'params': [
        _param(
          'name',
          'Argument',
          required: true,
          position: 0,
          help: 'A name.',
        ),
        _param(
          'game-version',
          'Option',
          required: true,
          longName: 'game-version',
          help: 'Minecraft version.',
        ),
        _param(
          'loader',
          'Option',
          enumValues: ['fabric', 'quilt', 'forge', 'neoforge', 'liteloader'],
        ),
        _param('loader-version', 'Option', longName: 'loader-version'),
      ],
    },
    _command('minecraft', 'instance', 'list'),
    {
      'id': 're.product/minecraft.instance.install',
      'path': ['minecraft', 'instance', 'install'],
      'summary': 'Install a Minecraft instance',
      'description': 'Download and assemble an instance.',
      'examples': <String>[],
      'execution': 'long-running',
      'preflight': 're.product/minecraft.instance.plan',
      'params': [
        _param('instance', 'Argument', position: 0, help: 'Instance.'),
        _param(
          'allow-sources',
          'Option',
          longName: '--allow-sources',
          help: 'Allow downloads.',
          effect: 'network',
        ),
      ],
    },
    {
      'id': 're.product/minecraft.instance.plan',
      'path': ['minecraft', 'instance', 'plan'],
      'summary': 'Plan an instance install',
      'description': null,
      'examples': <String>[],
      'execution': 'read-only',
      'params': [
        _param('instance', 'Argument', position: 0, help: 'Instance.'),
      ],
    },
    _command('minecraft', 'java', 'list'),
    _command('minecraft', 'play'),
    _command('sunrise', 'status'),
    _command('sunrise', 'setup'),
    {
      'id': 're.product/sunrise.play',
      'path': ['sunrise', 'play'],
      'summary': 'Play a Sunrise instance',
      'description': null,
      'examples': <String>[],
      'params': [
        _param('instance', 'Argument', position: 0, help: 'Instance.'),
        _param(
          'allow-launch',
          'Flag',
          longName: '--allow-launch',
          help: 'Actually start the game.',
          effect: 'process',
        ),
        _param(
          'offline',
          'Flag',
          longName: '--offline',
          help: 'Use an offline profile.',
        ),
        _param(
          'username',
          'Option',
          longName: '--username',
          help: 'Offline player name.',
        ),
      ],
    },
    _command('terraria', 'world', 'list'),
    _command('commands'),
    {
      'id': 're.product/module.list',
      'path': ['module', 'list'],
      'summary': 'List installed modules',
      'description': null,
      'examples': <String>[],
      'execution': 'read-only',
      'params': <Object>[],
    },
    {
      'id': 're.product/module.audit',
      'path': ['module', 'audit'],
      'summary': 'Audit module manifests without loading them',
      'description': null,
      'examples': ['rl module audit'],
      'execution': 'read-only',
      'params': <Object>[],
    },
    {
      'id': 're.product/module.install',
      'path': ['module', 'install'],
      'summary': 'Install a module from a source',
      'description': 'Installs and then requires a restart to load.',
      'examples': ['rl module install ./module --replace'],
      'execution': 'long-running',
      'params': [
        _param(
          'source',
          'Argument',
          required: true,
          position: 0,
          help: 'A package or directory.',
        ),
        _param(
          'replace',
          'Flag',
          longName: '--replace',
          help: 'Replace an installed module.',
          effect: 'write',
        ),
      ],
    },
    {
      'id': 're.product/module.update',
      'path': ['module', 'update'],
      'summary': 'Update an installed module from a package',
      'description': 'Retains the previous module for rollback.',
      'examples': ['rl module update ./module'],
      'execution': 'long-running',
      'params': [
        _param(
          'source',
          'Argument',
          required: true,
          position: 0,
          help: 'A package directory.',
        ),
      ],
    },
    {
      'id': 're.product/module.rollback',
      'path': ['module', 'rollback'],
      'summary': 'Restore a retained module directory',
      'description': 'Restores the most recent update backup.',
      'examples': ['rl module rollback sample'],
      'execution': 'long-running',
      'params': [
        _param(
          'id',
          'Argument',
          required: true,
          position: 0,
          help: 'Installed module id.',
        ),
      ],
    },
    {
      'id': 're.product/module.verify',
      'path': ['module', 'verify'],
      'summary': 'Verify a module without loading it',
      'description': null,
      'examples': ['rl module verify ./module'],
      'execution': 'read-only',
      'params': [
        _param(
          'source',
          'Argument',
          required: true,
          position: 0,
          help: 'A package or module id.',
        ),
      ],
    },
    {
      'id': 're.product/module.remove',
      'path': ['module', 'remove'],
      'summary': 'Remove an installed module',
      'description': 'Deletes the module and requires a restart.',
      'examples': ['rl module remove sample --yes'],
      'params': [
        _param(
          'id',
          'Argument',
          required: true,
          position: 0,
          help: 'Installed module id.',
        ),
        _param(
          'yes',
          'Flag',
          longName: '--yes',
          help: 'Confirm removal.',
          effect: 'delete',
        ),
      ],
    },
  ];

  List<Map<String, Object?>> _fakeRegistryModules() => [
    {
      'id': 'eco.alpha',
      'version': '1.2.0',
      'kind': 'game',
      'displayName': 'Alpha',
      'summary': 'A game that ships as a separate module.',
      'optional': false,
      'default': true,
      'group': 'games',
      'tags': ['sample'],
      'dependencies': <String>[],
      'packageUrl': 'fake://alpha-1.2.0.tar.gz',
      'sha256':
          '0000000000000000000000000000000000000000000000000000000000000000',
      'license': 'MIT',
      'homepage': '',
      'source': 'fake://alpha',
      'installed': false,
      'installedVersion': '',
      'updateAvailable': true,
    },
    {
      'id': 'eco.beta',
      'version': '1.0.0',
      'kind': 'extension',
      'displayName': 'Beta provider',
      'summary': 'An optional provider for Alpha.',
      'optional': true,
      'default': false,
      'group': 'providers',
      'tags': ['sample'],
      'dependencies': <String>['eco.alpha *'],
      'packageUrl': 'fake://beta-1.0.0.tar.gz',
      'sha256':
          '0000000000000000000000000000000000000000000000000000000000000000',
      'license': 'MIT',
      'homepage': '',
      'source': 'fake://beta',
      'installed': false,
      'installedVersion': '',
      'updateAvailable': true,
    },
    {
      'id': 're.core',
      'version': '1.0.0',
      'kind': 'extension',
      'displayName': 'Launcher core',
      'summary': 'Bundled platform support.',
      'optional': false,
      'default': true,
      'group': 'platform',
      'tags': <String>[],
      'dependencies': <String>[],
      'packageUrl': 'fake://core-1.0.0.tar.gz',
      'sha256':
          '0000000000000000000000000000000000000000000000000000000000000000',
      'license': 'MIT',
      'homepage': '',
      'source': 'fake://core',
      'installed': true,
      'installedVersion': '1.0.0',
      'updateAvailable': false,
    },
  ];

  List<Map<String, Object?>> _fakeModules() => [
    {
      'id': 're:core',
      'version': '1.4.0',
      'entry': 'Rook.Core.dll',
      'assembly': 'Rook.Core',
      'directory': '/var/lib/rook/modules/re.core',
      'permissions': ['process', 'write'],
      'capabilities': ['launcher:runtime'],
      'signed': false,
      'verification': 'digest-only',
    },
    {
      'id': 'eco:alpha',
      'version': '0.9.2',
      'entry': 'Alpha.dll',
      'assembly': 'Alpha',
      'directory': '/var/lib/rook/modules/eco.alpha',
      'permissions': ['network', 'process'],
      'capabilities': ['game:alpha'],
      'signed': true,
      'verification': 'signed',
    },
    {
      'id': 'eco:beta',
      'version': '0.1.0',
      'entry': 'Beta.dll',
      'assembly': 'Beta',
      'directory': '/var/lib/rook/modules/eco.beta',
      'permissions': <String>[],
      'capabilities': <String>[],
      'signed': false,
      'verification': 'unsigned',
    },
  ];

  Map<String, Object?> _command(
    String first, [
    String? second,
    String? third,
    String? fourth,
  ]) {
    final path = [first, ?second, ?third, ?fourth];
    return {
      'id': 're.product/${path.join('.')}',
      'path': path,
      'summary': '${path.join(' ')} command',
      'description': null,
      'examples': <String>[],
      'params': <Object>[],
    };
  }

  Map<String, Object?> _param(
    String name,
    String kind, {
    bool required = false,
    int? position,
    String? longName,
    String? help,
    List<String> enumValues = const [],
    String? effect,
  }) => {
    'name': name,
    'kind': kind,
    'wireType': kind == 'Argument' ? 'String' : 'String',
    'required': required,
    'position': position,
    'longName': longName,
    'shortName': null,
    'help': help,
    'enumValues': enumValues,
    'effect': effect,
  };

  static Overview _emptyOverview() {
    return Overview(
      schemaVersion: 2,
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
          capabilities: GameCapabilities(
            contributesInstances: false,
            usesAccounts: true,
            hasMods: true,
            managesInstall: true,
            canLaunch: true,
            supervisesProcess: true,
          ),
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
      facts: {'java': 'Automatic · Java 21', 'memory': '4096 MiB'},
    );
    final fabricLab = Instance(
      id: 'fabric-lab',
      name: 'Fabric Lab',
      gameId: 'eco:minecraft',
      gameVersion: '1.20.1',
      selected: false,
      installed: false,
      accountId: 'offline:steve',
      facts: {'loader': 'Fabric 0.16.10', 'memory': '2048 MiB'},
    );
    return Overview(
      schemaVersion: 2,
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
          capabilities: GameCapabilities(
            contributesInstances: true,
            usesAccounts: true,
            hasMods: true,
            managesInstall: true,
            canLaunch: true,
            supervisesProcess: true,
          ),
          summary: 'Ready to play Survival',
          next: 'minecraft play',
          selectedAccountId: 'offline:steve',
          selectedInstanceId: 'survival',
          steps: [
            Step(label: 'Account', done: true),
            Step(label: 'Instance', done: true),
            Step(label: 'Installed', done: true),
            Step(label: 'Ready to play', done: true),
          ],
          playStats: GamePlayStats(
            gameId: 'eco:minecraft',
            totalSeconds: 7320,
            sessionCount: 3,
            firstPlayedAt: '2026-11-20T18:00:00+00:00',
            lastPlayedAt: '2026-11-30T19:20:00+00:00',
            lastSessionSeconds: 3600,
            longestSessionSeconds: 3600,
            instances: [
              GameInstancePlayStats(
                instanceId: 'survival',
                instanceName: 'Survival',
                totalSeconds: 7320,
                sessionCount: 3,
                lastPlayedAt: '2026-11-30T19:20:00+00:00',
              ),
            ],
          ),
          instances: [survival, fabricLab],
        ),
        Game(
          id: 'eco:sunrise',
          name: 'Sunrise',
          ready: false,
          capabilities: GameCapabilities(
            contributesInstances: false,
            usesAccounts: true,
            hasMods: true,
            managesInstall: true,
            canLaunch: true,
            supervisesProcess: true,
          ),
          summary: 'No build installed',
          next: 'sunrise setup',
          steps: [
            Step(
              label: 'Build installed',
              done: false,
              command: 'sunrise setup',
            ),
          ],
        ),
        Game(
          id: 'eco:terraria',
          name: 'Terraria',
          ready: true,
          capabilities: GameCapabilities(
            contributesInstances: false,
            usesAccounts: false,
            hasMods: true,
            managesInstall: false,
            canLaunch: true,
            supervisesProcess: false,
            externalStores: ['steam'],
          ),
          summary: 'Installed via Steam',
          next: 'terraria world list',
          installState: 'installed',
          playStats: GamePlayStats(
            gameId: 'eco:terraria',
            totalSeconds: 12000,
            sessionCount: 5,
            firstPlayedAt: '2026-10-01T12:00:00+00:00',
            lastPlayedAt: '2026-11-29T21:00:00+00:00',
            lastSessionSeconds: 2400,
            longestSessionSeconds: 4800,
          ),
          installEvidence: GameInstallEvidence(
            source: 'steam-appmanifest',
            buildId: '26902183',
            updatedAt: '2026-11-20T12:00:00+00:00',
          ),
        ),
      ],
    );
  }
}

extension<T> on Iterable<T> {
  T? get firstOrNull => isEmpty ? null : first;
}
