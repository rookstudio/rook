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
    this.schemaVersion = 1,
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
      schemaVersion: _int(hasPayload ? root['schemaVersion'] : null, 1),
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
    List<Instance>? instances,
    GameCapabilities? capabilities,
    this.installState = '',
    this.installDetail = '',
    this.installEvidence,
    this.imagePath = '',
  }) : steps = steps ?? <Step>[],
       instances = instances ?? <Instance>[],
       capabilities = capabilities ?? GameCapabilities();

  final String id;
  final String name;
  final bool ready;
  final String summary;
  final String next;
  final List<Step> steps;
  String selectedAccountId;
  final String selectedInstanceId;
  final List<Instance> instances;
  final GameCapabilities capabilities;

  /// Stable install-state vocabulary; see `LauncherGameInstallState` in the core.
  final String installState;

  /// Safe evidence for [installState], without machine paths.
  final String installDetail;

  /// Structured evidence behind [installState]; null when the module has none.
  final GameInstallEvidence? installEvidence;

  /// A local image path the module attached to this card, or an empty string.
  final String imagePath;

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
      instances: [
        for (final instance in _list(value['instances']))
          Instance.fromJson(instance),
      ],
      capabilities: GameCapabilities.fromJson(value['capabilities']),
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
    instances: [for (final instance in instances) instance.copy()],
    capabilities: capabilities.copy(),
    installState: installState,
    installDetail: installDetail,
    installEvidence: installEvidence?.copy(),
    imagePath: imagePath,
  );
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

/// One instance as a list row or detail panel reads it.
class Instance {
  Instance({
    this.id = '',
    this.name = '',
    this.gameId = '',
    this.gameVersion = '',
    Loader? loader,
    this.selected = false,
    this.installed = false,
    this.pendingInstall = false,
    this.accountId = '',
    JavaPolicy? java,
    LaunchSettings? launch,
  }) : loader = loader ?? Loader(),
       java = java ?? JavaPolicy(),
       launch = launch ?? LaunchSettings();

  final String id;
  final String name;
  final String gameId;
  final String gameVersion;
  final Loader loader;
  final bool selected;
  final bool installed;
  final bool pendingInstall;
  final String accountId;
  final JavaPolicy java;
  final LaunchSettings launch;

  factory Instance.fromJson(Object? json) {
    final value = _map(json);
    return Instance(
      id: _string(value['id']),
      name: _string(value['name']),
      gameId: _string(value['gameId']),
      gameVersion: _string(value['gameVersion']),
      loader: Loader.fromJson(value['loader']),
      selected: _bool(value['selected']),
      installed: _bool(value['installed']),
      pendingInstall: _bool(value['pendingInstall']),
      accountId: _string(value['accountId']),
      java: JavaPolicy.fromJson(value['java']),
      launch: LaunchSettings.fromJson(value['launch']),
    );
  }

  Instance copy() => Instance(
    id: id,
    name: name,
    gameId: gameId,
    gameVersion: gameVersion,
    loader: loader.copy(),
    selected: selected,
    installed: installed,
    pendingInstall: pendingInstall,
    accountId: accountId,
    java: java.copy(),
    launch: launch.copy(),
  );
}

/// One exact loader pin on an instance, with its stable uid and display name.
class Loader {
  Loader({this.uid = '', this.name = '', this.version = ''});

  final String uid;
  final String name;
  final String version;

  factory Loader.fromJson(Object? json) {
    final value = _map(json);
    return Loader(
      uid: _string(value['uid']),
      name: _string(value['name']),
      version: _string(value['version']),
    );
  }

  Loader copy() => Loader(uid: uid, name: name, version: version);
}

/// The Java policy an instance carries.
class JavaPolicy {
  JavaPolicy({this.mode = '', this.target = '', this.requiredMajor = 0});

  /// Automatic, Managed or Explicit, as the core names them.
  final String mode;
  final String target;

  /// Zero means the instance did not resolve a required major.
  final int requiredMajor;

  factory JavaPolicy.fromJson(Object? json) {
    final value = _map(json);
    return JavaPolicy(
      mode: _string(value['mode']),
      target: _string(value['target']),
      requiredMajor: _int(value['requiredMajor']),
    );
  }

  JavaPolicy copy() =>
      JavaPolicy(mode: mode, target: target, requiredMajor: requiredMajor);
}

