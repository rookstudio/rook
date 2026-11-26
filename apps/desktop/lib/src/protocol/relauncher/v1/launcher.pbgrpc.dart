// This is a generated file - do not edit.
//
// Generated from relauncher/v1/launcher.proto.

// @dart = 3.3

// ignore_for_file: annotate_overrides, camel_case_types, comment_references
// ignore_for_file: constant_identifier_names
// ignore_for_file: curly_braces_in_flow_control_structures
// ignore_for_file: deprecated_member_use_from_same_package, library_prefixes
// ignore_for_file: non_constant_identifier_names, prefer_relative_imports

import 'dart:async' as $async;
import 'dart:core' as $core;

import 'package:grpc/service_api.dart' as $grpc;
import 'package:protobuf/protobuf.dart' as $pb;

import 'launcher.pb.dart' as $0;

export 'launcher.pb.dart';

/// The wire contract between any launcher surface and relaunchd.
///
/// Rules:
///  - field numbers are permanent; reserve them instead of reusing one;
///  - every operation is addressed by operation_id beyond its initial response;
///  - every event carries a monotonic sequence per operation so a reconnecting
///    client can replay or discard without guessing;
///  - a plan is approved by plan_id, never by re-creating it and hoping the
///    world did not move;
///  - secrets never appear in these messages.
@$pb.GrpcServiceName('relauncher.v1.LauncherService')
class LauncherServiceClient extends $grpc.Client {
  /// The hostname for this service.
  static const $core.String defaultHost = '';

  /// OAuth scopes needed for the client.
  static const $core.List<$core.String> oauthScopes = [
    '',
  ];

  LauncherServiceClient(super.channel, {super.options, super.interceptors});

