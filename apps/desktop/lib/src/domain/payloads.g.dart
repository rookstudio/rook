// GENERATED CODE - DO NOT EDIT BY HAND.
// Regenerate with scripts/check-gui-payloads.sh --write.
// ignore_for_file: constant_identifier_names, unused_element, avoid_init_to_null

/// Decodes one declared payload by its contract name.
Object? decodeTypedPayload(String type, Map<String, dynamic> json) {
  switch (type) {
    case 'LauncherAccountBindingsView':
      return LauncherAccountBindingsView.fromJson(json);
    case 'LauncherAccountList':
      return LauncherAccountList.fromJson(json);
    case 'LauncherCommandCatalog':
      return LauncherCommandCatalog.fromJson(json);
    case 'LauncherDaemonStatusView':
      return LauncherDaemonStatusView.fromJson(json);
    case 'LauncherDoctorView':
      return LauncherDoctorView.fromJson(json);
    case 'LauncherGameList':
      return LauncherGameList.fromJson(json);
    case 'LauncherOperationListView':
      return LauncherOperationListView.fromJson(json);
    case 'LauncherOverview':
      return LauncherOverview.fromJson(json);
    case 'LauncherSettingView':
      return LauncherSettingView.fromJson(json);
    case 'LauncherSettingsList':
      return LauncherSettingsList.fromJson(json);
    case 'LauncherShareCheckView':
      return LauncherShareCheckView.fromJson(json);
    case 'LauncherShareCodeView':
      return LauncherShareCodeView.fromJson(json);
    case 'LauncherShareImportView':
      return LauncherShareImportView.fromJson(json);
    case 'LauncherSharePreviewView':
      return LauncherSharePreviewView.fromJson(json);
    case 'LauncherShareProfileList':
      return LauncherShareProfileList.fromJson(json);
    case 'LauncherShareProfileView':
      return LauncherShareProfileView.fromJson(json);
    case 'LauncherSharePublishView':
      return LauncherSharePublishView.fromJson(json);
    case 'LauncherShareSyncView':
      return LauncherShareSyncView.fromJson(json);
    case 'LauncherShareTargetList':
      return LauncherShareTargetList.fromJson(json);
    case 'LauncherUpdateApplyView':
      return LauncherUpdateApplyView.fromJson(json);
    case 'LauncherUpdateView':
      return LauncherUpdateView.fromJson(json);
    case 'ModuleAuditView':
      return ModuleAuditView.fromJson(json);
    case 'ModuleListView':
      return ModuleListView.fromJson(json);
    case 'ModuleRegistryInstallView':
      return ModuleRegistryInstallView.fromJson(json);
    case 'ModuleRegistryUpdateView':
      return ModuleRegistryUpdateView.fromJson(json);
    case 'ModuleRegistryView':
      return ModuleRegistryView.fromJson(json);
    default:
      return null;
  }
}

/// The schema version each payload root declares.
const Map<String, int> payloadSchemaVersions = {
  'LauncherAccountBindingsView': 1,
  'LauncherAccountList': 1,
  'LauncherCommandCatalog': 1,
  'LauncherDaemonStatusView': 1,
  'LauncherDoctorView': 1,
  'LauncherGameList': 1,
  'LauncherOperationListView': 1,
  'LauncherOverview': 1,
  'LauncherSettingView': 1,
  'LauncherSettingsList': 1,
  'LauncherShareCheckView': 1,
  'LauncherShareCodeView': 1,
  'LauncherShareImportView': 1,
  'LauncherSharePreviewView': 1,
  'LauncherShareProfileList': 1,
  'LauncherShareProfileView': 1,
  'LauncherSharePublishView': 1,
  'LauncherShareSyncView': 1,
  'LauncherShareTargetList': 1,
  'LauncherUpdateApplyView': 1,
  'LauncherUpdateView': 1,
  'ModuleAuditView': 1,
  'ModuleListView': 1,
  'ModuleRegistryInstallView': 1,
  'ModuleRegistryUpdateView': 1,
  'ModuleRegistryView': 1,
};

class ImageCrop {
  const ImageCrop({
    this.x = 0,
    this.y = 0,
    this.width = 0,
    this.height = 0,
  });
  final int x;
  final int y;
  final int width;
  final int height;

  factory ImageCrop.fromJson(Map<String, dynamic> json) =>
      ImageCrop(
        x: _int(json['x']),
        y: _int(json['y']),
        width: _int(json['width']),
        height: _int(json['height']),
      );

  Map<String, dynamic> toJson() => {
        'x': x,
        'y': y,
        'width': width,
        'height': height,
      };
}

class ImageRef {
  const ImageRef({
    this.role = '',
    this.source = '',
    this.fallbackSeed = null,
    this.caption = null,
    this.crop = null,
  });
  final String role;
  final String source;
  final String? fallbackSeed;
  final String? caption;
  final ImageCrop? crop;

  factory ImageRef.fromJson(Map<String, dynamic> json) =>
      ImageRef(
        role: _string(json['role']),
        source: _string(json['source']),
        fallbackSeed: _stringOrNull(json['fallbackSeed']),
        caption: _stringOrNull(json['caption']),
        crop: json['crop'] == null ? null : ImageCrop.fromJson(_object(json['crop'])),
      );

  Map<String, dynamic> toJson() => {
        'role': role,
        'source': source,
        'fallbackSeed': fallbackSeed,
        'caption': caption,
        'crop': crop?.toJson(),
      };
}

class LauncherAccountBindingView {
  const LauncherAccountBindingView({
    this.consumer = '',
    this.accountId = null,
  });
  final String consumer;
  final String? accountId;

  factory LauncherAccountBindingView.fromJson(Map<String, dynamic> json) =>
      LauncherAccountBindingView(
        consumer: _string(json['consumer']),
        accountId: _stringOrNull(json['accountId']),
      );

  Map<String, dynamic> toJson() => {
        'consumer': consumer,
        'accountId': accountId,
      };
}

class LauncherAccountBindingsView {
  const LauncherAccountBindingsView({
    this.bindings = const [],
  });
  final List<LauncherAccountBindingView> bindings;

  factory LauncherAccountBindingsView.fromJson(Map<String, dynamic> json) =>
      LauncherAccountBindingsView(
        bindings: _list(json['bindings'], (item) => LauncherAccountBindingView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'bindings': [for (final item in bindings) item.toJson()],
      };
}

class LauncherAccountList {
  const LauncherAccountList({
    this.accounts = const [],
    this.selectedAccountId = null,
  });
  final List<LauncherAccountView> accounts;
  final String? selectedAccountId;

  factory LauncherAccountList.fromJson(Map<String, dynamic> json) =>
      LauncherAccountList(
        accounts: _list(json['accounts'], (item) => LauncherAccountView.fromJson(_object(item))),
        selectedAccountId: _stringOrNull(json['selectedAccountId']),
      );

