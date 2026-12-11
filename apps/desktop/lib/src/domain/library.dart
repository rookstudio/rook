/// Tolerant decoders for the library catalog's typed command payloads.
///
/// The desktop talks to the daemon through the generic command envelope, so
/// these models live beside the overview instead of being generated protocol
/// types. The listing is unified: local recipes and module contributions arrive
/// as one row shape, while older modules that publish only the local fields keep
/// decoding with their source and platform id inferred. Missing optional fields
/// never fail a page render.
library;

import 'package:rook_desktop/src/domain/overview.dart';

class LocalLibrary {
  LocalLibrary({List<LocalLibraryGame>? games, this.total = 0})
    : games = games ?? <LocalLibraryGame>[];

  final List<LocalLibraryGame> games;
  final int total;

  bool get isEmpty => games.isEmpty;

  factory LocalLibrary.fromJson(Object? json) {
    final root = _map(json);
    final games = [
      for (final item in _list(root['games']))
        if (item is Map<String, dynamic>) LocalLibraryGame.fromJson(item),
    ];
    return LocalLibrary(
      games: games,
      total: _integer(root['total'], games.length),
    );
  }
}

class LocalLibraryGame {
  LocalLibraryGame({
    this.id = '',
    this.gameId = '',
    this.name = '',
    this.sortName = '',
    this.year,
    this.developer = '',
    this.platform = '',
    this.genres = const [],
    this.categories = const [],
    this.tags = const [],
    this.runner = '',
    this.runnerKind = '',
    this.profileCount = 0,
    this.favorite = false,
    this.hidden = false,
    this.ready = false,
    this.summary = '',
    this.lastLaunchedAt = '',
    this.playtimeSeconds = 0,
    this.artworkPath = '',
    String source = '',
    String kind = '',
    this.installState = '',
    this.installDetail = '',
    this.launchCount = 0,
    this.addedAt = '',
    this.next = '',
    this.stale = false,
  }) : _source = source.trim().toLowerCase(),
       _kind = kind.trim().toLowerCase();

  /// The short id the local module uses for recipes (`library status <id>`).
  final String id;

  /// The full platform id the contribution registers with the game registry,
  /// for example `library:hades` or `steam:570`.
  final String gameId;

  final String name;
  final String sortName;
  final int? year;
  final String developer;
  final String platform;
  final List<String> genres;
  final List<String> categories;
  final List<String> tags;
  final String runner;
  final String runnerKind;
  final int profileCount;
  final bool favorite;
  final bool hidden;
  final bool ready;
  final String summary;
  final String lastLaunchedAt;
  final int playtimeSeconds;
  final String artworkPath;
  final String installState;
  final String installDetail;
  final int launchCount;
  final String addedAt;
  final String next;

  /// True when the catalog serves a durable last-known projection because the
  /// live game status no longer reports this id. Such a row is never ready and
  /// must not expose local recipe actions.
  final bool stale;

  final String _source;
  final String _kind;

  /// The stable origin token: `local`, `steam`, `recipe`, `module`, or another
  /// source a module declares. Older modules publish no source; a short id is
  /// the legacy local listing, a namespaced id is a module contribution.
  String get source => _source.isNotEmpty ? _source : _inferredSource;

  String get _inferredSource {
    final full = (gameId.isNotEmpty ? gameId : id).toLowerCase();
    if (full.startsWith('library:')) return 'local';
    if (full.startsWith('steam:')) return 'steam';
    return full.contains(':') ? 'module' : 'local';
  }

  /// The display bucket the catalog assigned, falling back to the same default
  /// the module uses (`local`, `store`, `recipe`, `module`).
  String get kind {
    if (_kind.isNotEmpty) return _kind;
    return switch (source) {
      'local' => 'local',
      'steam' => 'store',
      'recipe' => 'recipe',
      _ => 'module',
    };
  }

