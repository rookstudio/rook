import 'command_data.dart';

/// One module command the CLI declares. The catalog is neutral: a game module
/// contributes commands, and the shell builds a form from the declaration, so a
/// new game needs no Dart change.
class CatalogCommand {
  const CatalogCommand({
    required this.id,
    required this.path,
    required this.summary,
    required this.description,
    required this.examples,
    required this.params,
    this.execution = 'standard',
    this.preflight = '',
    this.payloadType = '',
  });

  final String id;
  final List<String> path;
  final String summary;
  final String description;
  final List<String> examples;
  final List<CatalogParam> params;

  /// Declared execution shape: `standard`, `read-only`, `long-running` or
  /// `external-handoff`. Missing or unknown values normalize to `standard`.
  final String execution;

  /// Declared command id that can show effects or a plan before consent, or empty.
  final String preflight;

  /// Name the module gave its typed payload, or empty when the command returns only flat
  /// fields. The shell may switch its own renderer on this name; the core never maps command
  /// ids to game-specific shapes.
  final String payloadType;

  String get label => path.join(' ');
  String get root => path.isEmpty ? '' : path.first;
  String get group => path.length > 1 ? path[1] : 'general';
  bool get isReadOnly => execution == 'read-only';
  bool get isLongRunning => execution == 'long-running';
  bool get isExternalHandoff => execution == 'external-handoff';

  /// Effects the form must make explicit before this command can be submitted.
  Set<String> get consentEffects => {
    for (final param in params) ...param.effects,
  };

  bool get hasConsentEffects => consentEffects.isNotEmpty;

  static String normalizeExecution(Object? value) {
    final raw = text(value).trim().toLowerCase();
    return switch (raw) {
      'read-only' || 'readonly' => 'read-only',
      'long-running' || 'longrunning' => 'long-running',
      'external-handoff' ||
      'externalhandoff' ||
      'external' => 'external-handoff',
      _ => 'standard',
    };
  }

  static CatalogCommand? fromJson(Map<String, dynamic> json) {
    final path = [
      for (final item in (json['path'] as List? ?? const []))
        if (item is String && item.isNotEmpty) item,
    ];
    if (path.isEmpty) return null;
    return CatalogCommand(
      id: text(json['id']),
      path: path,
      summary: text(json['summary']),
      description: text(json['description']),
      examples: [
        for (final example in (json['examples'] as List? ?? const []))
          if (example is String) example,
      ],
      params: [
        for (final param in objectList(json['params']))
          ?CatalogParam.fromJson(param),
      ],
      execution: normalizeExecution(json['execution']),
      preflight: text(json['preflight']),
      payloadType: text(json['payloadType']).trim(),
    );
  }
}

class CatalogParam {
  const CatalogParam({
    required this.name,
    required this.kind,
    required this.wireType,
    required this.required,
    required this.position,
    required this.longName,
    required this.shortName,
    required this.help,
    required this.enumValues,
    required this.effects,
    this.dependencies = const [],
    this.requires = const [],
    this.hasCompleter = false,
    this.control = 'Text',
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

  /// Effects the declaration says this parameter authorizes, such as `network`
  /// or `process`. They drive a warning, never enforcement.
  final List<String> effects;

  /// Completion siblings that must be typed before this value can be suggested.
  final List<String> dependencies;

  /// Other flags/options this parameter requires; the form disables submit until
  /// they are selected, matching the command's own refusal.
  final List<String> requires;

  /// Whether the declaration has a completion provider.
  final bool hasCompleter;

  /// Neutral form control: Text, Number, File or Directory.
  final String control;

  bool get isFile => control == 'File';
  bool get isDirectory => control == 'Directory';

  bool get isArgument => kind == 'Argument';
  bool get isOption => kind == 'Option';
  bool get isFlag => kind == 'Flag';
  String get flag {
    final raw = longName ?? name;
    return raw.startsWith('-') ? raw : '--$raw';
  }

  static CatalogParam? fromJson(Map<String, dynamic> json) {
    final name = text(json['name']);
    if (name.isEmpty) return null;
    return CatalogParam(
      name: name,
      kind: text(json['kind']),
      wireType: text(json['wireType']),
      required: boolean(json['required']),
      position: json['position'] is num
          ? (json['position'] as num).toInt()
          : null,
      longName: json['longName'] is String ? json['longName'] as String : null,
      shortName: json['shortName'] is String
          ? json['shortName'] as String
          : null,
      help: json['help'] is String ? json['help'] as String : null,
      enumValues: [
        for (final value in (json['enumValues'] as List? ?? const []))
          if (value is String) value,
      ],
      effects: [
        for (final value in text(json['effect']).split(','))
          if (value.trim().isNotEmpty) value.trim().toLowerCase(),
      ],
      dependencies: [
        for (final value in (json['dependencies'] as List? ?? const []))
          if (value is String) value,
      ],
      requires: [
        for (final value in (json['requires'] as List? ?? const []))
          if (value is String) value,
      ],
      hasCompleter: boolean(json['hasCompleter']),
      control: text(json['control'], 'Text'),
    );
  }
}

List<CatalogCommand> catalogFromPayload(Map<String, dynamic>? payload) {
  final commands = <CatalogCommand>[];
  for (final json in objectList(payload?['commands'])) {
    final command = CatalogCommand.fromJson(json);
    if (command != null) commands.add(command);
  }
  commands.sort((left, right) {
    final byPath = left.path.join(' ').compareTo(right.path.join(' '));
    return byPath != 0 ? byPath : left.id.compareTo(right.id);
  });
  return commands;
}

/// The command root a game module owns. Module ids are namespaced
/// (`eco:minecraft`); the command root is their local name.
String commandRootForGame(String gameId) {
  final separator = gameId.lastIndexOf(':');
  return separator >= 0 && separator + 1 < gameId.length
      ? gameId.substring(separator + 1)
      : gameId;
}

List<String> splitCommandLine(String raw) {
  final tokens = <String>[];
  final current = StringBuffer();
  var quote = '';
  for (final character in raw.split('')) {
    if (quote.isNotEmpty) {
      if (character == quote) {
        quote = '';
      } else {
        current.write(character);
      }
      continue;
    }
    if (character == '"' || character == "'") {
      quote = character;
    } else if (character.trim().isEmpty) {
      if (current.isNotEmpty) {
        tokens.add(current.toString());
        current.clear();
      }
    } else {
      current.write(character);
    }
  }
  if (current.isNotEmpty) tokens.add(current.toString());
  return tokens;
}

/// Builds the exact argv for one declared command from a form's text values and
/// flag toggles. Throws [FormatException] when a required field is missing.
List<String> buildCommandArgv(
  CatalogCommand command, {
  required Map<String, String> values,
  required Map<String, bool> flags,
}) {
  final arguments = [
    for (final param in command.params)
      if (param.isArgument) param,
  ]..sort((left, right) => (left.position ?? 0).compareTo(right.position ?? 0));
  final argv = <String>[...command.path];
  for (final param in arguments) {
    final value = values[param.name]?.trim() ?? '';
    if (value.isEmpty) {
      if (param.required) {
        throw FormatException('${param.name} is required.');
      }
      continue;
    }
    argv.add(value);
  }
  for (final param in command.params) {
    if (param.isArgument) continue;
    if (param.isFlag) {
      if (flags[param.name] == true) argv.add(param.flag);
      continue;
    }
    final value = values[param.name]?.trim() ?? '';
    if (value.isEmpty) {
      if (param.required) {
        throw FormatException('${param.flag} is required.');
      }
      continue;
    }
    argv.addAll([param.flag, value]);
  }
  return argv;
}