  Map<String, dynamic> toJson() => {
        'accounts': [for (final item in accounts) item.toJson()],
        'selectedAccountId': selectedAccountId,
      };
}

class LauncherAccountView {
  const LauncherAccountView({
    this.id = '',
    this.provider = '',
    this.username = '',
    this.profileId = null,
    this.offline = false,
    this.selected = false,
    this.expiresAt = null,
  });
  final String id;
  final String provider;
  final String username;
  final String? profileId;
  final bool offline;
  final bool selected;
  final String? expiresAt;

  factory LauncherAccountView.fromJson(Map<String, dynamic> json) =>
      LauncherAccountView(
        id: _string(json['id']),
        provider: _string(json['provider']),
        username: _string(json['username']),
        profileId: _stringOrNull(json['profileId']),
        offline: _bool(json['offline']),
        selected: _bool(json['selected']),
        expiresAt: _stringOrNull(json['expiresAt']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'provider': provider,
        'username': username,
        'profileId': profileId,
        'offline': offline,
        'selected': selected,
        'expiresAt': expiresAt,
      };
}

class LauncherCommandCatalog {
  const LauncherCommandCatalog({
    this.commands = const [],
  });
  final List<LauncherCommandView> commands;

  factory LauncherCommandCatalog.fromJson(Map<String, dynamic> json) =>
      LauncherCommandCatalog(
        commands: _list(json['commands'], (item) => LauncherCommandView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'commands': [for (final item in commands) item.toJson()],
      };
}

class LauncherCommandParamView {
  const LauncherCommandParamView({
    this.name = '',
    this.kind = '',
    this.wireType = '',
    this.required = false,
    this.position = null,
    this.longName = null,
    this.shortName = null,
    this.help = null,
    this.enumValues = const [],
    this.effect = null,
    this.dependencies = null,
    this.requires = null,
    this.hasCompleter = false,
    this.control = '',
  });
  final String name;
  final String kind;
  final String wireType;
  final bool required;
  final int? position;
  final String? longName;
  final String? shortName;
  final String? help;
  final List<String> enumValues;
  final String? effect;
  final List<String>? dependencies;
  final List<String>? requires;
  final bool hasCompleter;
  final String control;

  factory LauncherCommandParamView.fromJson(Map<String, dynamic> json) =>
      LauncherCommandParamView(
        name: _string(json['name']),
        kind: _string(json['kind']),
        wireType: _string(json['wireType']),
        required: _bool(json['required']),
        position: _intOrNull(json['position']),
        longName: _stringOrNull(json['longName']),
        shortName: _stringOrNull(json['shortName']),
        help: _stringOrNull(json['help']),
        enumValues: _list(json['enumValues'], (item) => _string(item)),
        effect: _stringOrNull(json['effect']),
        dependencies: json['dependencies'] == null ? null : _list(json['dependencies'], (item) => _string(item)),
        requires: json['requires'] == null ? null : _list(json['requires'], (item) => _string(item)),
        hasCompleter: _bool(json['hasCompleter']),
        control: _string(json['control']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'kind': kind,
        'wireType': wireType,
        'required': required,
        'position': position,
        'longName': longName,
        'shortName': shortName,
        'help': help,
        'enumValues': enumValues,
        'effect': effect,
        'dependencies': dependencies,
        'requires': requires,
        'hasCompleter': hasCompleter,
        'control': control,
      };
}

class LauncherCommandView {
  const LauncherCommandView({
    this.id = '',
    this.path = const [],
    this.summary = null,
    this.description = null,
    this.examples = const [],
    this.params = const [],
    this.execution = '',
    this.preflight = null,
    this.payloadType = null,
  });
  final String id;
  final List<String> path;
  final String? summary;
  final String? description;
  final List<String> examples;
  final List<LauncherCommandParamView> params;
  final String execution;
  final String? preflight;
  final String? payloadType;

  factory LauncherCommandView.fromJson(Map<String, dynamic> json) =>
      LauncherCommandView(
        id: _string(json['id']),
        path: _list(json['path'], (item) => _string(item)),
        summary: _stringOrNull(json['summary']),
        description: _stringOrNull(json['description']),
        examples: _list(json['examples'], (item) => _string(item)),
        params: _list(json['params'], (item) => LauncherCommandParamView.fromJson(_object(item))),
        execution: _string(json['execution']),
        preflight: _stringOrNull(json['preflight']),
        payloadType: _stringOrNull(json['payloadType']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'path': path,
        'summary': summary,
        'description': description,
        'examples': examples,
        'params': [for (final item in params) item.toJson()],
        'execution': execution,
        'preflight': preflight,
        'payloadType': payloadType,
      };
}

class LauncherDaemonStatusView {
  const LauncherDaemonStatusView({
    this.listening = false,
    this.socketPath = '',
    this.pid = null,
    this.pidAlive = false,
    this.running = false,
  });
  final bool listening;
  final String socketPath;
  final int? pid;
  final bool pidAlive;
  final bool running;

  factory LauncherDaemonStatusView.fromJson(Map<String, dynamic> json) =>
      LauncherDaemonStatusView(
        listening: _bool(json['listening']),
        socketPath: _string(json['socketPath']),
        pid: _intOrNull(json['pid']),
        pidAlive: _bool(json['pidAlive']),
        running: _bool(json['running']),
      );

  Map<String, dynamic> toJson() => {
        'listening': listening,
        'socketPath': socketPath,
        'pid': pid,
        'pidAlive': pidAlive,
        'running': running,
      };
}

class LauncherDoctorDiagnosticView {
  const LauncherDoctorDiagnosticView({
    this.area = '',
    this.probe = '',
    this.code = '',
    this.severity = '',
    this.remediation = null,
    this.repairDisposition = '',
  });
  final String area;
  final String probe;
  final String code;
  final String severity;
  final String? remediation;
  final String repairDisposition;

  factory LauncherDoctorDiagnosticView.fromJson(Map<String, dynamic> json) =>
      LauncherDoctorDiagnosticView(
        area: _string(json['area']),
        probe: _string(json['probe']),
        code: _string(json['code']),
        severity: _string(json['severity']),
        remediation: _stringOrNull(json['remediation']),
        repairDisposition: _string(json['repairDisposition']),
      );

  Map<String, dynamic> toJson() => {
        'area': area,
        'probe': probe,
        'code': code,
        'severity': severity,
        'remediation': remediation,
        'repairDisposition': repairDisposition,
      };
}

class LauncherDoctorView {
  const LauncherDoctorView({
    this.healthy = false,
    this.truncated = false,
    this.diagnostics = const [],
  });
  final bool healthy;
  final bool truncated;
  final List<LauncherDoctorDiagnosticView> diagnostics;

