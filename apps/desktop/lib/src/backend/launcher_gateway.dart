import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

/// One event stream item. The generated protobuf message is the wire truth; the
/// UI only reads it.
typedef LauncherEvent = Event;

/// Raised by the backend. The message is safe to show; [code] is stable enough
/// for a surface to branch on.
class LauncherException implements Exception {
  const LauncherException(this.code, this.message);

  final String code;
  final String message;

  @override
  String toString() => '$code: $message';
}

/// The surface-facing seam. Every game action goes through the declared product
/// command surface; the shell never has a typed RPC for one game.
const int launcherProtocolVersion = 3;

abstract interface class LauncherGateway {
  /// What the top bar and Settings call this transport.
  String get backendLabel;

  /// True only for the in-process fake. A real daemon must never be labelled
  /// as fake.
  bool get isFake;

  Future<HelloResponse> hello();

  /// Read-only home-screen snapshot: accounts and every module's readiness and
  /// instances.
  Future<Overview> getOverview();

  /// Runs one product command through the real core and returns its machine
  /// result. The argv never contains the executable or global flags.
  Future<CommandResult> runCommand(List<String> argv);

  /// Runs one product command while streaming its standard error and progress.
  /// The terminal [CommandResult] arrives as an event before [Event.finished].
  Future<String> startCommand(List<String> argv);

  Future<bool> cancelOperation(String operationId);

  Stream<LauncherEvent> watchEvents();

  Future<void> dispose();
}
