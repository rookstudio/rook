/// The home-screen snapshot the GUI reads from `rl overview`.
///
/// There is no typed overview RPC: the daemon's wire only carries the generic
/// command result, so the shell runs `rl overview` through `RunCommand` and
/// decodes `data.payload` into these plain Dart models. Every optional field is
/// decoded tolerantly: a missing key never fails the home screen.
library;

/// The whole home-screen read: accounts and every module's game state.
class Overview {
  Overview({
    this.schemaVersion = 2,
    List<Account>? accounts,
    this.selectedAccountId = '',
    List<Game>? games,
  }) : accounts = accounts ?? <Account>[],
       games = games ?? <Game>[];

  final int schemaVersion;
  final List<Account> accounts;
  String selectedAccountId;
  final List<Game> games;

  /// Reads the command's whole `data` object (mapping `data.payload`) or a bare
  /// payload.
  factory Overview.fromJson(Object? json) {
    final root = _map(json);
    final hasPayload = root.containsKey('payload');
    final source = hasPayload ? _map(root['payload']) : root;
    return Overview(
      schemaVersion: _int(hasPayload ? root['schemaVersion'] : null, 2),
      accounts: [
        for (final account in _list(source['accounts']))
          Account.fromJson(account),
      ],
      selectedAccountId: _string(source['selectedAccountId']),
      games: [for (final game in _list(source['games'])) Game.fromJson(game)],
    );
  }

  Overview copy() => Overview(
    schemaVersion: schemaVersion,
    accounts: [for (final account in accounts) account.copy()],
    selectedAccountId: selectedAccountId,
    games: [for (final game in games) game.copy()],
  );
}

/// One account a surface can list or select, with no credential material.
class Account {
  Account({
    this.id = '',
    this.provider = '',
    this.username = '',
    this.offline = false,
    this.selected = false,
  });

  final String id;
  final String provider;
  final String username;
  final bool offline;
  bool selected;

  factory Account.fromJson(Object? json) {
    final value = _map(json);
    return Account(
      id: _string(value['id']),
      provider: _string(value['provider']),
      username: _string(value['username']),
      offline: _bool(value['offline']),
      selected: _bool(value['selected']),
    );
  }

  Account copy() => Account(
    id: id,
    provider: provider,
    username: username,
    offline: offline,
    selected: selected,
  );
}

/// One game's readiness, selection and instances.
class Game {
  Game({
    this.id = '',
    this.name = '',
    this.ready = false,
    this.summary = '',
    this.next = '',
    List<Step>? steps,
    this.selectedAccountId = '',
    this.selectedInstanceId = '',
    this.selectedSubject,
    List<Instance>? instances,
    GameCapabilities? capabilities,
    this.installState = '',
    this.installDetail = '',
    this.installEvidence,
    this.imagePath = '',
    this.playStats,
    Map<String, String>? facts,
  }) : steps = steps ?? <Step>[],
       instances = instances ?? <Instance>[],
       capabilities = capabilities ?? GameCapabilities(),
       facts = facts ?? <String, String>{};

  final String id;
  final String name;
  final bool ready;
  final String summary;
  final String next;
  final List<Step> steps;
  String selectedAccountId;
  final String selectedInstanceId;

  /// The non-instance subject the game would act on by default, when it
  /// publishes one; null for games that select an instance or nothing.
  final GameSubject? selectedSubject;

  final List<Instance> instances;
  final GameCapabilities capabilities;

  /// Game-owned display facts that are not instances. The surface renders them
  /// as neutral chips and never parses them into launch decisions.
  final Map<String, String> facts;

  /// Stable install-state vocabulary; see `LauncherGameInstallState` in the core.
  final String installState;

  /// Safe evidence for [installState], without machine paths.
  final String installDetail;

  /// Structured evidence behind [installState]; null when the module has none.
  final GameInstallEvidence? installEvidence;

  /// A local image path the module attached to this card, or an empty string.
  final String imagePath;

  /// The platform's play-time block, when this game has any recorded time.
  final GamePlayStats? playStats;

  bool hasInstallEvidence() => installEvidence != null;