  factory LauncherDoctorView.fromJson(Map<String, dynamic> json) =>
      LauncherDoctorView(
        healthy: _bool(json['healthy']),
        truncated: _bool(json['truncated']),
        diagnostics: _list(json['diagnostics'], (item) => LauncherDoctorDiagnosticView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'healthy': healthy,
        'truncated': truncated,
        'diagnostics': [for (final item in diagnostics) item.toJson()],
      };
}

class LauncherGameCapabilities {
  const LauncherGameCapabilities({
    this.contributesInstances = false,
    this.usesAccounts = false,
    this.hasMods = false,
    this.managesInstall = false,
    this.managesLaunch = false,
    this.externalStore = null,
  });
  final bool contributesInstances;
  final bool usesAccounts;
  final bool hasMods;
  final bool managesInstall;
  final bool managesLaunch;
  final String? externalStore;

  factory LauncherGameCapabilities.fromJson(Map<String, dynamic> json) =>
      LauncherGameCapabilities(
        contributesInstances: _bool(json['contributesInstances']),
        usesAccounts: _bool(json['usesAccounts']),
        hasMods: _bool(json['hasMods']),
        managesInstall: _bool(json['managesInstall']),
        managesLaunch: _bool(json['managesLaunch']),
        externalStore: _stringOrNull(json['externalStore']),
      );

  Map<String, dynamic> toJson() => {
        'contributesInstances': contributesInstances,
        'usesAccounts': usesAccounts,
        'hasMods': hasMods,
        'managesInstall': managesInstall,
        'managesLaunch': managesLaunch,
        'externalStore': externalStore,
      };
}

class LauncherGameInstallEvidence {
  const LauncherGameInstallEvidence({
    this.source = '',
    this.buildId = null,
    this.updatedAt = null,
  });
  final String source;
  final String? buildId;
  final String? updatedAt;

  factory LauncherGameInstallEvidence.fromJson(Map<String, dynamic> json) =>
      LauncherGameInstallEvidence(
        source: _string(json['source']),
        buildId: _stringOrNull(json['buildId']),
        updatedAt: _stringOrNull(json['updatedAt']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'buildId': buildId,
        'updatedAt': updatedAt,
      };
}

class LauncherGameList {
  const LauncherGameList({
    this.games = const [],
  });
  final List<LauncherGameView> games;

  factory LauncherGameList.fromJson(Map<String, dynamic> json) =>
      LauncherGameList(
        games: _list(json['games'], (item) => LauncherGameView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'games': [for (final item in games) item.toJson()],
      };
}

class LauncherGameState {
  const LauncherGameState({
    this.id = '',
    this.displayName = '',
    this.ready = false,
    this.summary = '',
    this.next = null,
    this.steps = const [],
    this.selectedAccountId = null,
    this.selectedInstanceId = null,
    this.instances = const [],
    required this.capabilities,
    this.installState = '',
    this.installDetail = null,
    this.installEvidence = null,
    this.image = null,
  });
  final String id;
  final String displayName;
  final bool ready;
  final String summary;
  final String? next;
  final List<LauncherStepView> steps;
  final String? selectedAccountId;
  final String? selectedInstanceId;
  final List<LauncherInstanceView> instances;
  final LauncherGameCapabilities capabilities;
  final String installState;
  final String? installDetail;
  final LauncherGameInstallEvidence? installEvidence;
  final ImageRef? image;

  factory LauncherGameState.fromJson(Map<String, dynamic> json) =>
      LauncherGameState(
        id: _string(json['id']),
        displayName: _string(json['displayName']),
        ready: _bool(json['ready']),
        summary: _string(json['summary']),
        next: _stringOrNull(json['next']),
        steps: _list(json['steps'], (item) => LauncherStepView.fromJson(_object(item))),
        selectedAccountId: _stringOrNull(json['selectedAccountId']),
        selectedInstanceId: _stringOrNull(json['selectedInstanceId']),
        instances: _list(json['instances'], (item) => LauncherInstanceView.fromJson(_object(item))),
        capabilities: LauncherGameCapabilities.fromJson(_object(json['capabilities'])),
        installState: _string(json['installState']),
        installDetail: _stringOrNull(json['installDetail']),
        installEvidence: json['installEvidence'] == null ? null : LauncherGameInstallEvidence.fromJson(_object(json['installEvidence'])),
        image: json['image'] == null ? null : ImageRef.fromJson(_object(json['image'])),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'displayName': displayName,
        'ready': ready,
        'summary': summary,
        'next': next,
        'steps': [for (final item in steps) item.toJson()],
        'selectedAccountId': selectedAccountId,
        'selectedInstanceId': selectedInstanceId,
        'instances': [for (final item in instances) item.toJson()],
        'capabilities': capabilities.toJson(),
        'installState': installState,
        'installDetail': installDetail,
        'installEvidence': installEvidence?.toJson(),
        'image': image?.toJson(),
      };
}

class LauncherGameView {
  const LauncherGameView({
    this.id = '',
    this.displayName = '',
    this.ready = false,
    this.summary = '',
    this.next = null,
    this.steps = const [],
    this.image = null,
  });
  final String id;
  final String displayName;
  final bool ready;
  final String summary;
  final String? next;
  final List<LauncherStepView> steps;
  final ImageRef? image;

  factory LauncherGameView.fromJson(Map<String, dynamic> json) =>
      LauncherGameView(
        id: _string(json['id']),
        displayName: _string(json['displayName']),
        ready: _bool(json['ready']),
        summary: _string(json['summary']),
        next: _stringOrNull(json['next']),
        steps: _list(json['steps'], (item) => LauncherStepView.fromJson(_object(item))),
        image: json['image'] == null ? null : ImageRef.fromJson(_object(json['image'])),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'displayName': displayName,
        'ready': ready,
        'summary': summary,
        'next': next,
        'steps': [for (final item in steps) item.toJson()],
        'image': image?.toJson(),
      };
}

class LauncherInstanceView {
  const LauncherInstanceView({
    this.id = '',
    this.name = '',
    this.gameId = '',
    this.gameVersion = '',
    this.loader = null,
    this.selected = false,
    this.installed = false,
    this.pendingInstall = false,
    this.accountId = null,
    required this.java,
    required this.launch,
  });
  final String id;
  final String name;
  final String gameId;
  final String gameVersion;
  final LauncherLoaderView? loader;
  final bool selected;
  final bool installed;
  final bool pendingInstall;
  final String? accountId;
  final LauncherJavaView java;
  final LauncherLaunchView launch;

