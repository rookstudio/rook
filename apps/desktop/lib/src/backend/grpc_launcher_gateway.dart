import 'dart:async';

import 'package:grpc/grpc.dart';
import 'package:relauncher_desktop/src/backend/launcher_gateway.dart';
import 'package:relauncher_desktop/src/protocol/relauncher/v1/launcher.pbgrpc.dart'
    as proto;

/// The real transport for the v1 contract. It speaks loopback gRPC to
/// `relaunchd`; widgets still only see [LauncherGateway].
class GrpcLauncherGateway implements LauncherGateway {
  GrpcLauncherGateway({
    String host = '127.0.0.1',
    int port = 47654,
    ClientChannel? channel,
  }) : _channel =
           channel ??
           ClientChannel(
             host,
             port: port,
             options: const ChannelOptions(
               credentials: ChannelCredentials.insecure(),
               idleTimeout: Duration(minutes: 5),
             ),
           ) {
    _client = proto.LauncherServiceClient(_channel);
  }

  final ClientChannel _channel;
  late final proto.LauncherServiceClient _client;

  static const _unaryTimeout = Duration(seconds: 60);
  static const _commandTimeout = Duration(minutes: 5);

  @override
  String get backendLabel => 'GRPC DAEMON';

  @override
  bool get isFake => false;