  factory Game.fromJson(Object? json) {
    final value = _map(json);
    return Game(
      id: _string(value['id']),
      name: _string(value['displayName']),
      ready: _bool(value['ready']),
      summary: _string(value['summary']),
      next: _string(value['next']),
      steps: [for (final step in _list(value['steps'])) Step.fromJson(step)],
      selectedAccountId: _string(value['selectedAccountId']),
      selectedInstanceId: _string(value['selectedInstanceId']),
      selectedSubject: value['selectedSubject'] is Map
          ? GameSubject.fromJson(value['selectedSubject'])
          : null,
      facts: _stringMap(value['facts']),
      instances: [
        for (final instance in _list(value['instances']))
          Instance.fromJson(instance),
      ],
      capabilities: GameCapabilities.fromJson(value['capabilities']),
      playStats: value['stats'] == null
          ? null
          : GamePlayStats.fromJson(value['stats']),
      installState: _string(value['installState']),
      installDetail: _string(value['installDetail']),
      installEvidence: value['installEvidence'] == null
          ? null
          : GameInstallEvidence.fromJson(value['installEvidence']),
      imagePath: _string(_map(value['image'])['source']),
    );
  }

  Game copy() => Game(
    id: id,
    name: name,
    ready: ready,
    summary: summary,
    next: next,
    steps: [for (final step in steps) step.copy()],
    selectedAccountId: selectedAccountId,
    selectedInstanceId: selectedInstanceId,
    selectedSubject: selectedSubject?.copy(),
    instances: [for (final instance in instances) instance.copy()],
    capabilities: capabilities.copy(),
    installState: installState,
    installDetail: installDetail,
    installEvidence: installEvidence?.copy(),
    imagePath: imagePath,
    playStats: playStats?.copy(),
    facts: Map<String, String>.of(facts),
  );
}

/// One game's durable play-time block as the overview projects it. Seconds stay
/// raw on the wire; the surfaces format them for people.
class GamePlayStats {
  GamePlayStats({
    this.gameId = '',
    this.totalSeconds = 0,
    this.sessionCount = 0,
    this.firstPlayedAt,
    this.lastPlayedAt,
    this.lastSessionSeconds = 0,
    this.longestSessionSeconds = 0,
    List<GameInstancePlayStats>? instances,
    this.running = false,
    this.currentSeconds = 0,
  }) : instances = instances ?? <GameInstancePlayStats>[];

  final String gameId;
  final int totalSeconds;
  final int sessionCount;
  final String? firstPlayedAt;
  final String? lastPlayedAt;
  final int lastSessionSeconds;
  final int longestSessionSeconds;
  final List<GameInstancePlayStats> instances;
  final bool running;
  final int currentSeconds;

  factory GamePlayStats.fromJson(Object? json) {
    final value = _map(json);
    return GamePlayStats(
      gameId: _string(value['gameId']),
      totalSeconds: _int(value['totalSeconds']),
      sessionCount: _int(value['sessionCount']),
      firstPlayedAt: _stringOrNull(value['firstPlayedAt']),
      lastPlayedAt: _stringOrNull(value['lastPlayedAt']),
      lastSessionSeconds: _int(value['lastSessionSeconds']),
      longestSessionSeconds: _int(value['longestSessionSeconds']),
      instances: [
        for (final item in _list(value['instances']))
          GameInstancePlayStats.fromJson(item),
      ],
      running: _bool(value['running']),
      currentSeconds: _int(value['currentSeconds']),
    );
  }

  GamePlayStats copy() => GamePlayStats(
    gameId: gameId,
    totalSeconds: totalSeconds,
    sessionCount: sessionCount,
    firstPlayedAt: firstPlayedAt,
    lastPlayedAt: lastPlayedAt,
    lastSessionSeconds: lastSessionSeconds,
    longestSessionSeconds: longestSessionSeconds,
    instances: [for (final item in instances) item.copy()],
    running: running,
    currentSeconds: currentSeconds,
  );
}

/// One instance's durable play-time aggregate.
class GameInstancePlayStats {
  GameInstancePlayStats({
    this.instanceId = '',
    this.instanceName = '',
    this.totalSeconds = 0,
    this.sessionCount = 0,
    this.lastPlayedAt,
  });