  factory LauncherInstanceView.fromJson(Map<String, dynamic> json) =>
      LauncherInstanceView(
        id: _string(json['id']),
        name: _string(json['name']),
        gameId: _string(json['gameId']),
        gameVersion: _string(json['gameVersion']),
        loader: json['loader'] == null ? null : LauncherLoaderView.fromJson(_object(json['loader'])),
        selected: _bool(json['selected']),
        installed: _bool(json['installed']),
        pendingInstall: _bool(json['pendingInstall']),
        accountId: _stringOrNull(json['accountId']),
        java: LauncherJavaView.fromJson(_object(json['java'])),
        launch: LauncherLaunchView.fromJson(_object(json['launch'])),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'gameId': gameId,
        'gameVersion': gameVersion,
        'loader': loader?.toJson(),
        'selected': selected,
        'installed': installed,
        'pendingInstall': pendingInstall,
        'accountId': accountId,
        'java': java.toJson(),
        'launch': launch.toJson(),
      };
}

class LauncherJavaView {
  const LauncherJavaView({
    this.mode = '',
    this.target = null,
    this.requiredMajor = null,
  });
  final String mode;
  final String? target;
  final int? requiredMajor;

  factory LauncherJavaView.fromJson(Map<String, dynamic> json) =>
      LauncherJavaView(
        mode: _string(json['mode']),
        target: _stringOrNull(json['target']),
        requiredMajor: _intOrNull(json['requiredMajor']),
      );

  Map<String, dynamic> toJson() => {
        'mode': mode,
        'target': target,
        'requiredMajor': requiredMajor,
      };
}

class LauncherLaunchView {
  const LauncherLaunchView({
    this.minimumMemoryMiB = 0,
    this.maximumMemoryMiB = 0,
    required this.window,
    required this.server,
    this.extraJvmArguments = const [],
    this.environmentVariables = const {},
    this.preLaunchCommand = null,
    this.postExitCommand = null,
  });
  final int minimumMemoryMiB;
  final int maximumMemoryMiB;
  final LauncherWindowView window;
  final LauncherServerView server;
  final List<String> extraJvmArguments;
  final Map<String, String> environmentVariables;
  final String? preLaunchCommand;
  final String? postExitCommand;

  factory LauncherLaunchView.fromJson(Map<String, dynamic> json) =>
      LauncherLaunchView(
        minimumMemoryMiB: _int(json['minimumMemoryMiB']),
        maximumMemoryMiB: _int(json['maximumMemoryMiB']),
        window: LauncherWindowView.fromJson(_object(json['window'])),
        server: LauncherServerView.fromJson(_object(json['server'])),
        extraJvmArguments: _list(json['extraJvmArguments'], (item) => _string(item)),
        environmentVariables: _map(json['environmentVariables'], (item) => _string(item)),
        preLaunchCommand: _stringOrNull(json['preLaunchCommand']),
        postExitCommand: _stringOrNull(json['postExitCommand']),
      );

  Map<String, dynamic> toJson() => {
        'minimumMemoryMiB': minimumMemoryMiB,
        'maximumMemoryMiB': maximumMemoryMiB,
        'window': window.toJson(),
        'server': server.toJson(),
        'extraJvmArguments': extraJvmArguments,
        'environmentVariables': environmentVariables,
        'preLaunchCommand': preLaunchCommand,
        'postExitCommand': postExitCommand,
      };
}

class LauncherLoaderView {
  const LauncherLoaderView({
    this.uid = '',
    this.name = '',
    this.version = '',
  });
  final String uid;
  final String name;
  final String version;

  factory LauncherLoaderView.fromJson(Map<String, dynamic> json) =>
      LauncherLoaderView(
        uid: _string(json['uid']),
        name: _string(json['name']),
        version: _string(json['version']),
      );

  Map<String, dynamic> toJson() => {
        'uid': uid,
        'name': name,
        'version': version,
      };
}

class LauncherOperationListView {
  const LauncherOperationListView({
    this.operations = const [],
  });
  final List<LauncherOperationSummaryView> operations;

  factory LauncherOperationListView.fromJson(Map<String, dynamic> json) =>
      LauncherOperationListView(
        operations: _list(json['operations'], (item) => LauncherOperationSummaryView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'operations': [for (final item in operations) item.toJson()],
      };
}

class LauncherOperationSummaryView {
  const LauncherOperationSummaryView({
    this.operationId = '',
    this.title = '',
    this.status = '',
    this.fraction = 0,
    this.stage = null,
    this.startedAt = '',
    this.completedAt = null,
  });
  final String operationId;
  final String title;
  final String status;
  final double fraction;
  final String? stage;
  final String startedAt;
  final String? completedAt;

  factory LauncherOperationSummaryView.fromJson(Map<String, dynamic> json) =>
      LauncherOperationSummaryView(
        operationId: _string(json['operationId']),
        title: _string(json['title']),
        status: _string(json['status']),
        fraction: _double(json['fraction']),
        stage: _stringOrNull(json['stage']),
        startedAt: _string(json['startedAt']),
        completedAt: _stringOrNull(json['completedAt']),
      );

  Map<String, dynamic> toJson() => {
        'operationId': operationId,
        'title': title,
        'status': status,
        'fraction': fraction,
        'stage': stage,
        'startedAt': startedAt,
        'completedAt': completedAt,
      };
}

class LauncherOverview {
  const LauncherOverview({
    this.accounts = const [],
    this.selectedAccountId = null,
    this.games = const [],
  });
  final List<LauncherAccountView> accounts;
  final String? selectedAccountId;
  final List<LauncherGameState> games;

  factory LauncherOverview.fromJson(Map<String, dynamic> json) =>
      LauncherOverview(
        accounts: _list(json['accounts'], (item) => LauncherAccountView.fromJson(_object(item))),
        selectedAccountId: _stringOrNull(json['selectedAccountId']),
        games: _list(json['games'], (item) => LauncherGameState.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'accounts': [for (final item in accounts) item.toJson()],
        'selectedAccountId': selectedAccountId,
        'games': [for (final item in games) item.toJson()],
      };
}

class LauncherServerView {
  const LauncherServerView({
    this.address = null,
    this.port = null,
  });
  final String? address;
  final int? port;

  factory LauncherServerView.fromJson(Map<String, dynamic> json) =>
      LauncherServerView(
        address: _stringOrNull(json['address']),
        port: _intOrNull(json['port']),
      );

  Map<String, dynamic> toJson() => {
        'address': address,
        'port': port,
      };
}

class LauncherSettingView {
  const LauncherSettingView({
    this.key = '',
    this.value = '',
    this.source = '',
    this.defaultValue = '',
    this.description = null,
    this.allowed = const [],
  });
  final String key;
  final String value;
  final String source;
  final String defaultValue;
  final String? description;
  final List<String> allowed;