  /// Whether this row is owned by the local recipe module.
  bool get isLocal => source == 'local';

  /// Whether the row may expose edit/status/remove/play. A stale projection
  /// still remembers its local origin but has no live module behind it.
  bool get hasLocalActions => isLocal && !stale;

  /// The game id the overview and workspace pages use.
  String get platformId {
    if (gameId.isNotEmpty) return gameId;
    if (id.isEmpty) return '';
    if (isLocal) return id.startsWith('library:') ? id : 'library:$id';
    return id;
  }

  String get sourceLabel => _tokenLabel(source);

  String get kindLabel => _tokenLabel(kind);

  String get installStateLabel => _tokenLabel(installState);

  /// The state chip the grid reads: local entries keep the recipe readiness
  /// vocabulary; module entries show the install state they publish.
  String get stateLabel {
    if (stale) return 'STALE';
    if (!isLocal && installState.isNotEmpty) return installStateLabel;
    return ready ? 'READY' : 'SETUP';
  }

  factory LocalLibraryGame.fromJson(Map<String, dynamic> json) {
    return LocalLibraryGame(
      id: _text(json['id']),
      gameId: _text(json['gameId']),
      name: _text(json['name']),
      sortName: _text(json['sortName']),
      year: json['year'] is num ? (json['year'] as num).toInt() : null,
      developer: _text(json['developer']),
      platform: _text(json['platform']),
      genres: _strings(json['genres']),
      categories: _strings(json['categories']),
      tags: _strings(json['tags']),
      runner: _text(json['runner']),
      runnerKind: _text(json['runnerKind']),
      profileCount: _integer(json['profileCount']),
      favorite: _boolean(json['favorite']),
      hidden: _boolean(json['hidden']),
      ready: _boolean(json['ready']),
      summary: _text(json['summary']),
      lastLaunchedAt: _text(json['lastLaunchedAt']),
      playtimeSeconds: _integer(json['playtimeSeconds']),
      artworkPath: _text(json['artworkPath']),
      source: _text(json['source']),
      kind: _text(json['kind']),
      installState: _text(json['installState']),
      installDetail: _text(json['installDetail']),
      launchCount: _integer(json['launchCount']),
      addedAt: _text(json['addedAt']),
      next: _text(json['next']),
      stale: _boolean(json['stale']) || _factIsTrue(json['facts'], 'stale'),
    );
  }

  String get sortKey => sortName.trim().isEmpty ? name : sortName;
}

/// The overview games the unified library listing does not already contain.
///
/// `library list` now returns local recipes and module contributions together,
/// so a contribution that already appears as an entry must not be rendered a
/// second time as an overview module card. Older library modules list only
/// local recipes; those entries still cover their `library:<id>` overview
/// game, while every other module game keeps its card.
List<Game> uncoveredOverviewGames(LocalLibrary? library, Iterable<Game> games) {
  if (library == null) return games.toList();
  final covered = <String>{};
  for (final entry in library.games) {
    covered.add(entry.platformId);
    covered.add(entry.id);
    if (entry.isLocal) covered.add('library:${entry.id}');
  }
  return [
    for (final game in games)
      if (!covered.contains(game.id)) game,
  ];
}

String _tokenLabel(String token) =>
    token.trim().isEmpty ? '' : token.trim().replaceAll('-', ' ').toUpperCase();

/// Reads a boolean fact tolerantly: newer payloads carry a top-level flag, but
/// the catalog also publishes `facts["stale"] = "true"` for older readers.
bool _factIsTrue(Object? value, String key) {
  if (value is! Map) return false;
  final fact = value[key];
  return fact == true || (fact is String && fact.toLowerCase() == 'true');
}

