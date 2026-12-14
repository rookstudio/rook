/// The dynamic payload of `recipe mods plan`: the resolved packages, their
/// files and the explicit headless answers a recipe still needs before it can
/// build a complete install plan.
class RecipeInstallPlan {
  const RecipeInstallPlan({
    this.pack = '',
    this.packages = const [],
    this.warnings = const [],
    this.needsChoice = false,
  });

  final String pack;
  final List<RecipeInstallPackage> packages;
  final List<String> warnings;
  final bool needsChoice;

  List<RecipeChoiceGroup> get choiceGroups => [
    for (final package in packages) ...package.choices,
  ];

  factory RecipeInstallPlan.fromJson(Map<String, dynamic> json) =>
      RecipeInstallPlan(
        pack: _string(json['pack']),
        packages: _list(
          json['packages'],
          (item) => RecipeInstallPackage.fromJson(_object(item)),
        ),
        warnings: _strings(json['warnings']),
        needsChoice: _bool(json['needsChoice']),
      );
}

class RecipeInstallPackage {
  const RecipeInstallPackage({
    this.key = '',
    this.version = '',
    this.ruleId = '',
    this.modType = '',
    this.installer = '',
    this.planHash = '',
    this.needsChoice = false,
    this.choices = const [],
    this.files = const [],
    this.warnings = const [],
  });

  final String key;
  final String version;
  final String ruleId;
  final String modType;
  final String installer;
  final String planHash;
  final bool needsChoice;
  final List<RecipeChoiceGroup> choices;
  final List<String> files;
  final List<String> warnings;

  factory RecipeInstallPackage.fromJson(Map<String, dynamic> json) =>
      RecipeInstallPackage(
        key: _string(json['key']),
        version: _string(json['version']),
        ruleId: _string(json['ruleId']),
        modType: _string(json['modType']),
        installer: _string(json['installer']),
        planHash: _string(json['planHash']),
        needsChoice: _bool(json['needsChoice']),
        choices: _list(
          json['choices'],
          (item) => RecipeChoiceGroup.fromJson(_object(item)),
        ),
        files: _strings(json['files']),
        warnings: _strings(json['warnings']),
      );
}

class RecipeChoiceGroup {
  const RecipeChoiceGroup({
    this.id = '',
    this.label = '',
    this.multiple = false,
    this.options = const [],
  });

  final String id;
  final String label;
  final bool multiple;
  final List<RecipeChoiceOption> options;

  String get displayLabel => label.trim().isEmpty ? id : label;

  factory RecipeChoiceGroup.fromJson(Map<String, dynamic> json) =>
      RecipeChoiceGroup(
        id: _string(json['id']),
        label: _string(json['label']),
        multiple: _bool(json['multiple']),
        options: _list(
          json['options'],
          (item) => RecipeChoiceOption.fromJson(_object(item)),
        ),
      );
}

class RecipeChoiceOption {
  const RecipeChoiceOption({this.id = '', this.label = ''});

  final String id;
  final String label;

  String get displayLabel => label.trim().isEmpty ? id : label;

  factory RecipeChoiceOption.fromJson(Map<String, dynamic> json) =>
      RecipeChoiceOption(
        id: _string(json['id']),
        label: _string(json['label']),
      );
}

Map<String, dynamic> _object(Object? value) =>
    value is Map<String, dynamic> ? value : const {};

List<T> _list<T>(Object? value, T Function(Object?) decode) =>
    value is List ? [for (final item in value) decode(item)] : <T>[];

List<String> _strings(Object? value) => value is List
    ? [
        for (final item in value)
          if (item is String) item else if (item != null) item.toString(),
      ]
    : const [];

String _string(Object? value) => value is String
    ? value
    : value == null
    ? ''
    : value.toString();

bool _bool(Object? value) => value is bool
    ? value
    : value is String && value.toLowerCase() == 'true';