  factory LauncherSettingView.fromJson(Map<String, dynamic> json) =>
      LauncherSettingView(
        key: _string(json['key']),
        value: _string(json['value']),
        source: _string(json['source']),
        defaultValue: _string(json['default']),
        description: _stringOrNull(json['description']),
        allowed: _list(json['allowed'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'key': key,
        'value': value,
        'source': source,
        'default': defaultValue,
        'description': description,
        'allowed': allowed,
      };
}

class LauncherSettingsList {
  const LauncherSettingsList({
    this.settings = const [],
  });
  final List<LauncherSettingView> settings;

  factory LauncherSettingsList.fromJson(Map<String, dynamic> json) =>
      LauncherSettingsList(
        settings: _list(json['settings'], (item) => LauncherSettingView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'settings': [for (final item in settings) item.toJson()],
      };
}

class LauncherShareCheckView {
  const LauncherShareCheckView({
    required this.profile,
    this.status = '',
    this.remoteRevision = 0,
    this.detail = null,
  });
  final LauncherShareProfileView profile;
  final String status;
  final int remoteRevision;
  final String? detail;

  factory LauncherShareCheckView.fromJson(Map<String, dynamic> json) =>
      LauncherShareCheckView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        status: _string(json['status']),
        remoteRevision: _int(json['remoteRevision']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'status': status,
        'remoteRevision': remoteRevision,
        'detail': detail,
      };
}

class LauncherShareCodeView {
  const LauncherShareCodeView({
    required this.profile,
    this.code = '',
  });
  final LauncherShareProfileView profile;
  final String code;

  factory LauncherShareCodeView.fromJson(Map<String, dynamic> json) =>
      LauncherShareCodeView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        code: _string(json['code']),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'code': code,
      };
}

class LauncherShareImportView {
  const LauncherShareImportView({
    required this.profile,
    this.updated = false,
    this.applied = const [],
    this.warnings = const [],
  });
  final LauncherShareProfileView profile;
  final bool updated;
  final List<String> applied;
  final List<String> warnings;

  factory LauncherShareImportView.fromJson(Map<String, dynamic> json) =>
      LauncherShareImportView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        updated: _bool(json['updated']),
        applied: _list(json['applied'], (item) => _string(item)),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'updated': updated,
        'applied': applied,
        'warnings': warnings,
      };
}

class LauncherSharePreviewView {
  const LauncherSharePreviewView({
    this.name = '',
    this.profileName = '',
    this.gameId = '',
    this.gameName = '',
    this.revision = 0,
    this.revisionId = '',
    this.codeLength = 0,
    this.sourceKind = '',
    this.feed = null,
    this.canApply = false,
    this.summary = '',
    this.steps = const [],
    this.sources = const [],
    this.downloadBytes = 0,
    this.conflicts = const [],
    this.warnings = const [],
  });
  final String name;
  final String profileName;
  final String gameId;
  final String gameName;
  final int revision;
  final String revisionId;
  final int codeLength;
  final String sourceKind;
  final String? feed;
  final bool canApply;
  final String summary;
  final List<String> steps;
  final List<LauncherShareSourceView> sources;
  final int downloadBytes;
  final List<String> conflicts;
  final List<String> warnings;

  factory LauncherSharePreviewView.fromJson(Map<String, dynamic> json) =>
      LauncherSharePreviewView(
        name: _string(json['name']),
        profileName: _string(json['profileName']),
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        revision: _int(json['revision']),
        revisionId: _string(json['revisionId']),
        codeLength: _int(json['codeLength']),
        sourceKind: _string(json['sourceKind']),
        feed: _stringOrNull(json['feed']),
        canApply: _bool(json['canApply']),
        summary: _string(json['summary']),
        steps: _list(json['steps'], (item) => _string(item)),
        sources: _list(json['sources'], (item) => LauncherShareSourceView.fromJson(_object(item))),
        downloadBytes: _int(json['downloadBytes']),
        conflicts: _list(json['conflicts'], (item) => _string(item)),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'profileName': profileName,
        'gameId': gameId,
        'gameName': gameName,
        'revision': revision,
        'revisionId': revisionId,
        'codeLength': codeLength,
        'sourceKind': sourceKind,
        'feed': feed,
        'canApply': canApply,
        'summary': summary,
        'steps': steps,
        'sources': [for (final item in sources) item.toJson()],
        'downloadBytes': downloadBytes,
        'conflicts': conflicts,
        'warnings': warnings,
      };
}

class LauncherShareProfileList {
  const LauncherShareProfileList({
    this.profiles = const [],
  });
  final List<LauncherShareProfileView> profiles;

  factory LauncherShareProfileList.fromJson(Map<String, dynamic> json) =>
      LauncherShareProfileList(
        profiles: _list(json['profiles'], (item) => LauncherShareProfileView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'profiles': [for (final item in profiles) item.toJson()],
      };
}

class LauncherShareProfileView {
  const LauncherShareProfileView({
    this.profileId = '',
    this.name = '',
    this.profileName = '',
    this.gameId = '',
    this.gameName = '',
    this.revision = 0,
    this.revisionId = '',
    this.role = '',
    this.policy = '',
    this.localTarget = null,
    this.feed = null,
    this.sourceKind = '',
    this.attachments = 0,
    this.approximateBytes = 0,
    this.description = null,
    this.author = null,
    this.createdAt = '',
    this.updatedAt = '',
    this.lastCheckedAt = null,
    this.lastError = null,
    this.publishedPath = null,
    this.publishedRevisionId = null,
  });
  final String profileId;
  final String name;
  final String profileName;
  final String gameId;
  final String gameName;
  final int revision;
  final String revisionId;
  final String role;
  final String policy;
  final String? localTarget;
  final String? feed;
  final String sourceKind;
  final int attachments;
  final int approximateBytes;
  final String? description;
  final String? author;
  final String createdAt;
  final String updatedAt;
  final String? lastCheckedAt;
  final String? lastError;
  final String? publishedPath;
  final String? publishedRevisionId;

  factory LauncherShareProfileView.fromJson(Map<String, dynamic> json) =>
      LauncherShareProfileView(
        profileId: _string(json['profileId']),
        name: _string(json['name']),
        profileName: _string(json['profileName']),
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        revision: _int(json['revision']),
        revisionId: _string(json['revisionId']),
        role: _string(json['role']),
        policy: _string(json['policy']),
        localTarget: _stringOrNull(json['localTarget']),
        feed: _stringOrNull(json['feed']),
        sourceKind: _string(json['sourceKind']),
        attachments: _int(json['attachments']),
        approximateBytes: _int(json['approximateBytes']),
        description: _stringOrNull(json['description']),
        author: _stringOrNull(json['author']),
        createdAt: _string(json['createdAt']),
        updatedAt: _string(json['updatedAt']),
        lastCheckedAt: _stringOrNull(json['lastCheckedAt']),
        lastError: _stringOrNull(json['lastError']),
        publishedPath: _stringOrNull(json['publishedPath']),
        publishedRevisionId: _stringOrNull(json['publishedRevisionId']),
      );