  final String instanceId;
  final String instanceName;
  final int totalSeconds;
  final int sessionCount;
  final String? lastPlayedAt;

  factory GameInstancePlayStats.fromJson(Object? json) {
    final value = _map(json);
    return GameInstancePlayStats(
      instanceId: _string(value['instanceId']),
      instanceName: _string(value['instanceName']),
      totalSeconds: _int(value['totalSeconds']),
      sessionCount: _int(value['sessionCount']),
      lastPlayedAt: _stringOrNull(value['lastPlayedAt']),
    );
  }

  GameInstancePlayStats copy() => GameInstancePlayStats(
    instanceId: instanceId,
    instanceName: instanceName,
    totalSeconds: totalSeconds,
    sessionCount: sessionCount,
    lastPlayedAt: lastPlayedAt,
  );
}

/// A neutral reference to what a game would act on by default, without
/// pretending it is an instance or a game-specific concept. [kind] is a stable
/// token such as `server`, `world` or `profile`.
class GameSubject {
  GameSubject({this.kind = '', this.id = '', this.displayName = ''});

  final String kind;
  final String id;

  /// A module-supplied label; empty when the module publishes only an id.
  final String displayName;

  factory GameSubject.fromJson(Object? json) {
    final value = _map(json);
    return GameSubject(
      kind: _string(value['kind']),
      id: _string(value['id']),
      displayName: _string(value['displayName']),
    );
  }

  GameSubject copy() =>
      GameSubject(kind: kind, id: id, displayName: displayName);
}

/// One first-run step in a game's readiness report.
class Step {
  Step({this.label = '', this.done = false, this.command = ''});

  final String label;
  final bool done;
  final String command;

  factory Step.fromJson(Object? json) {
    final value = _map(json);
    return Step(
      label: _string(value['label']),
      done: _bool(value['done']),
      command: _string(value['command']),
    );
  }

  Step copy() => Step(label: label, done: done, command: command);
}

/// One instance as a list row or detail panel reads it. Game-specific details
/// arrive as display facts, keyed by a stable token such as `loader`, `java`,
/// `memory` or `branch`; an unknown game needs no Dart change.
class Instance {
  Instance({
    this.id = '',
    this.name = '',
    this.gameId = '',
    this.gameVersion = '',
    this.selected = false,
    this.installed = false,
    this.pendingInstall = false,
    this.accountId = '',
    Map<String, String>? facts,
    this.imagePath = '',
  }) : facts = facts ?? <String, String>{};

  final String id;
  final String name;
  final String gameId;
  final String gameVersion;
  final bool selected;
  final bool installed;
  final bool pendingInstall;
  final String accountId;

  /// Game-owned display facts; the surface renders the keys it knows and
  /// ignores the rest instead of parsing them into launch decisions.
  final Map<String, String> facts;

  /// A local image path the module attached to this instance, or empty.
  final String imagePath;

  /// The loader display string the game published, or empty for vanilla.
  String get loaderLabel => facts['loader']?.trim() ?? '';

  /// The Java policy display string the game published, or empty.
  String get javaLabel => facts['java']?.trim() ?? '';

  factory Instance.fromJson(Object? json) {
    final value = _map(json);
    return Instance(
      id: _string(value['id']),
      name: _string(value['name']),
      gameId: _string(value['gameId']),
      gameVersion: _string(value['gameVersion']),
      selected: _bool(value['selected']),
      installed: _bool(value['installed']),
      pendingInstall: _bool(value['pendingInstall']),
      accountId: _string(value['accountId']),
      facts: _stringMap(value['facts']),
      imagePath: _string(_map(value['image'])['source']),
    );
  }

  Instance copy() => Instance(
    id: id,
    name: name,
    gameId: gameId,
    gameVersion: gameVersion,
    selected: selected,
    installed: installed,
    pendingInstall: pendingInstall,
    accountId: accountId,
    facts: Map<String, String>.of(facts),
    imagePath: imagePath,
  );
}

/// What a module actually fills, so a surface never infers it from an empty list.
class GameCapabilities {
  GameCapabilities({
    this.contributesInstances = false,
    this.usesAccounts = false,
    this.hasMods = false,
    this.managesInstall = false,
    this.canLaunch = false,
    this.supervisesProcess = false,
    List<String>? externalStores,
    this.requiresCurrentVersion = false,
  }) : externalStores = externalStores ?? <String>[];