  /// Handshake before any other call. A surface refuses to drive a daemon whose
  /// protocol or data schema it does not understand.
  $grpc.ResponseFuture<$0.HelloResponse> hello(
    $0.HelloRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$hello, request, options: options);
  }

  /// Read-only home-screen snapshot. This is the first state call a surface makes.
  $grpc.ResponseFuture<$0.Overview> getOverview(
    $0.GetOverviewRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$getOverview, request, options: options);
  }

  /// Run one product command through the real rl core and return its machine result.
  /// The argv never contains the executable or global flags; the daemon supplies
  /// --json and --no-color. A command-level failure is a CommandResult with
  /// succeeded=false, not a transport error.
  $grpc.ResponseFuture<$0.CommandResult> runCommand(
    $0.RunCommandRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$runCommand, request, options: options);
  }

  /// Run one product command whose output matters while it works (for example a
  /// device-code sign-in or a long foreground setup). Standard error is streamed as
  /// LogLine events and the terminal CommandResult arrives as the last event.
  $grpc.ResponseFuture<$0.StartOperationResponse> startCommand(
    $0.StartCommandRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$startCommand, request, options: options);
  }

  /// Read one instance, including the durable facts a detail pane edits.
  $grpc.ResponseFuture<$0.Instance> getInstance(
    $0.GetInstanceRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$getInstance, request, options: options);
  }

  /// First-run: create and select a local offline account. No credential leaves
  /// the machine; an online provider remains a separate, explicit flow.
  $grpc.ResponseFuture<$0.Account> createOfflineAccount(
    $0.CreateOfflineAccountRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$createOfflineAccount, request, options: options);
  }

  /// First-run: create a Minecraft instance and make it the selected one. This
  /// only records desired state; PlanInstall and StartInstall remain separate
  /// consent gates.
  $grpc.ResponseFuture<$0.Instance> createInstance(
    $0.CreateInstanceRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$createInstance, request, options: options);
  }

  /// Read the loader builds compatible with one Minecraft version. A surface
  /// uses the recommended entry when it creates a modded instance.
  $grpc.ResponseFuture<$0.LoaderVersionList> listLoaderVersions(
    $0.ListLoaderVersionsRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$listLoaderVersions, request, options: options);
  }

  /// Select the default instance for the next launch.
  $grpc.ResponseFuture<$0.Instance> selectInstance(
    $0.SelectInstanceRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$selectInstance, request, options: options);
  }

  /// Delete one instance and its files. The caller must pass confirmed=true
  /// after showing the irreversible action.
  $grpc.ResponseFuture<$0.DeleteInstanceResponse> deleteInstance(
    $0.DeleteInstanceRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$deleteInstance, request, options: options);
  }

  /// Read the requested mod roots of one instance and the versions materialized
  /// for them.
  $grpc.ResponseFuture<$0.ModList> listMods(
    $0.ListModsRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$listMods, request, options: options);
  }

  /// Search mod providers compatible with one instance. Results are discovery
  /// metadata only; AddMod resolves and proves the exact artifact again.
  $grpc.ResponseFuture<$0.ModSearchResult> searchMods(
    $0.SearchModsRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$searchMods, request, options: options);
  }

  /// Apply a mod desired-state change through the core operation daemon.
  $grpc.ResponseFuture<$0.StartOperationResponse> addMod(
    $0.AddModRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$addMod, request, options: options);
  }

  $grpc.ResponseFuture<$0.StartOperationResponse> removeMod(
    $0.RemoveModRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$removeMod, request, options: options);
  }

  $grpc.ResponseFuture<$0.StartOperationResponse> setModEnabled(
    $0.SetModEnabledRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$setModEnabled, request, options: options);
  }

  $grpc.ResponseFuture<$0.StartOperationResponse> updateMods(
    $0.UpdateModsRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$updateMods, request, options: options);
  }

  /// Resolve the exact download/consent plan before any effect starts.
  $grpc.ResponseFuture<$0.InstallPlan> planInstall(
    $0.PlanInstallRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$planInstall, request, options: options);
  }

  /// Start an install against a plan the person approved. The server rejects a
  /// stale plan rather than applying a different one.
  $grpc.ResponseFuture<$0.StartOperationResponse> startInstall(
    $0.StartInstallRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$startInstall, request, options: options);
  }

  /// Start the selected/installed instance. Launch is irreversible and needs
  /// explicit approval.
  $grpc.ResponseFuture<$0.StartOperationResponse> startLaunch(
    $0.StartLaunchRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$startLaunch, request, options: options);
  }

  /// Ask for cancellation. The operation reaches its own terminal state after
  /// cleanup; this response only acknowledges the request.
  $grpc.ResponseFuture<$0.CancelOperationResponse> cancelOperation(
    $0.CancelOperationRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$cancelOperation, request, options: options);
  }

  /// Replay history from after_sequence and stream the live remainder.
  $grpc.ResponseStream<$0.Event> watchEvents(
    $0.WatchEventsRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createStreamingCall(
        _$watchEvents, $async.Stream.fromIterable([request]),
        options: options);
  }

  /// Answer a prompt emitted by the server. Prompt responses are idempotent.
  $grpc.ResponseFuture<$0.RespondPromptResponse> respondPrompt(
    $0.RespondPromptRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$respondPrompt, request, options: options);
  }

  // method descriptors

  static final _$hello = $grpc.ClientMethod<$0.HelloRequest, $0.HelloResponse>(
      '/relauncher.v1.LauncherService/Hello',
      ($0.HelloRequest value) => value.writeToBuffer(),
      $0.HelloResponse.fromBuffer);
  static final _$getOverview =
      $grpc.ClientMethod<$0.GetOverviewRequest, $0.Overview>(
          '/relauncher.v1.LauncherService/GetOverview',
          ($0.GetOverviewRequest value) => value.writeToBuffer(),
          $0.Overview.fromBuffer);
  static final _$runCommand =
      $grpc.ClientMethod<$0.RunCommandRequest, $0.CommandResult>(
          '/relauncher.v1.LauncherService/RunCommand',
          ($0.RunCommandRequest value) => value.writeToBuffer(),
          $0.CommandResult.fromBuffer);
  static final _$startCommand =
      $grpc.ClientMethod<$0.StartCommandRequest, $0.StartOperationResponse>(
          '/relauncher.v1.LauncherService/StartCommand',
          ($0.StartCommandRequest value) => value.writeToBuffer(),
          $0.StartOperationResponse.fromBuffer);
  static final _$getInstance =
      $grpc.ClientMethod<$0.GetInstanceRequest, $0.Instance>(
          '/relauncher.v1.LauncherService/GetInstance',
          ($0.GetInstanceRequest value) => value.writeToBuffer(),
          $0.Instance.fromBuffer);
  static final _$createOfflineAccount =
      $grpc.ClientMethod<$0.CreateOfflineAccountRequest, $0.Account>(
          '/relauncher.v1.LauncherService/CreateOfflineAccount',
          ($0.CreateOfflineAccountRequest value) => value.writeToBuffer(),
          $0.Account.fromBuffer);
  static final _$createInstance =
      $grpc.ClientMethod<$0.CreateInstanceRequest, $0.Instance>(
          '/relauncher.v1.LauncherService/CreateInstance',
          ($0.CreateInstanceRequest value) => value.writeToBuffer(),
          $0.Instance.fromBuffer);
  static final _$listLoaderVersions =
      $grpc.ClientMethod<$0.ListLoaderVersionsRequest, $0.LoaderVersionList>(
          '/relauncher.v1.LauncherService/ListLoaderVersions',
          ($0.ListLoaderVersionsRequest value) => value.writeToBuffer(),
          $0.LoaderVersionList.fromBuffer);
  static final _$selectInstance =
      $grpc.ClientMethod<$0.SelectInstanceRequest, $0.Instance>(
          '/relauncher.v1.LauncherService/SelectInstance',
          ($0.SelectInstanceRequest value) => value.writeToBuffer(),
          $0.Instance.fromBuffer);
  static final _$deleteInstance =
      $grpc.ClientMethod<$0.DeleteInstanceRequest, $0.DeleteInstanceResponse>(
          '/relauncher.v1.LauncherService/DeleteInstance',
          ($0.DeleteInstanceRequest value) => value.writeToBuffer(),
          $0.DeleteInstanceResponse.fromBuffer);
  static final _$listMods = $grpc.ClientMethod<$0.ListModsRequest, $0.ModList>(
      '/relauncher.v1.LauncherService/ListMods',
      ($0.ListModsRequest value) => value.writeToBuffer(),
      $0.ModList.fromBuffer);
  static final _$searchMods =
      $grpc.ClientMethod<$0.SearchModsRequest, $0.ModSearchResult>(
          '/relauncher.v1.LauncherService/SearchMods',
          ($0.SearchModsRequest value) => value.writeToBuffer(),
          $0.ModSearchResult.fromBuffer);
  static final _$addMod =
      $grpc.ClientMethod<$0.AddModRequest, $0.StartOperationResponse>(
          '/relauncher.v1.LauncherService/AddMod',
          ($0.AddModRequest value) => value.writeToBuffer(),
          $0.StartOperationResponse.fromBuffer);
  static final _$removeMod =
      $grpc.ClientMethod<$0.RemoveModRequest, $0.StartOperationResponse>(
          '/relauncher.v1.LauncherService/RemoveMod',
          ($0.RemoveModRequest value) => value.writeToBuffer(),
          $0.StartOperationResponse.fromBuffer);
  static final _$setModEnabled =
      $grpc.ClientMethod<$0.SetModEnabledRequest, $0.StartOperationResponse>(
          '/relauncher.v1.LauncherService/SetModEnabled',
          ($0.SetModEnabledRequest value) => value.writeToBuffer(),
          $0.StartOperationResponse.fromBuffer);
  static final _$updateMods =
      $grpc.ClientMethod<$0.UpdateModsRequest, $0.StartOperationResponse>(
          '/relauncher.v1.LauncherService/UpdateMods',
          ($0.UpdateModsRequest value) => value.writeToBuffer(),
          $0.StartOperationResponse.fromBuffer);
  static final _$planInstall =
      $grpc.ClientMethod<$0.PlanInstallRequest, $0.InstallPlan>(
          '/relauncher.v1.LauncherService/PlanInstall',
          ($0.PlanInstallRequest value) => value.writeToBuffer(),
          $0.InstallPlan.fromBuffer);
  static final _$startInstall =
      $grpc.ClientMethod<$0.StartInstallRequest, $0.StartOperationResponse>(
          '/relauncher.v1.LauncherService/StartInstall',
          ($0.StartInstallRequest value) => value.writeToBuffer(),
          $0.StartOperationResponse.fromBuffer);
  static final _$startLaunch =
      $grpc.ClientMethod<$0.StartLaunchRequest, $0.StartOperationResponse>(
          '/relauncher.v1.LauncherService/StartLaunch',
          ($0.StartLaunchRequest value) => value.writeToBuffer(),
          $0.StartOperationResponse.fromBuffer);
  static final _$cancelOperation =
      $grpc.ClientMethod<$0.CancelOperationRequest, $0.CancelOperationResponse>(
          '/relauncher.v1.LauncherService/CancelOperation',
          ($0.CancelOperationRequest value) => value.writeToBuffer(),
          $0.CancelOperationResponse.fromBuffer);
  static final _$watchEvents =
      $grpc.ClientMethod<$0.WatchEventsRequest, $0.Event>(
          '/relauncher.v1.LauncherService/WatchEvents',
          ($0.WatchEventsRequest value) => value.writeToBuffer(),
          $0.Event.fromBuffer);
  static final _$respondPrompt =
      $grpc.ClientMethod<$0.RespondPromptRequest, $0.RespondPromptResponse>(
          '/relauncher.v1.LauncherService/RespondPrompt',
          ($0.RespondPromptRequest value) => value.writeToBuffer(),
          $0.RespondPromptResponse.fromBuffer);
}

