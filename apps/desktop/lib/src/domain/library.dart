/// Tolerant decoders for the local library's typed command payloads.
///
/// The desktop talks to the daemon through the generic command envelope, so
/// these models live beside the overview instead of being generated protocol
/// types. Missing optional fields never fail a page render.
library;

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
  const LocalLibraryGame({
    this.id = '',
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
  });

  final String id;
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

  factory LocalLibraryGame.fromJson(Map<String, dynamic> json) {
    return LocalLibraryGame(
      id: _text(json['id']),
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
    );
  }

  String get sortKey => sortName.trim().isEmpty ? name : sortName;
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
    return LocalLibraryDetail(
      id: _text(json['id']),
      name: _text(json['name']),
      sortName: _text(json['sortName']),
      year: json['year'] is num ? (json['year'] as num).toInt() : null,
      developer: _text(json['developer']),
      publisher: _text(json['publisher']),
      platform: _text(json['platform']),
      description: _text(json['description']),
      genres: _strings(json['genres']),
      categories: _strings(json['categories']),
      tags: _strings(json['tags']),
      favorite: _boolean(json['favorite']),
      hidden: _boolean(json['hidden']),
      notes: _text(json['notes']),
      logoPath: _text(json['logoPath']),
      logoFound: _boolean(json['logoFound']),
      coverPath: _text(json['coverPath']),
      coverFound: _boolean(json['coverFound']),
      runner: _text(json['runner']),
      runnerKind: _text(json['runnerKind']),
      runnerId: _text(json['runnerId']),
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
      summary: _text(json['summary']),
      next: _text(json['next']),
      command: _text(json['command']),
      defaultProfileId: _text(json['defaultProfileId']),
      selectedProfileId: _text(json['selectedProfileId']),
      addedAt: _text(json['addedAt']),
      lastLaunchedAt: _text(json['lastLaunchedAt']),
      playtimeSeconds: _integer(json['playtimeSeconds']),
      launchCount: _integer(json['launchCount']),
      profiles: [
        for (final item in _list(json['profiles']))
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