  Map<String, dynamic> toJson() => {
        'profileId': profileId,
        'name': name,
        'profileName': profileName,
        'gameId': gameId,
        'gameName': gameName,
        'revision': revision,
        'revisionId': revisionId,
        'role': role,
        'policy': policy,
        'localTarget': localTarget,
        'feed': feed,
        'sourceKind': sourceKind,
        'attachments': attachments,
        'approximateBytes': approximateBytes,
        'description': description,
        'author': author,
        'createdAt': createdAt,
        'updatedAt': updatedAt,
        'lastCheckedAt': lastCheckedAt,
        'lastError': lastError,
        'publishedPath': publishedPath,
        'publishedRevisionId': publishedRevisionId,
      };
}

class LauncherSharePublishView {
  const LauncherSharePublishView({
    required this.profile,
    this.path = '',
  });
  final LauncherShareProfileView profile;
  final String path;

  factory LauncherSharePublishView.fromJson(Map<String, dynamic> json) =>
      LauncherSharePublishView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        path: _string(json['path']),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'path': path,
      };
}

class LauncherShareSourceView {
  const LauncherShareSourceView({
    this.kind = '',
    this.prefix = '',
    this.purpose = '',
  });
  final String kind;
  final String prefix;
  final String purpose;

  factory LauncherShareSourceView.fromJson(Map<String, dynamic> json) =>
      LauncherShareSourceView(
        kind: _string(json['kind']),
        prefix: _string(json['prefix']),
        purpose: _string(json['purpose']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'prefix': prefix,
        'purpose': purpose,
      };
}

class LauncherShareSyncItemView {
  const LauncherShareSyncItemView({
    this.profileId = '',
    this.name = '',
    this.status = '',
    this.revision = 0,
    this.detail = null,
  });
  final String profileId;
  final String name;
  final String status;
  final int revision;
  final String? detail;

  factory LauncherShareSyncItemView.fromJson(Map<String, dynamic> json) =>
      LauncherShareSyncItemView(
        profileId: _string(json['profileId']),
        name: _string(json['name']),
        status: _string(json['status']),
        revision: _int(json['revision']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'profileId': profileId,
        'name': name,
        'status': status,
        'revision': revision,
        'detail': detail,
      };
}

class LauncherShareSyncView {
  const LauncherShareSyncView({
    this.items = const [],
    this.succeeded = false,
  });
  final List<LauncherShareSyncItemView> items;
  final bool succeeded;

  factory LauncherShareSyncView.fromJson(Map<String, dynamic> json) =>
      LauncherShareSyncView(
        items: _list(json['items'], (item) => LauncherShareSyncItemView.fromJson(_object(item))),
        succeeded: _bool(json['succeeded']),
      );

  Map<String, dynamic> toJson() => {
        'items': [for (final item in items) item.toJson()],
        'succeeded': succeeded,
      };
}

class LauncherShareTargetList {
  const LauncherShareTargetList({
    this.targets = const [],
    this.errors = const [],
  });
  final List<LauncherShareTargetView> targets;
  final List<String> errors;

