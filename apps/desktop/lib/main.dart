import 'package:flutter/widgets.dart';
import 'package:rook_desktop/src/app.dart';
import 'package:rook_desktop/src/version.dart';

void main(List<String> args) {
  if (args.contains('--version')) {
    // ignore: avoid_print
    print('Rook $appVersion');
    return;
  }
  runApp(const RookApp());
}
