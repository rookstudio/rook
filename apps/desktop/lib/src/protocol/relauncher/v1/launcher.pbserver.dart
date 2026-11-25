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

import 'package:protobuf/protobuf.dart' as $pb;

import 'launcher.pb.dart' as $0;
import 'launcher.pbjson.dart';

export 'launcher.pb.dart';

abstract class LauncherServiceBase extends $pb.GeneratedService {
  $async.Future<$0.HelloResponse> hello(
      $pb.ServerContext ctx, $0.HelloRequest request);
  $async.Future<$0.Overview> getOverview(
      $pb.ServerContext ctx, $0.GetOverviewRequest request);
  $async.Future<$0.Instance> getInstance(
      $pb.ServerContext ctx, $0.GetInstanceRequest request);
  $async.Future<$0.InstallPlan> planInstall(
      $pb.ServerContext ctx, $0.PlanInstallRequest request);
  $async.Future<$0.StartOperationResponse> startInstall(
      $pb.ServerContext ctx, $0.StartInstallRequest request);
  $async.Future<$0.StartOperationResponse> startLaunch(
      $pb.ServerContext ctx, $0.StartLaunchRequest request);
  $async.Future<$0.CancelOperationResponse> cancelOperation(
      $pb.ServerContext ctx, $0.CancelOperationRequest request);
  $async.Future<$0.Event> watchEvents(
      $pb.ServerContext ctx, $0.WatchEventsRequest request);
  $async.Future<$0.RespondPromptResponse> respondPrompt(
      $pb.ServerContext ctx, $0.RespondPromptRequest request);

  $pb.GeneratedMessage createRequest($core.String methodName) {
    switch (methodName) {
      case 'Hello':
        return $0.HelloRequest();
      case 'GetOverview':
        return $0.GetOverviewRequest();
      case 'GetInstance':
        return $0.GetInstanceRequest();
      case 'PlanInstall':
        return $0.PlanInstallRequest();
      case 'StartInstall':
        return $0.StartInstallRequest();
      case 'StartLaunch':
        return $0.StartLaunchRequest();
      case 'CancelOperation':
        return $0.CancelOperationRequest();
      case 'WatchEvents':
        return $0.WatchEventsRequest();
      case 'RespondPrompt':
        return $0.RespondPromptRequest();
      default:
        throw $core.ArgumentError('Unknown method: $methodName');
    }
  }

  $async.Future<$pb.GeneratedMessage> handleCall($pb.ServerContext ctx,
      $core.String methodName, $pb.GeneratedMessage request) {
    switch (methodName) {
      case 'Hello':
        return hello(ctx, request as $0.HelloRequest);
      case 'GetOverview':
        return getOverview(ctx, request as $0.GetOverviewRequest);
      case 'GetInstance':
        return getInstance(ctx, request as $0.GetInstanceRequest);
      case 'PlanInstall':
        return planInstall(ctx, request as $0.PlanInstallRequest);
      case 'StartInstall':
        return startInstall(ctx, request as $0.StartInstallRequest);
      case 'StartLaunch':
        return startLaunch(ctx, request as $0.StartLaunchRequest);
      case 'CancelOperation':
        return cancelOperation(ctx, request as $0.CancelOperationRequest);
      case 'WatchEvents':
        return watchEvents(ctx, request as $0.WatchEventsRequest);
      case 'RespondPrompt':
        return respondPrompt(ctx, request as $0.RespondPromptRequest);
      default:
        throw $core.ArgumentError('Unknown method: $methodName');
    }
  }

  $core.Map<$core.String, $core.dynamic> get $json => LauncherServiceBase$json;
  $core.Map<$core.String, $core.Map<$core.String, $core.dynamic>>
      get $messageJson => LauncherServiceBase$messageJson;
}