@$pb.GrpcServiceName('relauncher.v1.LauncherService')
abstract class LauncherServiceBase extends $grpc.Service {
  $core.String get $name => 'relauncher.v1.LauncherService';

  LauncherServiceBase() {
    $addMethod($grpc.ServiceMethod<$0.HelloRequest, $0.HelloResponse>(
        'Hello',
        hello_Pre,
        false,
        false,
        ($core.List<$core.int> value) => $0.HelloRequest.fromBuffer(value),
        ($0.HelloResponse value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.GetOverviewRequest, $0.Overview>(
        'GetOverview',
        getOverview_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.GetOverviewRequest.fromBuffer(value),
        ($0.Overview value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.RunCommandRequest, $0.CommandResult>(
        'RunCommand',
        runCommand_Pre,
        false,
        false,
        ($core.List<$core.int> value) => $0.RunCommandRequest.fromBuffer(value),
        ($0.CommandResult value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.StartCommandRequest, $0.StartOperationResponse>(
            'StartCommand',
            startCommand_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.StartCommandRequest.fromBuffer(value),
            ($0.StartOperationResponse value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.GetInstanceRequest, $0.Instance>(
        'GetInstance',
        getInstance_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.GetInstanceRequest.fromBuffer(value),
        ($0.Instance value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.CreateOfflineAccountRequest, $0.Account>(
        'CreateOfflineAccount',
        createOfflineAccount_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.CreateOfflineAccountRequest.fromBuffer(value),
        ($0.Account value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.CreateInstanceRequest, $0.Instance>(
        'CreateInstance',
        createInstance_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.CreateInstanceRequest.fromBuffer(value),
        ($0.Instance value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.ListLoaderVersionsRequest, $0.LoaderVersionList>(
            'ListLoaderVersions',
            listLoaderVersions_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.ListLoaderVersionsRequest.fromBuffer(value),
            ($0.LoaderVersionList value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.SelectInstanceRequest, $0.Instance>(
        'SelectInstance',
        selectInstance_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.SelectInstanceRequest.fromBuffer(value),
        ($0.Instance value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.DeleteInstanceRequest,
            $0.DeleteInstanceResponse>(
        'DeleteInstance',
        deleteInstance_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.DeleteInstanceRequest.fromBuffer(value),
        ($0.DeleteInstanceResponse value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.ListModsRequest, $0.ModList>(
        'ListMods',
        listMods_Pre,
        false,
        false,
        ($core.List<$core.int> value) => $0.ListModsRequest.fromBuffer(value),
        ($0.ModList value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.SearchModsRequest, $0.ModSearchResult>(
        'SearchMods',
        searchMods_Pre,
        false,
        false,
        ($core.List<$core.int> value) => $0.SearchModsRequest.fromBuffer(value),
        ($0.ModSearchResult value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.AddModRequest, $0.StartOperationResponse>(
        'AddMod',
        addMod_Pre,
        false,
        false,
        ($core.List<$core.int> value) => $0.AddModRequest.fromBuffer(value),
        ($0.StartOperationResponse value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.RemoveModRequest, $0.StartOperationResponse>(
            'RemoveMod',
            removeMod_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.RemoveModRequest.fromBuffer(value),
            ($0.StartOperationResponse value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.SetModEnabledRequest, $0.StartOperationResponse>(
            'SetModEnabled',
            setModEnabled_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.SetModEnabledRequest.fromBuffer(value),
            ($0.StartOperationResponse value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.UpdateModsRequest, $0.StartOperationResponse>(
            'UpdateMods',
            updateMods_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.UpdateModsRequest.fromBuffer(value),
            ($0.StartOperationResponse value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.PlanInstallRequest, $0.InstallPlan>(
        'PlanInstall',
        planInstall_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.PlanInstallRequest.fromBuffer(value),
        ($0.InstallPlan value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.StartInstallRequest, $0.StartOperationResponse>(
            'StartInstall',
            startInstall_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.StartInstallRequest.fromBuffer(value),
            ($0.StartOperationResponse value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.StartLaunchRequest, $0.StartOperationResponse>(
            'StartLaunch',
            startLaunch_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.StartLaunchRequest.fromBuffer(value),
            ($0.StartOperationResponse value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.CancelOperationRequest,
            $0.CancelOperationResponse>(
        'CancelOperation',
        cancelOperation_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.CancelOperationRequest.fromBuffer(value),
        ($0.CancelOperationResponse value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.WatchEventsRequest, $0.Event>(
        'WatchEvents',
        watchEvents_Pre,
        false,
        true,
        ($core.List<$core.int> value) =>
            $0.WatchEventsRequest.fromBuffer(value),
        ($0.Event value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.RespondPromptRequest, $0.RespondPromptResponse>(
            'RespondPrompt',
            respondPrompt_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.RespondPromptRequest.fromBuffer(value),
            ($0.RespondPromptResponse value) => value.writeToBuffer()));
  }

  $async.Future<$0.HelloResponse> hello_Pre(
      $grpc.ServiceCall $call, $async.Future<$0.HelloRequest> $request) async {
    return hello($call, await $request);
  }

  $async.Future<$0.HelloResponse> hello(
      $grpc.ServiceCall call, $0.HelloRequest request);

  $async.Future<$0.Overview> getOverview_Pre($grpc.ServiceCall $call,
      $async.Future<$0.GetOverviewRequest> $request) async {
    return getOverview($call, await $request);
  }

  $async.Future<$0.Overview> getOverview(
      $grpc.ServiceCall call, $0.GetOverviewRequest request);

  $async.Future<$0.CommandResult> runCommand_Pre($grpc.ServiceCall $call,
      $async.Future<$0.RunCommandRequest> $request) async {
    return runCommand($call, await $request);
  }

  $async.Future<$0.CommandResult> runCommand(
      $grpc.ServiceCall call, $0.RunCommandRequest request);

  $async.Future<$0.StartOperationResponse> startCommand_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.StartCommandRequest> $request) async {
    return startCommand($call, await $request);
  }

  $async.Future<$0.StartOperationResponse> startCommand(
      $grpc.ServiceCall call, $0.StartCommandRequest request);

  $async.Future<$0.Instance> getInstance_Pre($grpc.ServiceCall $call,
      $async.Future<$0.GetInstanceRequest> $request) async {
    return getInstance($call, await $request);
  }

  $async.Future<$0.Instance> getInstance(
      $grpc.ServiceCall call, $0.GetInstanceRequest request);

  $async.Future<$0.Account> createOfflineAccount_Pre($grpc.ServiceCall $call,
      $async.Future<$0.CreateOfflineAccountRequest> $request) async {
    return createOfflineAccount($call, await $request);
  }

  $async.Future<$0.Account> createOfflineAccount(
      $grpc.ServiceCall call, $0.CreateOfflineAccountRequest request);

  $async.Future<$0.Instance> createInstance_Pre($grpc.ServiceCall $call,
      $async.Future<$0.CreateInstanceRequest> $request) async {
    return createInstance($call, await $request);
  }

  $async.Future<$0.Instance> createInstance(
      $grpc.ServiceCall call, $0.CreateInstanceRequest request);

  $async.Future<$0.LoaderVersionList> listLoaderVersions_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.ListLoaderVersionsRequest> $request) async {
    return listLoaderVersions($call, await $request);
  }

  $async.Future<$0.LoaderVersionList> listLoaderVersions(
      $grpc.ServiceCall call, $0.ListLoaderVersionsRequest request);

  $async.Future<$0.Instance> selectInstance_Pre($grpc.ServiceCall $call,
      $async.Future<$0.SelectInstanceRequest> $request) async {
    return selectInstance($call, await $request);
  }

  $async.Future<$0.Instance> selectInstance(
      $grpc.ServiceCall call, $0.SelectInstanceRequest request);

  $async.Future<$0.DeleteInstanceResponse> deleteInstance_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.DeleteInstanceRequest> $request) async {
    return deleteInstance($call, await $request);
  }

  $async.Future<$0.DeleteInstanceResponse> deleteInstance(
      $grpc.ServiceCall call, $0.DeleteInstanceRequest request);

  $async.Future<$0.ModList> listMods_Pre($grpc.ServiceCall $call,
      $async.Future<$0.ListModsRequest> $request) async {
    return listMods($call, await $request);
  }

  $async.Future<$0.ModList> listMods(
      $grpc.ServiceCall call, $0.ListModsRequest request);

  $async.Future<$0.ModSearchResult> searchMods_Pre($grpc.ServiceCall $call,
      $async.Future<$0.SearchModsRequest> $request) async {
    return searchMods($call, await $request);
  }

  $async.Future<$0.ModSearchResult> searchMods(
      $grpc.ServiceCall call, $0.SearchModsRequest request);

  $async.Future<$0.StartOperationResponse> addMod_Pre(
      $grpc.ServiceCall $call, $async.Future<$0.AddModRequest> $request) async {
    return addMod($call, await $request);
  }

  $async.Future<$0.StartOperationResponse> addMod(
      $grpc.ServiceCall call, $0.AddModRequest request);

  $async.Future<$0.StartOperationResponse> removeMod_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.RemoveModRequest> $request) async {
    return removeMod($call, await $request);
  }

  $async.Future<$0.StartOperationResponse> removeMod(
      $grpc.ServiceCall call, $0.RemoveModRequest request);

  $async.Future<$0.StartOperationResponse> setModEnabled_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.SetModEnabledRequest> $request) async {
    return setModEnabled($call, await $request);
  }

  $async.Future<$0.StartOperationResponse> setModEnabled(
      $grpc.ServiceCall call, $0.SetModEnabledRequest request);

  $async.Future<$0.StartOperationResponse> updateMods_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.UpdateModsRequest> $request) async {
    return updateMods($call, await $request);
  }

  $async.Future<$0.StartOperationResponse> updateMods(
      $grpc.ServiceCall call, $0.UpdateModsRequest request);

  $async.Future<$0.InstallPlan> planInstall_Pre($grpc.ServiceCall $call,
      $async.Future<$0.PlanInstallRequest> $request) async {
    return planInstall($call, await $request);
  }

  $async.Future<$0.InstallPlan> planInstall(
      $grpc.ServiceCall call, $0.PlanInstallRequest request);

  $async.Future<$0.StartOperationResponse> startInstall_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.StartInstallRequest> $request) async {
    return startInstall($call, await $request);
  }

  $async.Future<$0.StartOperationResponse> startInstall(
      $grpc.ServiceCall call, $0.StartInstallRequest request);

  $async.Future<$0.StartOperationResponse> startLaunch_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.StartLaunchRequest> $request) async {
    return startLaunch($call, await $request);
  }

  $async.Future<$0.StartOperationResponse> startLaunch(
      $grpc.ServiceCall call, $0.StartLaunchRequest request);

  $async.Future<$0.CancelOperationResponse> cancelOperation_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.CancelOperationRequest> $request) async {
    return cancelOperation($call, await $request);
  }

  $async.Future<$0.CancelOperationResponse> cancelOperation(
      $grpc.ServiceCall call, $0.CancelOperationRequest request);

  $async.Stream<$0.Event> watchEvents_Pre($grpc.ServiceCall $call,
      $async.Future<$0.WatchEventsRequest> $request) async* {
    yield* watchEvents($call, await $request);
  }

  $async.Stream<$0.Event> watchEvents(
      $grpc.ServiceCall call, $0.WatchEventsRequest request);

  $async.Future<$0.RespondPromptResponse> respondPrompt_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.RespondPromptRequest> $request) async {
    return respondPrompt($call, await $request);
  }

  $async.Future<$0.RespondPromptResponse> respondPrompt(
      $grpc.ServiceCall call, $0.RespondPromptRequest request);
}