  factory LauncherShareTargetList.fromJson(Map<String, dynamic> json) =>
      LauncherShareTargetList(
        targets: _list(json['targets'], (item) => LauncherShareTargetView.fromJson(_object(item))),
        errors: _list(json['errors'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'targets': [for (final item in targets) item.toJson()],
        'errors': errors,
      };
}

class LauncherShareTargetView {
  const LauncherShareTargetView({
    this.gameId = '',
    this.gameName = '',
    this.id = '',
    this.name = '',
    this.version = null,
    this.detail = '',
    this.contentCount = 0,
  });
  final String gameId;
  final String gameName;
  final String id;
  final String name;
  final String? version;
  final String detail;
  final int contentCount;

  factory LauncherShareTargetView.fromJson(Map<String, dynamic> json) =>
      LauncherShareTargetView(
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        id: _string(json['id']),
        name: _string(json['name']),
        version: _stringOrNull(json['version']),
        detail: _string(json['detail']),
        contentCount: _int(json['contentCount']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'gameName': gameName,
        'id': id,
        'name': name,
        'version': version,
        'detail': detail,
        'contentCount': contentCount,
      };
}

class LauncherStepView {
  const LauncherStepView({
    this.label = '',
    this.done = false,
    this.command = null,
  });
  final String label;
  final bool done;
  final String? command;

  factory LauncherStepView.fromJson(Map<String, dynamic> json) =>
      LauncherStepView(
        label: _string(json['label']),
        done: _bool(json['done']),
        command: _stringOrNull(json['command']),
      );

  Map<String, dynamic> toJson() => {
        'label': label,
        'done': done,
        'command': command,
      };
}

class LauncherUpdateApplyView {
  const LauncherUpdateApplyView({
    this.version = '',
    this.path = '',
    this.archive = '',
    this.restartRequired = false,
  });
  final String version;
  final String path;
  final String archive;
  final bool restartRequired;

  factory LauncherUpdateApplyView.fromJson(Map<String, dynamic> json) =>
      LauncherUpdateApplyView(
        version: _string(json['version']),
        path: _string(json['path']),
        archive: _string(json['archive']),
        restartRequired: _bool(json['restartRequired']),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'path': path,
        'archive': archive,
        'restartRequired': restartRequired,
      };
}

class LauncherUpdateView {
  const LauncherUpdateView({
    this.channel = '',
    this.currentVersion = '',
    this.latestVersion = '',
    this.available = false,
    this.verified = false,
    this.source = '',
    this.notes = null,
  });
  final String channel;
  final String currentVersion;
  final String latestVersion;
  final bool available;
  final bool verified;
  final String source;
  final String? notes;

  factory LauncherUpdateView.fromJson(Map<String, dynamic> json) =>
      LauncherUpdateView(
        channel: _string(json['channel']),
        currentVersion: _string(json['currentVersion']),
        latestVersion: _string(json['latestVersion']),
        available: _bool(json['available']),
        verified: _bool(json['verified']),
        source: _string(json['source']),
        notes: _stringOrNull(json['notes']),
      );

  Map<String, dynamic> toJson() => {
        'channel': channel,
        'currentVersion': currentVersion,
        'latestVersion': latestVersion,
        'available': available,
        'verified': verified,
        'source': source,
        'notes': notes,
      };
}

class LauncherWindowView {
  const LauncherWindowView({
    this.width = 0,
    this.height = 0,
    this.fullscreen = false,
  });
  final int width;
  final int height;
  final bool fullscreen;

  factory LauncherWindowView.fromJson(Map<String, dynamic> json) =>
      LauncherWindowView(
        width: _int(json['width']),
        height: _int(json['height']),
        fullscreen: _bool(json['fullscreen']),
      );

  Map<String, dynamic> toJson() => {
        'width': width,
        'height': height,
        'fullscreen': fullscreen,
      };
}

class ModuleAuditEntry {
  const ModuleAuditEntry({
    this.id = '',
    this.verification = '',
    this.permissions = const [],
    this.capabilities = const [],
    this.kind = '',
    this.origin = '',
    this.distribution = '',
    this.execution = '',
  });
  final String id;
  final String verification;
  final List<String> permissions;
  final List<String> capabilities;
  final String kind;
  final String origin;
  final String distribution;
  final String execution;

  factory ModuleAuditEntry.fromJson(Map<String, dynamic> json) =>
      ModuleAuditEntry(
        id: _string(json['id']),
        verification: _string(json['verification']),
        permissions: _list(json['permissions'], (item) => _string(item)),
        capabilities: _list(json['capabilities'], (item) => _string(item)),
        kind: _string(json['kind']),
        origin: _string(json['origin']),
        distribution: _string(json['distribution']),
        execution: _string(json['execution']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'verification': verification,
        'permissions': permissions,
        'capabilities': capabilities,
        'kind': kind,
        'origin': origin,
        'distribution': distribution,
        'execution': execution,
      };
}

class ModuleAuditView {
  const ModuleAuditView({
    this.trustMode = '',
    this.healthy = false,
    this.modules = const [],
    this.errors = const [],
    this.revocation = '',
    this.trustStore = '',
    this.trustStorePath = '',
    this.trustRecords = 0,
    this.warning = '',
    this.bundledRoots = const [],
  });
  final String trustMode;
  final bool healthy;
  final List<ModuleAuditEntry> modules;
  final List<String> errors;
  final String revocation;
  final String trustStore;
  final String trustStorePath;
  final int trustRecords;
  final String warning;
  final List<String> bundledRoots;

  factory ModuleAuditView.fromJson(Map<String, dynamic> json) =>
      ModuleAuditView(
        trustMode: _string(json['trustMode']),
        healthy: _bool(json['healthy']),
        modules: _list(json['modules'], (item) => ModuleAuditEntry.fromJson(_object(item))),
        errors: _list(json['errors'], (item) => _string(item)),
        revocation: _string(json['revocation']),
        trustStore: _string(json['trustStore']),
        trustStorePath: _string(json['trustStorePath']),
        trustRecords: _int(json['trustRecords']),
        warning: _string(json['warning']),
        bundledRoots: _list(json['bundledRoots'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'trustMode': trustMode,
        'healthy': healthy,
        'modules': [for (final item in modules) item.toJson()],
        'errors': errors,
        'revocation': revocation,
        'trustStore': trustStore,
        'trustStorePath': trustStorePath,
        'trustRecords': trustRecords,
        'warning': warning,
        'bundledRoots': bundledRoots,
      };
}

class ModuleListEntry {
  const ModuleListEntry({
    this.id = '',
    this.version = '',
    this.entry = '',
    this.assembly = '',
    this.directory = '',
    this.permissions = const [],
    this.settings = const [],
    this.capabilities = const [],
    this.signed = false,
    this.verification = '',
    this.kind = '',
    this.root = '',
    this.origin = '',
    this.distribution = '',
    this.execution = '',
  });
  final String id;
  final String version;
  final String entry;
  final String assembly;
  final String directory;
  final List<String> permissions;
  final List<String> settings;
  final List<String> capabilities;
  final bool signed;
  final String verification;
  final String kind;
  final String root;
  final String origin;
  final String distribution;
  final String execution;

  factory ModuleListEntry.fromJson(Map<String, dynamic> json) =>
      ModuleListEntry(
        id: _string(json['id']),
        version: _string(json['version']),
        entry: _string(json['entry']),
        assembly: _string(json['assembly']),
        directory: _string(json['directory']),
        permissions: _list(json['permissions'], (item) => _string(item)),
        settings: _list(json['settings'], (item) => _string(item)),
        capabilities: _list(json['capabilities'], (item) => _string(item)),
        signed: _bool(json['signed']),
        verification: _string(json['verification']),
        kind: _string(json['kind']),
        root: _string(json['root']),
        origin: _string(json['origin']),
        distribution: _string(json['distribution']),
        execution: _string(json['execution']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'entry': entry,
        'assembly': assembly,
        'directory': directory,
        'permissions': permissions,
        'settings': settings,
        'capabilities': capabilities,
        'signed': signed,
        'verification': verification,
        'kind': kind,
        'root': root,
        'origin': origin,
        'distribution': distribution,
        'execution': execution,
      };
}

class ModuleListView {
  const ModuleListView({
    this.modules = const [],
    this.trustMode = '',
    this.root = '',
    this.diagnostics = const [],
    this.warning = '',
    this.bundledRoots = const [],
  });
  final List<ModuleListEntry> modules;
  final String trustMode;
  final String root;
  final List<String> diagnostics;
  final String warning;
  final List<String> bundledRoots;

  factory ModuleListView.fromJson(Map<String, dynamic> json) =>
      ModuleListView(
        modules: _list(json['modules'], (item) => ModuleListEntry.fromJson(_object(item))),
        trustMode: _string(json['trustMode']),
        root: _string(json['root']),
        diagnostics: _list(json['diagnostics'], (item) => _string(item)),
        warning: _string(json['warning']),
        bundledRoots: _list(json['bundledRoots'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'modules': [for (final item in modules) item.toJson()],
        'trustMode': trustMode,
        'root': root,
        'diagnostics': diagnostics,
        'warning': warning,
        'bundledRoots': bundledRoots,
      };
}

class ModuleRegistryEntryView {
  const ModuleRegistryEntryView({
    this.id = '',
    this.version = '',
    this.kind = '',
    this.displayName = '',
    this.summary = '',
    this.optional = false,
    this.defaultValue = false,
    this.group = null,
    this.tags = const [],
    this.dependencies = const [],
    this.packageUrl = '',
    this.sha256 = '',
    this.license = null,
    this.homepage = null,
    this.source = null,
    this.installed = false,
    this.installedVersion = null,
    this.updateAvailable = false,
  });
  final String id;
  final String version;
  final String kind;
  final String displayName;
  final String summary;
  final bool optional;
  final bool defaultValue;
  final String? group;
  final List<String> tags;
  final List<String> dependencies;
  final String packageUrl;
  final String sha256;
  final String? license;
  final String? homepage;
  final String? source;
  final bool installed;
  final String? installedVersion;
  final bool updateAvailable;

  factory ModuleRegistryEntryView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryEntryView(
        id: _string(json['id']),
        version: _string(json['version']),
        kind: _string(json['kind']),
        displayName: _string(json['displayName']),
        summary: _string(json['summary']),
        optional: _bool(json['optional']),
        defaultValue: _bool(json['default']),
        group: _stringOrNull(json['group']),
        tags: _list(json['tags'], (item) => _string(item)),
        dependencies: _list(json['dependencies'], (item) => _string(item)),
        packageUrl: _string(json['packageUrl']),
        sha256: _string(json['sha256']),
        license: _stringOrNull(json['license']),
        homepage: _stringOrNull(json['homepage']),
        source: _stringOrNull(json['source']),
        installed: _bool(json['installed']),
        installedVersion: _stringOrNull(json['installedVersion']),
        updateAvailable: _bool(json['updateAvailable']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'kind': kind,
        'displayName': displayName,
        'summary': summary,
        'optional': optional,
        'default': defaultValue,
        'group': group,
        'tags': tags,
        'dependencies': dependencies,
        'packageUrl': packageUrl,
        'sha256': sha256,
        'license': license,
        'homepage': homepage,
        'source': source,
        'installed': installed,
        'installedVersion': installedVersion,
        'updateAvailable': updateAvailable,
      };
}

class ModuleRegistryInstallView {
  const ModuleRegistryInstallView({
    this.requested = '',
    this.source = '',
    this.stale = false,
    this.packages = const [],
  });
  final String requested;
  final String source;
  final bool stale;
  final List<ModuleRegistryInstalledView> packages;

  factory ModuleRegistryInstallView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryInstallView(
        requested: _string(json['requested']),
        source: _string(json['source']),
        stale: _bool(json['stale']),
        packages: _list(json['packages'], (item) => ModuleRegistryInstalledView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'requested': requested,
        'source': source,
        'stale': stale,
        'packages': [for (final item in packages) item.toJson()],
      };
}

class ModuleRegistryInstalledView {
  const ModuleRegistryInstalledView({
    this.id = '',
    this.version = '',
    this.path = '',
    this.replaced = false,
    this.backup = null,
  });
  final String id;
  final String version;
  final String path;
  final bool replaced;
  final String? backup;

  factory ModuleRegistryInstalledView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryInstalledView(
        id: _string(json['id']),
        version: _string(json['version']),
        path: _string(json['path']),
        replaced: _bool(json['replaced']),
        backup: _stringOrNull(json['backup']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'path': path,
        'replaced': replaced,
        'backup': backup,
      };
}

class ModuleRegistrySourceView {
  const ModuleRegistrySourceView({
    this.name = '',
    this.source = '',
    this.stale = false,
    this.warning = null,
  });
  final String name;
  final String source;
  final bool stale;
  final String? warning;

  factory ModuleRegistrySourceView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistrySourceView(
        name: _string(json['name']),
        source: _string(json['source']),
        stale: _bool(json['stale']),
        warning: _stringOrNull(json['warning']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'source': source,
        'stale': stale,
        'warning': warning,
      };
}

class ModuleRegistryUpdateRow {
  const ModuleRegistryUpdateRow({
    this.id = '',
    this.from = '',
    this.to = null,
    this.status = '',
    this.backup = null,
    this.path = null,
    this.reason = null,
  });
  final String id;
  final String from;
  final String? to;
  final String status;
  final String? backup;
  final String? path;
  final String? reason;

  factory ModuleRegistryUpdateRow.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryUpdateRow(
        id: _string(json['id']),
        from: _string(json['from']),
        to: _stringOrNull(json['to']),
        status: _string(json['status']),
        backup: _stringOrNull(json['backup']),
        path: _stringOrNull(json['path']),
        reason: _stringOrNull(json['reason']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'from': from,
        'to': to,
        'status': status,
        'backup': backup,
        'path': path,
        'reason': reason,
      };
}

class ModuleRegistryUpdateView {
  const ModuleRegistryUpdateView({
    this.requested = null,
    this.all = false,
    this.source = '',
    this.modules = const [],
  });
  final String? requested;
  final bool all;
  final String source;
  final List<ModuleRegistryUpdateRow> modules;

  factory ModuleRegistryUpdateView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryUpdateView(
        requested: _stringOrNull(json['requested']),
        all: _bool(json['all']),
        source: _string(json['source']),
        modules: _list(json['modules'], (item) => ModuleRegistryUpdateRow.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'requested': requested,
        'all': all,
        'source': source,
        'modules': [for (final item in modules) item.toJson()],
      };
}

class ModuleRegistryView {
  const ModuleRegistryView({
    this.source = '',
    this.name = '',
    this.issuedAt = '',
    this.expiresAt = '',
    this.stale = false,
    this.warning = null,
    this.modules = const [],
    this.sources = const [],
  });
  final String source;
  final String name;
  final String issuedAt;
  final String expiresAt;
  final bool stale;
  final String? warning;
  final List<ModuleRegistryEntryView> modules;
  final List<ModuleRegistrySourceView> sources;

  factory ModuleRegistryView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryView(
        source: _string(json['source']),
        name: _string(json['name']),
        issuedAt: _string(json['issuedAt']),
        expiresAt: _string(json['expiresAt']),
        stale: _bool(json['stale']),
        warning: _stringOrNull(json['warning']),
        modules: _list(json['modules'], (item) => ModuleRegistryEntryView.fromJson(_object(item))),
        sources: _list(json['sources'], (item) => ModuleRegistrySourceView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'name': name,
        'issuedAt': issuedAt,
        'expiresAt': expiresAt,
        'stale': stale,
        'warning': warning,
        'modules': [for (final item in modules) item.toJson()],
        'sources': [for (final item in sources) item.toJson()],
      };
}

String _string(Object? value) => value is String ? value : value?.toString() ?? '';
String? _stringOrNull(Object? value) => value is String ? value : value?.toString();
int _int(Object? value) => value is int ? value : value is num ? value.toInt() : int.tryParse(value?.toString() ?? '') ?? 0;
int? _intOrNull(Object? value) => value is int ? value : value is num ? value.toInt() : int.tryParse(value?.toString() ?? '');
double _double(Object? value) => value is double ? value : value is num ? value.toDouble() : double.tryParse(value?.toString() ?? '') ?? 0;
double? _doubleOrNull(Object? value) => value is double ? value : value is num ? value.toDouble() : double.tryParse(value?.toString() ?? '');
bool _bool(Object? value) => value is bool ? value : value?.toString().toLowerCase() == 'true';
bool? _boolOrNull(Object? value) => value is bool ? value : value == null ? null : value.toString().toLowerCase() == 'true';
Map<String, dynamic> _object(Object? value) => value is Map<String, dynamic> ? value : value is Map ? Map<String, dynamic>.from(value) : <String, dynamic>{};
List<T> _list<T>(Object? value, T Function(Object?) convert) => value is List ? [for (final item in value) convert(item)] : <T>[];
Map<String, T> _map<T>(Object? value, T Function(Object?) convert) => value is Map ? {for (final entry in value.entries) entry.key.toString(): convert(entry.value)} : <String, T>{};