class LocalLibraryDetail {
  const LocalLibraryDetail({
    this.id = '',
    this.name = '',
    this.sortName = '',
    this.year,
    this.developer = '',
    this.publisher = '',
    this.platform = '',
    this.description = '',
    this.genres = const [],
    this.categories = const [],
    this.tags = const [],
    this.favorite = false,
    this.hidden = false,
    this.notes = '',
    this.logoPath = '',
    this.logoFound = false,
    this.coverPath = '',
    this.coverFound = false,
    this.runner = '',
    this.runnerKind = '',
    this.runnerId = '',
    this.wineArch = '',
    this.dllOverrides = const [],
    this.wrappers = const [],
    this.executable = '',
    this.workingDirectory = '',
    this.prefix = '',
    this.arguments = '',
    this.environmentKeys = const [],
    this.executableFound = false,
    this.runnerFound = false,
    this.workingDirectoryFound = false,
    this.prefixFound = false,
    this.ready = false,
    this.summary = '',
    this.next = '',
    this.command = '',
    this.defaultProfileId = '',
    this.selectedProfileId = '',
    this.addedAt = '',
    this.lastLaunchedAt = '',
    this.playtimeSeconds = 0,
    this.launchCount = 0,
    this.profiles = const [],
  });

  final String id;
  final String name;
  final String sortName;
  final int? year;
  final String developer;
  final String publisher;
  final String platform;
  final String description;
  final List<String> genres;
  final List<String> categories;
  final List<String> tags;
  final bool favorite;
  final bool hidden;
  final String notes;
  final String logoPath;
  final bool logoFound;
  final String coverPath;
  final bool coverFound;
  final String runner;
  final String runnerKind;
  final String runnerId;
  final String wineArch;
  final List<String> dllOverrides;
  final List<String> wrappers;
  final String executable;
  final String workingDirectory;
  final String prefix;
  final String arguments;
  final List<String> environmentKeys;
  final bool executableFound;
  final bool runnerFound;
  final bool workingDirectoryFound;
  final bool prefixFound;
  final bool ready;
  final String summary;
  final String next;
  final String command;
  final String defaultProfileId;
  final String selectedProfileId;
  final String addedAt;
  final String lastLaunchedAt;
  final int playtimeSeconds;
  final int launchCount;
  final List<LocalLibraryProfile> profiles;

  String get primaryArtwork => coverFound
      ? coverPath
      : logoFound
      ? logoPath
      : coverPath.isNotEmpty
      ? coverPath
      : logoPath;

  factory LocalLibraryDetail.fromJson(Map<String, dynamic> json) {
    final value = json['entry'] is Map<String, dynamic>
        ? json['entry'] as Map<String, dynamic>
        : json;
    return LocalLibraryDetail(
      id: _text(value['id']),
      name: _text(value['name']),
      sortName: _text(value['sortName']),
      year: value['year'] is num ? (value['year'] as num).toInt() : null,
      developer: _text(value['developer']),
      publisher: _text(value['publisher']),
      platform: _text(value['platform']),
      description: _text(value['description']),
      genres: _strings(value['genres']),
      categories: _strings(value['categories']),
      tags: _strings(value['tags']),
      favorite: _boolean(value['favorite']),
      hidden: _boolean(value['hidden']),
      notes: _text(value['notes']),
      logoPath: _text(value['logoPath']),
      logoFound: _boolean(value['logoFound']),
      coverPath: _text(value['coverPath']),
      coverFound: _boolean(value['coverFound']),
      runner: _text(value['runner']),
      runnerKind: _text(value['runnerKind']),
      runnerId: _text(value['runnerId']),
      wineArch: _text(value['wineArch']),
      dllOverrides: _strings(value['dllOverrides']),
      wrappers: _strings(value['wrappers']),
      executable: _text(value['executable']),
      workingDirectory: _text(value['workingDirectory']),
      prefix: _text(value['prefix']),
      arguments: _text(value['arguments']),
      environmentKeys: _strings(value['environmentKeys']),
      executableFound: _boolean(value['executableFound']),
      runnerFound: _boolean(value['runnerFound']),
      workingDirectoryFound: _boolean(value['workingDirectoryFound']),
      prefixFound: _boolean(value['prefixFound']),
      ready: _boolean(value['ready']),
      summary: _text(value['summary']),
      next: _text(value['next']),
      command: _text(value['command']),
      defaultProfileId: _text(value['defaultProfileId']),
      selectedProfileId: _text(value['selectedProfileId']),
      addedAt: _text(value['addedAt']),
      lastLaunchedAt: _text(value['lastLaunchedAt']),
      playtimeSeconds: _integer(value['playtimeSeconds']),
      launchCount: _integer(value['launchCount']),
      profiles: [
        for (final item in _list(value['profiles']))
          if (item is Map<String, dynamic>) LocalLibraryProfile.fromJson(item),
      ],
    );
  }
}

