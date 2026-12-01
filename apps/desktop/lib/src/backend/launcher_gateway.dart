import 'package:relauncher_desktop/src/domain/overview.dart';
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
const int launcherProtocolVersion = 1;

abstract interface class LauncherGateway {
  /// What the top bar and Settings call this transport.
  String get backendLabel;

  /// True only for the in-process fake. A real daemon must never be labelled
  /// as fake.
  bool get isFake;

  Future<HelloResponse> hello();

  /// Read-only home-screen snapshot: accounts and every module's readiness and
  /// instances. The daemon has no typed overview RPC; this runs `rl overview`
  /// through [runCommand] and decodes its payload.
  Future<Overview> getOverview();

  /// Runs one product command through the real core and returns its machine
  /// result. The argv never contains the executable or global flags.
  Future<CommandResult> runCommand(List<String> argv);

  /// Runs one product command while streaming its standard error and progress.
  /// The terminal [CommandResult] arrives as an event before [Event.finished].
  Future<String> startCommand(List<String> argv);

  Future<bool> cancelOperation(String operationId);

  /// Answers a prompt event emitted by a streamed command. A stale prompt id or
  /// a finished operation returns false; it is never silently accepted.
  Future<bool> answerPrompt({
    required String operationId,
    required String promptId,
    bool? confirmed,
    String? text,
    int? selectedIndex,
  });

  /// Retained daemon operations, newest first. This is transport truth, not a
  /// product command: it lists work the daemon still remembers after a GUI
  /// restart.
  Future<List<OperationSummary>> listOperations();

  /// Streams one operation's events. An empty [operationId] is the legacy
  /// unfiltered stream; a non-empty id replays that operation from
  /// [afterSequence] (inclusive of the first newer sequence) and then follows
  /// live events.
  Stream<LauncherEvent> watchEvents({
    String operationId = '',
    int afterSequence = 0,
  });

  Future<void> dispose();
}
