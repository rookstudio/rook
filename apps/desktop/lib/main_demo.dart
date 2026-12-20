import 'package:flutter/widgets.dart';
import 'package:rook_desktop/src/app.dart';
import 'package:rook_desktop/src/demo_launcher_gateway.dart';

/// Legacy Flutter reference build: the retired shell driven by its rich test
/// fixture instead of a daemon. The old gRPC edge was removed separately, so
/// this entrypoint exists only to inspect the historical visual language.
void main() {
  runApp(RookApp(gateway: DemoLauncherGateway()));
}
