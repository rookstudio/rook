import 'package:flutter/widgets.dart';
import 'package:relauncher_desktop/src/app.dart';
import 'package:relauncher_desktop/src/version.dart';

void main(List<String> args) {
  if (args.contains('--version')) {
    // ignore: avoid_print
    print('ReLauncher $appVersion');
    return;
  }
  runApp(const ReLauncherApp());
}