/// The full launch preference set, without credentials or machine paths.
class LaunchSettings {
  LaunchSettings({
    this.minimumMemoryMiB = 0,
    this.maximumMemoryMiB = 0,
    WindowSettings? window,
    ServerSettings? server,
    List<String>? extraJvmArguments,
    Map<String, String>? environmentVariables,
    this.preLaunchCommand = '',
    this.postExitCommand = '',
  }) : window = window ?? WindowSettings(),
       server = server ?? ServerSettings(),
       extraJvmArguments = extraJvmArguments ?? <String>[],
       environmentVariables = environmentVariables ?? <String, String>{};

  final int minimumMemoryMiB;
  final int maximumMemoryMiB;
  final WindowSettings window;
  final ServerSettings server;
  final List<String> extraJvmArguments;
  final Map<String, String> environmentVariables;
  final String preLaunchCommand;
  final String postExitCommand;

  factory LaunchSettings.fromJson(Object? json) {
    final value = _map(json);
    return LaunchSettings(
      minimumMemoryMiB: _int(value['minimumMemoryMiB']),
      maximumMemoryMiB: _int(value['maximumMemoryMiB']),
      window: WindowSettings.fromJson(value['window']),
      server: ServerSettings.fromJson(value['server']),
      extraJvmArguments: [
        for (final argument in _list(value['extraJvmArguments']))
          _string(argument),
      ],
      environmentVariables: _stringMap(value['environmentVariables']),
      preLaunchCommand: _string(value['preLaunchCommand']),
      postExitCommand: _string(value['postExitCommand']),
    );
  }

  LaunchSettings copy() => LaunchSettings(
    minimumMemoryMiB: minimumMemoryMiB,
    maximumMemoryMiB: maximumMemoryMiB,
    window: window.copy(),
    server: server.copy(),
    extraJvmArguments: List<String>.of(extraJvmArguments),
    environmentVariables: Map<String, String>.of(environmentVariables),
    preLaunchCommand: preLaunchCommand,
    postExitCommand: postExitCommand,
  );
}

/// The window shape an instance launches with.
class WindowSettings {
  WindowSettings({this.width = 0, this.height = 0, this.fullscreen = false});

  final int width;
  final int height;
  final bool fullscreen;

  factory WindowSettings.fromJson(Object? json) {
    final value = _map(json);
    return WindowSettings(
      width: _int(value['width']),
      height: _int(value['height']),
      fullscreen: _bool(value['fullscreen']),
    );
  }

  WindowSettings copy() =>
      WindowSettings(width: width, height: height, fullscreen: fullscreen);
}

/// The optional server an instance joins after launch.
class ServerSettings {
  ServerSettings({this.address = '', this.port = 0});

  final String address;
  final int port;

  factory ServerSettings.fromJson(Object? json) {
    final value = _map(json);
    return ServerSettings(
      address: _string(value['address']),
      port: _int(value['port']),
    );
  }

  ServerSettings copy() => ServerSettings(address: address, port: port);
}

/// What a module actually fills, so a surface never infers it from an empty list.
class GameCapabilities {
  GameCapabilities({
    this.contributesInstances = false,
    this.usesAccounts = false,
    this.hasMods = false,
    this.managesInstall = false,
    this.managesLaunch = false,
    this.externalStore = '',
  });

  final bool contributesInstances;
  final bool usesAccounts;
  final bool hasMods;
  final bool managesInstall;
  final bool managesLaunch;

  /// Empty when the launcher owns install and launch.
  final String externalStore;

  factory GameCapabilities.fromJson(Object? json) {
    final value = _map(json);
    return GameCapabilities(
      contributesInstances: _bool(value['contributesInstances']),
      usesAccounts: _bool(value['usesAccounts']),
      hasMods: _bool(value['hasMods']),
      managesInstall: _bool(value['managesInstall']),
      managesLaunch: _bool(value['managesLaunch']),
      externalStore: _string(value['externalStore']),
    );
  }

  GameCapabilities copy() => GameCapabilities(
    contributesInstances: contributesInstances,
    usesAccounts: usesAccounts,
    hasMods: hasMods,
    managesInstall: managesInstall,
    managesLaunch: managesLaunch,
    externalStore: externalStore,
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

Map<String, Object?> _map(Object? value) => value is Map
    ? value.map((key, item) => MapEntry(key.toString(), item))
    : const <String, Object?>{};

List<Object?> _list(Object? value) => value is List ? value : const <Object?>[];

String _string(Object? value) => value is String ? value : '';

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
