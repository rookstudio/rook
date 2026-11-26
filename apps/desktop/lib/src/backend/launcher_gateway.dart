import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pb.dart';

/// One event stream item plus the operation it belongs to. The generated protobuf
/// message is the wire truth; the UI only reads it.
typedef LauncherEvent = Event;

/// Raised by the fake backend now and by the real transport later. The message is
/// safe to show; [code] is stable enough for a surface to branch on.
class LauncherException implements Exception {
  const LauncherException(this.code, this.message);

  final String code;
  final String message;

  @override
  String toString() => '$code: $message';
}

/// The surface-facing seam. The Flutter shell is written against this, so the fake
/// backend can be replaced by a gRPC client without touching widgets.
const int launcherProtocolVersion = 2;

abstract interface class LauncherGateway {
  /// What the top bar and Settings call this transport.
  String get backendLabel;

  /// True only for the in-process fake. A real daemon must never be labelled
  /// as fake.
  bool get isFake;

  Future<HelloResponse> hello();

  Future<Overview> getOverview();

  /// Runs one product command through the real core and returns its machine
  /// result. The argv never contains the executable or global flags.
  Future<CommandResult> runCommand(List<String> argv);

  /// Runs one product command while streaming its standard error as log events.
  /// The terminal [CommandResult] arrives as an event before [Event.finished].
  Future<String> startCommand(List<String> argv);

  Future<Account> createOfflineAccount(String username);

  Future<Instance> createInstance({
    required String name,
    required String gameVersion,
    String loader = '',
    String loaderVersion = '',
    String accountId = '',
  });

  Future<LoaderVersionList> listLoaderVersions({
    required String loader,
    required String minecraft,
  });

  Future<Instance> selectInstance(String instanceId);

  Future<bool> deleteInstance(String instanceId, {required bool confirmed});

  Future<ModList> listMods(String instanceId);

  Future<ModSearchResult> searchMods({
    required String instanceId,
    required String query,
  });

  Future<String> addMod({
    required String instanceId,
    required String provider,
    required String projectId,
    String version = '',
  });

  Future<String> removeMod({
    required String instanceId,
    required String provider,
    required String projectId,
  });

  Future<String> setModEnabled({
    required String instanceId,
    required String provider,
    required String projectId,
    required bool enabled,
  });

  Future<String> updateMods(String instanceId);

  Future<InstallPlan> planInstall(String instanceId);

  Future<String> startInstall({
    required InstallPlan plan,
    required Set<String> allowSources,
    required bool allowAllSources,
  });

  Future<String> startLaunch({
    required String instanceId,
    required bool allowLaunch,
  });

  Future<bool> cancelOperation(String operationId);

  Future<bool> respondPrompt({
    required String promptId,
    required bool confirmed,
    String value = '',
    int selectedIndex = -1,
  });

  Stream<LauncherEvent> watchEvents();

  Future<void> dispose();
}
