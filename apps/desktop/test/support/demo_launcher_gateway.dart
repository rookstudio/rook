import 'dart:convert';

import 'package:rook_desktop/src/backend/fake_launcher_gateway.dart';
import 'package:rook_desktop/src/domain/overview.dart';
import 'package:rook_desktop/src/protocol/rook/v1/launcher.pb.dart';

/// A test-only fake seeded with the demo modules, catalog and library entries
/// the desktop widget tests render.
class DemoLauncherGateway extends FakeLauncherGateway {
  // ignore: use_super_parameters
  DemoLauncherGateway({
    Duration commandStep = const Duration(milliseconds: 160),
    bool doctorHealthy = true,
    Overview? overview,
  }) : super(
         commandStep: commandStep,
         doctorHealthy: doctorHealthy,
         overview: overview ?? demoSeedOverview(),
         commandCatalog: demoCommandCatalog,
         modules: demoModules,
         registryModules: demoRegistryModules,
         libraryGames: demoLibraryGames,
         libraryDetail: demoLibraryDetail,
       );

  @override
  Future<CommandResult> runCommand(List<String> argv) async {
    if (argv.length == 3 &&
        argv[0] == 'minecraft' &&
        argv[1] == 'java' &&
        argv[2] == 'list') {
      final fields = [
        for (final game in demoSeedOverview().games)
          for (final instance in game.instances)
            CommandField(
              label: instance.id,
              value:
                  'Automatic → /usr/lib/jvm/java-21-openjdk/bin/java'
                  '${instance.javaLabel.isNotEmpty ? ' (${instance.javaLabel})' : ''}',
            ),
      ];
      return CommandResult(
        succeeded: true,
        fields: fields,
        dataJson: jsonEncode({
          'succeeded': true,
          'fields': [
            for (final field in fields)
              {'label': field.label, 'value': field.value},
          ],
          'payload': null,
        }),
      );
    }
    return super.runCommand(argv);
  }
}

Overview demoSeedOverview() {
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

final List<Map<String, Object?>> demoCommandCatalog = [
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
];

final List<Map<String, Object?>> demoModules = [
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

final List<Map<String, Object?>> demoRegistryModules = [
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

final List<Map<String, Object?>> demoLibraryGames = [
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

Map<String, Object?> demoLibraryDetail(Map<String, Object?> game) {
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
