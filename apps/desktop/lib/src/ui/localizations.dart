import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/prism_ui.dart';

/// The handful of strings prism_ui's own controls render. The launcher's copy
/// lives in its screens; this only keeps shared primitives localizable.
class LauncherUiLocalizations implements UiLocalizations {
  const LauncherUiLocalizations([this._strings = const {}]);

  final Map<String, String> _strings;

  String _read(String key, String fallback) => _strings[key] ?? fallback;

  @override
  String get back => _read('back', 'Back');
  @override
  String get cancel => _read('cancel', 'Cancel');
  @override
  String get clearSearch => _read('clearSearch', 'Clear search');
  @override
  String get close => _read('close', 'Close');
  @override
  String get copy => _read('copy', 'Copy');
  @override
  String get cut => _read('cut', 'Cut');
  @override
  String get dialog => _read('dialog', 'Dialog');
  @override
  String get hidePassword => _read('hidePassword', 'Hide password');
  @override
  String get more => _read('more', 'More');
  @override
  String get noSearchResults => _read('noSearchResults', 'No matching results');
  @override
  String get paste => _read('paste', 'Paste');
  @override
  String get reset => _read('reset', 'Reset');
  @override
  String get search => _read('search', 'Search');
  @override
  String get select => _read('select', 'Select');
  @override
  String get selectAll => _read('selectAll', 'Select all');
  @override
  String get showLess => _read('showLess', 'Collapse');
  @override
  String get showMore => _read('showMore', 'Expand');
  @override
  String get showPassword => _read('showPassword', 'Show password');
  @override
  String get sort => _read('sort', 'Sort');
  @override
  String get submit => _read('submit', 'Submit');
}

class LauncherUiDelegate extends LocalizationsDelegate<UiLocalizations> {
  const LauncherUiDelegate([this.strings = const {}]);

  final Map<String, String> strings;

  @override
  bool isSupported(Locale locale) => true;

  @override
  Future<UiLocalizations> load(Locale locale) =>
      SynchronousFuture(LauncherUiLocalizations(strings));

  @override
  bool shouldReload(LauncherUiDelegate old) => old.strings != strings;
}
