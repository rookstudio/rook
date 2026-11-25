import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:prism_ui/prism_ui.dart';

/// The handful of strings prism_ui's own controls render. The launcher's copy
/// lives in its screens; this only keeps shared primitives localizable.
class LauncherUiLocalizations implements UiLocalizations {
  const LauncherUiLocalizations();

  @override
  String get back => 'Back';
  @override
  String get cancel => 'Cancel';
  @override
  String get clearSearch => 'Clear search';
  @override
  String get close => 'Close';
  @override
  String get copy => 'Copy';
  @override
  String get cut => 'Cut';
  @override
  String get dialog => 'Dialog';
  @override
  String get hidePassword => 'Hide password';
  @override
  String get more => 'More';
  @override
  String get noSearchResults => 'No matching results';
  @override
  String get paste => 'Paste';
  @override
  String get reset => 'Reset';
  @override
  String get search => 'Search';
  @override
  String get select => 'Select';
  @override
  String get selectAll => 'Select all';
  @override
  String get showLess => 'Collapse';
  @override
  String get showMore => 'Expand';
  @override
  String get showPassword => 'Show password';
  @override
  String get sort => 'Sort';
  @override
  String get submit => 'Submit';
}

class LauncherUiDelegate extends LocalizationsDelegate<UiLocalizations> {
  const LauncherUiDelegate();

  @override
  bool isSupported(Locale locale) => true;

  @override
  Future<UiLocalizations> load(Locale locale) =>
      SynchronousFuture(const LauncherUiLocalizations());

  @override
  bool shouldReload(LauncherUiDelegate old) => false;
}