  final bool contributesInstances;
  final bool usesAccounts;
  final bool hasMods;
  final bool managesInstall;
  final bool canLaunch;

  /// True when the launcher supervises the launched process; false for a hand-off to an
  /// external store or runtime.
  final bool supervisesProcess;

  /// Stores that own a copy of this game; empty when the launcher owns install and launch.
  final List<String> externalStores;
  final bool requiresCurrentVersion;

  factory GameCapabilities.fromJson(Object? json) {
    final value = _map(json);
    return GameCapabilities(
      contributesInstances: _bool(value['contributesInstances']),
      usesAccounts: _bool(value['usesAccounts']),
      hasMods: _bool(value['hasMods']),
      managesInstall: _bool(value['managesInstall']),
      canLaunch: _bool(value['canLaunch']),
      supervisesProcess: _bool(value['supervisesProcess']),
      externalStores: [
        for (final store in _list(value['externalStores'])) _string(store),
      ],
      requiresCurrentVersion: _bool(value['requiresCurrentVersion']),
    );
  }

  GameCapabilities copy() => GameCapabilities(
    contributesInstances: contributesInstances,
    usesAccounts: usesAccounts,
    hasMods: hasMods,
    managesInstall: managesInstall,
    canLaunch: canLaunch,
    supervisesProcess: supervisesProcess,
    externalStores: List<String>.of(externalStores),
    requiresCurrentVersion: requiresCurrentVersion,
  );
}

/// Local evidence only: a build identifier and update time do not prove ownership.
class GameInstallEvidence {
  GameInstallEvidence({
    this.source = '',
    this.buildId = '',
    this.updatedAt = '',
  });

  /// Safe source token, for example "steam-appmanifest".
  final String source;
  final String buildId;

  /// ISO-8601 timestamp; empty when unknown.
  final String updatedAt;

  factory GameInstallEvidence.fromJson(Object? json) {
    final value = _map(json);
    return GameInstallEvidence(
      source: _string(value['source']),
      buildId: _string(value['buildId']),
      updatedAt: _string(value['updatedAt']),
    );
  }

  GameInstallEvidence copy() => GameInstallEvidence(
    source: source,
    buildId: buildId,
    updatedAt: updatedAt,
  );
}

/// A compact play duration for cards and tables. Zero is "never" because a
/// game with no completed session should not read as "0m played".
String formatPlaySeconds(int seconds) {
  if (seconds <= 0) return 'Never played';
  return formatElapsedSeconds(seconds);
}

/// A running timer reads as `0m`, not "Never played".
String formatElapsedSeconds(int seconds) {
  final safe = seconds < 0 ? 0 : seconds;
  final hours = safe ~/ 3600;
  final minutes = (safe % 3600) ~/ 60;
  if (hours >= 1000) return '${hours}h';
  return hours > 0 ? '${hours}h ${minutes}m' : '${minutes}m';
}

/// A local timestamp for a play-time row; empty or unparseable values read as
/// "never" rather than a broken date.
String formatPlayWhen(String? value) {
  if (value == null || value.isEmpty) return 'never';
  final parsed = DateTime.tryParse(value);
  if (parsed == null) return 'never';
  final local = parsed.toLocal();
  String two(int number) => number.toString().padLeft(2, '0');
  return '${local.year}-${two(local.month)}-${two(local.day)} '
      '${two(local.hour)}:${two(local.minute)}';
}

Map<String, Object?> _map(Object? value) => value is Map
    ? value.map((key, item) => MapEntry(key.toString(), item))
    : const <String, Object?>{};

List<Object?> _list(Object? value) => value is List ? value : const <Object?>[];

String _string(Object? value) => value is String ? value : '';

String? _stringOrNull(Object? value) => value is String ? value : null;

int _int(Object? value, [int fallback = 0]) =>
    value is num ? value.toInt() : fallback;

bool _bool(Object? value) => value == true;

Map<String, String> _stringMap(Object? value) {
  final map = _map(value);
  return {
    for (final entry in map.entries)
      if (entry.value is String) entry.key: entry.value as String,
  };
}