class LocalLibraryProfile {
  const LocalLibraryProfile({
    this.id = '',
    this.name = '',
    this.runnerId = '',
    this.runner = '',
    this.runnerKind = '',
    this.wineArch = '',
    this.dllOverrides = const [],
    this.wrappers = const [],
    this.executable = '',
    this.workingDirectory = '',
    this.prefix = '',
    this.arguments = '',
    this.environmentKeys = const [],
    this.executableFound = false,
    this.runnerFound = false,
    this.workingDirectoryFound = false,
    this.prefixFound = false,
    this.ready = false,
    this.isDefault = false,
    this.summary = '',
    this.command = '',
  });

  final String id;
  final String name;
  final String runnerId;
  final String runner;
  final String runnerKind;
  final String wineArch;
  final List<String> dllOverrides;
  final List<String> wrappers;
  final String executable;
  final String workingDirectory;
  final String prefix;
  final String arguments;
  final List<String> environmentKeys;
  final bool executableFound;
  final bool runnerFound;
  final bool workingDirectoryFound;
  final bool prefixFound;
  final bool ready;
  final bool isDefault;
  final String summary;
  final String command;

  factory LocalLibraryProfile.fromJson(Map<String, dynamic> json) {
    return LocalLibraryProfile(
      id: _text(json['id']),
      name: _text(json['name']),
      runnerId: _text(json['runnerId']),
      runner: _text(json['runner']),
      runnerKind: _text(json['runnerKind']),
      wineArch: _text(json['wineArch']),
      dllOverrides: _strings(json['dllOverrides']),
      wrappers: _strings(json['wrappers']),
      executable: _text(json['executable']),
      workingDirectory: _text(json['workingDirectory']),
      prefix: _text(json['prefix']),
      arguments: _text(json['arguments']),
      environmentKeys: _strings(json['environmentKeys']),
      executableFound: _boolean(json['executableFound']),
      runnerFound: _boolean(json['runnerFound']),
      workingDirectoryFound: _boolean(json['workingDirectoryFound']),
      prefixFound: _boolean(json['prefixFound']),
      ready: _boolean(json['ready']),
      isDefault: _boolean(json['isDefault']),
      summary: _text(json['summary']),
      command: _text(json['command']),
    );
  }
}

Map<String, dynamic> _map(Object? value) =>
    value is Map<String, dynamic> ? value : const <String, dynamic>{};

List<Object?> _list(Object? value) => value is List ? value : const [];

List<String> _strings(Object? value) {
  if (value is! List) return const [];
  return [
    for (final item in value)
      if (item is String && item.trim().isNotEmpty) item.trim(),
  ];
}

String _text(Object? value, [String fallback = '']) =>
    value is String ? value : value?.toString() ?? fallback;

int _integer(Object? value, [int fallback = 0]) => switch (value) {
  int number => number,
  num number => number.toInt(),
  String text => int.tryParse(text) ?? fallback,
  _ => fallback,
};

bool _boolean(Object? value, [bool fallback = false]) => switch (value) {
  bool flag => flag,
  String text => text.toLowerCase() == 'true',
  _ => fallback,
};
