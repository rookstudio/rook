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

/// The wire contract between any launcher surface and relaunchd (protocol v4).
///
/// Rules:
///  - field numbers are permanent; reserve them instead of reusing one;
///  - every operation is addressed by operation_id beyond its initial response;
///  - every event carries a monotonic sequence per operation so a reconnecting
///    client can replay or discard without guessing;
///  - a command result is the core's own JSON; the adapter never reinterprets it;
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

  /// List retained operations, running first, so a surface that reconnects can
  /// discover and attach to work it did not start in this process.
  $grpc.ResponseFuture<$0.OperationList> listOperations(
    $0.ListOperationsRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$listOperations, request, options: options);
  }

  /// Ask for cancellation. The operation reaches its own terminal state after
  /// cleanup; this response only acknowledges the request.
  $grpc.ResponseFuture<$0.CancelOperationResponse> cancelOperation(
    $0.CancelOperationRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$cancelOperation, request, options: options);
  }

  /// Deliver an answer to a prompt event emitted by a running command.
  $grpc.ResponseFuture<$0.AnswerPromptResponse> answerPrompt(
    $0.AnswerPromptRequest request, {
    $grpc.CallOptions? options,
  }) {
    return $createUnaryCall(_$answerPrompt, request, options: options);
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
  static final _$listOperations =
      $grpc.ClientMethod<$0.ListOperationsRequest, $0.OperationList>(
          '/relauncher.v1.LauncherService/ListOperations',
          ($0.ListOperationsRequest value) => value.writeToBuffer(),
          $0.OperationList.fromBuffer);
  static final _$cancelOperation =
      $grpc.ClientMethod<$0.CancelOperationRequest, $0.CancelOperationResponse>(
          '/relauncher.v1.LauncherService/CancelOperation',
          ($0.CancelOperationRequest value) => value.writeToBuffer(),
          $0.CancelOperationResponse.fromBuffer);
  static final _$answerPrompt =
      $grpc.ClientMethod<$0.AnswerPromptRequest, $0.AnswerPromptResponse>(
          '/relauncher.v1.LauncherService/AnswerPrompt',
          ($0.AnswerPromptRequest value) => value.writeToBuffer(),
          $0.AnswerPromptResponse.fromBuffer);
  static final _$watchEvents =
      $grpc.ClientMethod<$0.WatchEventsRequest, $0.Event>(
          '/relauncher.v1.LauncherService/WatchEvents',
          ($0.WatchEventsRequest value) => value.writeToBuffer(),
          $0.Event.fromBuffer);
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
    $addMethod($grpc.ServiceMethod<$0.ListOperationsRequest, $0.OperationList>(
        'ListOperations',
        listOperations_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.ListOperationsRequest.fromBuffer(value),
        ($0.OperationList value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.CancelOperationRequest,
            $0.CancelOperationResponse>(
        'CancelOperation',
        cancelOperation_Pre,
        false,
        false,
        ($core.List<$core.int> value) =>
            $0.CancelOperationRequest.fromBuffer(value),
        ($0.CancelOperationResponse value) => value.writeToBuffer()));
    $addMethod(
        $grpc.ServiceMethod<$0.AnswerPromptRequest, $0.AnswerPromptResponse>(
            'AnswerPrompt',
            answerPrompt_Pre,
            false,
            false,
            ($core.List<$core.int> value) =>
                $0.AnswerPromptRequest.fromBuffer(value),
            ($0.AnswerPromptResponse value) => value.writeToBuffer()));
    $addMethod($grpc.ServiceMethod<$0.WatchEventsRequest, $0.Event>(
        'WatchEvents',
        watchEvents_Pre,
        false,
        true,
        ($core.List<$core.int> value) =>
            $0.WatchEventsRequest.fromBuffer(value),
        ($0.Event value) => value.writeToBuffer()));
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

  $async.Future<$0.OperationList> listOperations_Pre($grpc.ServiceCall $call,
      $async.Future<$0.ListOperationsRequest> $request) async {
    return listOperations($call, await $request);
  }

  $async.Future<$0.OperationList> listOperations(
      $grpc.ServiceCall call, $0.ListOperationsRequest request);

  $async.Future<$0.CancelOperationResponse> cancelOperation_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.CancelOperationRequest> $request) async {
    return cancelOperation($call, await $request);
  }

  $async.Future<$0.CancelOperationResponse> cancelOperation(
      $grpc.ServiceCall call, $0.CancelOperationRequest request);

  $async.Future<$0.AnswerPromptResponse> answerPrompt_Pre(
      $grpc.ServiceCall $call,
      $async.Future<$0.AnswerPromptRequest> $request) async {
    return answerPrompt($call, await $request);
  }

  $async.Future<$0.AnswerPromptResponse> answerPrompt(
      $grpc.ServiceCall call, $0.AnswerPromptRequest request);

  $async.Stream<$0.Event> watchEvents_Pre($grpc.ServiceCall $call,
      $async.Future<$0.WatchEventsRequest> $request) async* {
    yield* watchEvents($call, await $request);
  }

  $async.Stream<$0.Event> watchEvents(
      $grpc.ServiceCall call, $0.WatchEventsRequest request);
}