  @override
  Future<proto.HelloResponse> hello() {
    return _call(
      () => _client.hello(
        proto.HelloRequest(
          protocolVersion: launcherProtocolVersion,
          appVersion: 'relauncher-desktop/0.1.0',
        ),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<proto.Overview> getOverview() {
    return _call(
      () => _client.getOverview(
        proto.GetOverviewRequest(),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<proto.CommandResult> runCommand(List<String> argv) {
    return _call(
      () => _client.runCommand(
        proto.RunCommandRequest(argv: argv),
        options: CallOptions(timeout: _commandTimeout),
      ),
    );
  }

  @override
  Future<String> startCommand(List<String> argv) async {
    final response = await _call(
      () => _client.startCommand(
        proto.StartCommandRequest(argv: argv),
        options: _unaryOptions,
      ),
    );
    return response.operationId;
  }

  @override
  Future<proto.Account> createOfflineAccount(String username) {
    return _call(
      () => _client.createOfflineAccount(
        proto.CreateOfflineAccountRequest(username: username),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<proto.Instance> createInstance({
    required String name,
    required String gameVersion,
    String loader = '',
    String loaderVersion = '',
    String accountId = '',
  }) {
    return _call(
      () => _client.createInstance(
        proto.CreateInstanceRequest(
          name: name,
          gameVersion: gameVersion,
          loader: loader,
          loaderVersion: loaderVersion,
          accountId: accountId,
        ),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<proto.LoaderVersionList> listLoaderVersions({
    required String loader,
    required String minecraft,
  }) {
    return _call(
      () => _client.listLoaderVersions(
        proto.ListLoaderVersionsRequest(loader: loader, minecraft: minecraft),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<proto.Instance> selectInstance(String instanceId) {
    return _call(
      () => _client.selectInstance(
        proto.SelectInstanceRequest(instanceId: instanceId),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<bool> deleteInstance(
    String instanceId, {
    required bool confirmed,
  }) async {
    final response = await _call(
      () => _client.deleteInstance(
        proto.DeleteInstanceRequest(
          instanceId: instanceId,
          confirmed: confirmed,
        ),
        options: _unaryOptions,
      ),
    );
    return response.deleted;
  }

  @override
  Future<proto.ModList> listMods(String instanceId) {
    return _call(
      () => _client.listMods(
        proto.ListModsRequest(instanceId: instanceId),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<proto.ModSearchResult> searchMods({
    required String instanceId,
    required String query,
  }) {
    return _call(
      () => _client.searchMods(
        proto.SearchModsRequest(instanceId: instanceId, query: query),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<String> addMod({
    required String instanceId,
    required String provider,
    required String projectId,
    String version = '',
  }) async {
    final response = await _call(
      () => _client.addMod(
        proto.AddModRequest(
          instanceId: instanceId,
          provider: provider,
          projectId: projectId,
          version: version,
        ),
        options: _unaryOptions,
      ),
    );
    return response.operationId;
  }

  @override
  Future<String> removeMod({
    required String instanceId,
    required String provider,
    required String projectId,
  }) async {
    final response = await _call(
      () => _client.removeMod(
        proto.RemoveModRequest(
          instanceId: instanceId,
          provider: provider,
          projectId: projectId,
        ),
        options: _unaryOptions,
      ),
    );
    return response.operationId;
  }

  @override
  Future<String> setModEnabled({
    required String instanceId,
    required String provider,
    required String projectId,
    required bool enabled,
  }) async {
    final response = await _call(
      () => _client.setModEnabled(
        proto.SetModEnabledRequest(
          instanceId: instanceId,
          provider: provider,
          projectId: projectId,
          enabled: enabled,
        ),
        options: _unaryOptions,
      ),
    );
    return response.operationId;
  }

  @override
  Future<String> updateMods(String instanceId) async {
    final response = await _call(
      () => _client.updateMods(
        proto.UpdateModsRequest(instanceId: instanceId),
        options: _unaryOptions,
      ),
    );
    return response.operationId;
  }

  @override
  Future<proto.InstallPlan> planInstall(String instanceId) {
    return _call(
      () => _client.planInstall(
        proto.PlanInstallRequest(instanceId: instanceId),
        options: _unaryOptions,
      ),
    );
  }

  @override
  Future<String> startInstall({
    required proto.InstallPlan plan,
    required Set<String> allowSources,
    required bool allowAllSources,
  }) async {
    final response = await _call(
      () => _client.startInstall(
        proto.StartInstallRequest(
          planId: plan.planId,
          instanceId: plan.instanceId,
          allowSources: allowSources.toList()..sort(),
          allowAllSources: allowAllSources,
        ),
        options: _unaryOptions,
      ),
    );
    return response.operationId;
  }

  @override
  Future<String> startLaunch({
    required String instanceId,
    required bool allowLaunch,
  }) async {
    final response = await _call(
      () => _client.startLaunch(
        proto.StartLaunchRequest(
          instanceId: instanceId,
          allowLaunch: allowLaunch,
        ),
        options: _unaryOptions,
      ),
    );
    return response.operationId;
  }

  @override
  Future<bool> cancelOperation(String operationId) async {
    final response = await _call(
      () => _client.cancelOperation(
        proto.CancelOperationRequest(operationId: operationId),
        options: _unaryOptions,
      ),
    );
    return response.accepted;
  }

  @override
  Future<bool> respondPrompt({
    required String promptId,
    required bool confirmed,
    String value = '',
    int selectedIndex = -1,
  }) async {
    final response = await _call(
      () => _client.respondPrompt(
        proto.RespondPromptRequest(
          promptId: promptId,
          confirmed: confirmed,
          value: value,
          selectedIndex: selectedIndex,
        ),
        options: _unaryOptions,
      ),
    );
    return response.accepted;
  }

  @override
  Stream<proto.Event> watchEvents() async* {
    try {
      await for (final event in _client.watchEvents(
        proto.WatchEventsRequest(),
      )) {
        yield event;
      }
    } catch (error) {
      throw _translate(error);
    }
  }

  @override
  Future<void> dispose() => _channel.terminate();

  CallOptions get _unaryOptions => CallOptions(timeout: _unaryTimeout);

  Future<T> _call<T>(Future<T> Function() call) async {
    try {
      return await call();
    } catch (error) {
      throw _translate(error);
    }
  }

  static LauncherException _translate(Object error) {
    if (error is GrpcError) {
      final message = error.message?.trim();
      return LauncherException(
        'GRPC_${error.code}',
        message == null || message.isEmpty
            ? 'The local daemon rejected the request (${error.code}).'
            : message,
      );
    }
    if (error is TimeoutException) {
      return const LauncherException(
        'GRPC_TIMEOUT',
        'The local daemon did not answer in time.',
      );
    }
    return LauncherException('GRPC_TRANSPORT', error.toString());
  }
}
