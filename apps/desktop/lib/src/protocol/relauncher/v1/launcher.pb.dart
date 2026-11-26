// This is a generated file - do not edit.
//
// Generated from relauncher/v1/launcher.proto.

// @dart = 3.3

// ignore_for_file: annotate_overrides, camel_case_types, comment_references
// ignore_for_file: constant_identifier_names
// ignore_for_file: curly_braces_in_flow_control_structures
// ignore_for_file: deprecated_member_use_from_same_package, library_prefixes
// ignore_for_file: non_constant_identifier_names, prefer_relative_imports

import 'dart:core' as $core;

import 'package:fixnum/fixnum.dart' as $fixnum;
import 'package:protobuf/protobuf.dart' as $pb;

export 'package:protobuf/protobuf.dart' show GeneratedMessageGenericExtensions;

class HelloRequest extends $pb.GeneratedMessage {
  factory HelloRequest({
    $core.int? protocolVersion,
    $core.String? appVersion,
  }) {
    final result = HelloRequest._();
    if (protocolVersion != null) result.protocolVersion = protocolVersion;
    if (appVersion != null) result.appVersion = appVersion;
    return result;
  }

  HelloRequest._();

  factory HelloRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      HelloRequest()..mergeFromBuffer(data, registry);
  factory HelloRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      HelloRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'HelloRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: HelloRequest.$_createMessage)
    ..aI(1, _omitFieldNames ? '' : 'protocolVersion')
    ..aOS(2, _omitFieldNames ? '' : 'appVersion')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  HelloRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  HelloRequest copyWith(void Function(HelloRequest) updates) =>
      super.copyWith((message) => updates(message as HelloRequest))
          as HelloRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use HelloRequest() / HelloRequest.new instead')
  static HelloRequest create() => HelloRequest._();
  static $pb.GeneratedMessage $_createMessage() => HelloRequest._();
  @$core.override
  HelloRequest createEmptyInstance() => HelloRequest._();
  @$core.pragma('dart2js:noInline')
  static HelloRequest getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<HelloRequest>(
          HelloRequest.$_createMessage);
  static HelloRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.int get protocolVersion => $_getIZ(0);
  @$pb.TagNumber(1)
  set protocolVersion($core.int value) => $_setSignedInt32(0, value);
  @$pb.TagNumber(1)
  $core.bool hasProtocolVersion() => $_has(0);
  @$pb.TagNumber(1)
  void clearProtocolVersion() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get appVersion => $_getSZ(1);
  @$pb.TagNumber(2)
  set appVersion($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasAppVersion() => $_has(1);
  @$pb.TagNumber(2)
  void clearAppVersion() => $_clearField(2);
}

class HelloResponse extends $pb.GeneratedMessage {
  factory HelloResponse({
    $core.int? protocolVersion,
    $core.String? daemonVersion,
    $core.int? schemaVersion,
  }) {
    final result = HelloResponse._();
    if (protocolVersion != null) result.protocolVersion = protocolVersion;
    if (daemonVersion != null) result.daemonVersion = daemonVersion;
    if (schemaVersion != null) result.schemaVersion = schemaVersion;
    return result;
  }

  HelloResponse._();

  factory HelloResponse.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      HelloResponse()..mergeFromBuffer(data, registry);
  factory HelloResponse.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      HelloResponse()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'HelloResponse',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: HelloResponse.$_createMessage)
    ..aI(1, _omitFieldNames ? '' : 'protocolVersion')
    ..aOS(2, _omitFieldNames ? '' : 'daemonVersion')
    ..aI(3, _omitFieldNames ? '' : 'schemaVersion')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  HelloResponse clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  HelloResponse copyWith(void Function(HelloResponse) updates) =>
      super.copyWith((message) => updates(message as HelloResponse))
          as HelloResponse;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use HelloResponse() / HelloResponse.new instead')
  static HelloResponse create() => HelloResponse._();
  static $pb.GeneratedMessage $_createMessage() => HelloResponse._();
  @$core.override
  HelloResponse createEmptyInstance() => HelloResponse._();
  @$core.pragma('dart2js:noInline')
  static HelloResponse getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<HelloResponse>(
          HelloResponse.$_createMessage);
  static HelloResponse? _defaultInstance;

  @$pb.TagNumber(1)
  $core.int get protocolVersion => $_getIZ(0);
  @$pb.TagNumber(1)
  set protocolVersion($core.int value) => $_setSignedInt32(0, value);
  @$pb.TagNumber(1)
  $core.bool hasProtocolVersion() => $_has(0);
  @$pb.TagNumber(1)
  void clearProtocolVersion() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get daemonVersion => $_getSZ(1);
  @$pb.TagNumber(2)
  set daemonVersion($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasDaemonVersion() => $_has(1);
  @$pb.TagNumber(2)
  void clearDaemonVersion() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.int get schemaVersion => $_getIZ(2);
  @$pb.TagNumber(3)
  set schemaVersion($core.int value) => $_setSignedInt32(2, value);
  @$pb.TagNumber(3)
  $core.bool hasSchemaVersion() => $_has(2);
  @$pb.TagNumber(3)
  void clearSchemaVersion() => $_clearField(3);
}

class GetOverviewRequest extends $pb.GeneratedMessage {
  factory GetOverviewRequest() => GetOverviewRequest._();

  GetOverviewRequest._();

  factory GetOverviewRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      GetOverviewRequest()..mergeFromBuffer(data, registry);
  factory GetOverviewRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      GetOverviewRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'GetOverviewRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: GetOverviewRequest.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  GetOverviewRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  GetOverviewRequest copyWith(void Function(GetOverviewRequest) updates) =>
      super.copyWith((message) => updates(message as GetOverviewRequest))
          as GetOverviewRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use GetOverviewRequest() / GetOverviewRequest.new instead')
  static GetOverviewRequest create() => GetOverviewRequest._();
  static $pb.GeneratedMessage $_createMessage() => GetOverviewRequest._();
  @$core.override
  GetOverviewRequest createEmptyInstance() => GetOverviewRequest._();
  @$core.pragma('dart2js:noInline')
  static GetOverviewRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<GetOverviewRequest>(
          GetOverviewRequest.$_createMessage);
  static GetOverviewRequest? _defaultInstance;
}

class RunCommandRequest extends $pb.GeneratedMessage {
  factory RunCommandRequest({
    $core.Iterable<$core.String>? argv,
  }) {
    final result = RunCommandRequest._();
    if (argv != null) result.argv.addAll(argv);
    return result;
  }

  RunCommandRequest._();

  factory RunCommandRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      RunCommandRequest()..mergeFromBuffer(data, registry);
  factory RunCommandRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      RunCommandRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'RunCommandRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: RunCommandRequest.$_createMessage)
    ..pPS(1, _omitFieldNames ? '' : 'argv')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  RunCommandRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  RunCommandRequest copyWith(void Function(RunCommandRequest) updates) =>
      super.copyWith((message) => updates(message as RunCommandRequest))
          as RunCommandRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use RunCommandRequest() / RunCommandRequest.new instead')
  static RunCommandRequest create() => RunCommandRequest._();
  static $pb.GeneratedMessage $_createMessage() => RunCommandRequest._();
  @$core.override
  RunCommandRequest createEmptyInstance() => RunCommandRequest._();
  @$core.pragma('dart2js:noInline')
  static RunCommandRequest getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<RunCommandRequest>(
          RunCommandRequest.$_createMessage);
  static RunCommandRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $pb.PbList<$core.String> get argv => $_getList(0);
}

class StartCommandRequest extends $pb.GeneratedMessage {
  factory StartCommandRequest({
    $core.Iterable<$core.String>? argv,
  }) {
    final result = StartCommandRequest._();
    if (argv != null) result.argv.addAll(argv);
    return result;
  }

  StartCommandRequest._();

  factory StartCommandRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      StartCommandRequest()..mergeFromBuffer(data, registry);
  factory StartCommandRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      StartCommandRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'StartCommandRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: StartCommandRequest.$_createMessage)
    ..pPS(1, _omitFieldNames ? '' : 'argv')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  StartCommandRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  StartCommandRequest copyWith(void Function(StartCommandRequest) updates) =>
      super.copyWith((message) => updates(message as StartCommandRequest))
          as StartCommandRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core
      .Deprecated('Use StartCommandRequest() / StartCommandRequest.new instead')
  static StartCommandRequest create() => StartCommandRequest._();
  static $pb.GeneratedMessage $_createMessage() => StartCommandRequest._();
  @$core.override
  StartCommandRequest createEmptyInstance() => StartCommandRequest._();
  @$core.pragma('dart2js:noInline')
  static StartCommandRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<StartCommandRequest>(
          StartCommandRequest.$_createMessage);
  static StartCommandRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $pb.PbList<$core.String> get argv => $_getList(0);
}

class CommandField extends $pb.GeneratedMessage {
  factory CommandField({
    $core.String? label,
    $core.String? value,
  }) {
    final result = CommandField._();
    if (label != null) result.label = label;
    if (value != null) result.value = value;
    return result;
  }

  CommandField._();

  factory CommandField.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CommandField()..mergeFromBuffer(data, registry);
  factory CommandField.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CommandField()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'CommandField',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: CommandField.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'label')
    ..aOS(2, _omitFieldNames ? '' : 'value')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CommandField clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CommandField copyWith(void Function(CommandField) updates) =>
      super.copyWith((message) => updates(message as CommandField))
          as CommandField;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use CommandField() / CommandField.new instead')
  static CommandField create() => CommandField._();
  static $pb.GeneratedMessage $_createMessage() => CommandField._();
  @$core.override
  CommandField createEmptyInstance() => CommandField._();
  @$core.pragma('dart2js:noInline')
  static CommandField getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<CommandField>(
          CommandField.$_createMessage);
  static CommandField? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get label => $_getSZ(0);
  @$pb.TagNumber(1)
  set label($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasLabel() => $_has(0);
  @$pb.TagNumber(1)
  void clearLabel() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get value => $_getSZ(1);
  @$pb.TagNumber(2)
  set value($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasValue() => $_has(1);
  @$pb.TagNumber(2)
  void clearValue() => $_clearField(2);
}

/// The machine result of one rl invocation. payload_json and data_json are the
/// exact JSON the core emitted: payload carries a typed contract when one exists,
/// data always carries the whole command result (including custom shapes such as
/// doctor). They stay JSON so adding a product payload does not change the wire
/// protocol.
class CommandResult extends $pb.GeneratedMessage {
  factory CommandResult({
    $core.bool? succeeded,
    $core.Iterable<CommandField>? fields,
    $core.String? payloadJson,
    $core.String? dataJson,
    $core.String? error,
    $core.int? exitCode,
  }) {
    final result = CommandResult._();
    if (succeeded != null) result.succeeded = succeeded;
    if (fields != null) result.fields.addAll(fields);
    if (payloadJson != null) result.payloadJson = payloadJson;
    if (dataJson != null) result.dataJson = dataJson;
    if (error != null) result.error = error;
    if (exitCode != null) result.exitCode = exitCode;
    return result;
  }

  CommandResult._();

  factory CommandResult.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CommandResult()..mergeFromBuffer(data, registry);
  factory CommandResult.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CommandResult()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'CommandResult',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: CommandResult.$_createMessage)
    ..aOB(1, _omitFieldNames ? '' : 'succeeded')
    ..pPM<CommandField>(2, _omitFieldNames ? '' : 'fields',
        subBuilder: CommandField.$_createMessage)
    ..aOS(3, _omitFieldNames ? '' : 'payloadJson')
    ..aOS(4, _omitFieldNames ? '' : 'dataJson')
    ..aOS(5, _omitFieldNames ? '' : 'error')
    ..aI(6, _omitFieldNames ? '' : 'exitCode')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CommandResult clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CommandResult copyWith(void Function(CommandResult) updates) =>
      super.copyWith((message) => updates(message as CommandResult))
          as CommandResult;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use CommandResult() / CommandResult.new instead')
  static CommandResult create() => CommandResult._();
  static $pb.GeneratedMessage $_createMessage() => CommandResult._();
  @$core.override
  CommandResult createEmptyInstance() => CommandResult._();
  @$core.pragma('dart2js:noInline')
  static CommandResult getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<CommandResult>(
          CommandResult.$_createMessage);
  static CommandResult? _defaultInstance;

  @$pb.TagNumber(1)
  $core.bool get succeeded => $_getBF(0);
  @$pb.TagNumber(1)
  set succeeded($core.bool value) => $_setBool(0, value);
  @$pb.TagNumber(1)
  $core.bool hasSucceeded() => $_has(0);
  @$pb.TagNumber(1)
  void clearSucceeded() => $_clearField(1);

  @$pb.TagNumber(2)
  $pb.PbList<CommandField> get fields => $_getList(1);

  @$pb.TagNumber(3)
  $core.String get payloadJson => $_getSZ(2);
  @$pb.TagNumber(3)
  set payloadJson($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasPayloadJson() => $_has(2);
  @$pb.TagNumber(3)
  void clearPayloadJson() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get dataJson => $_getSZ(3);
  @$pb.TagNumber(4)
  set dataJson($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasDataJson() => $_has(3);
  @$pb.TagNumber(4)
  void clearDataJson() => $_clearField(4);

  @$pb.TagNumber(5)
  $core.String get error => $_getSZ(4);
  @$pb.TagNumber(5)
  set error($core.String value) => $_setString(4, value);
  @$pb.TagNumber(5)
  $core.bool hasError() => $_has(4);
  @$pb.TagNumber(5)
  void clearError() => $_clearField(5);

  @$pb.TagNumber(6)
  $core.int get exitCode => $_getIZ(5);
  @$pb.TagNumber(6)
  set exitCode($core.int value) => $_setSignedInt32(5, value);
  @$pb.TagNumber(6)
  $core.bool hasExitCode() => $_has(5);
  @$pb.TagNumber(6)
  void clearExitCode() => $_clearField(6);
}

class GetInstanceRequest extends $pb.GeneratedMessage {
  factory GetInstanceRequest({
    $core.String? instanceId,
  }) {
    final result = GetInstanceRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    return result;
  }

  GetInstanceRequest._();

  factory GetInstanceRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      GetInstanceRequest()..mergeFromBuffer(data, registry);
  factory GetInstanceRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      GetInstanceRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'GetInstanceRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: GetInstanceRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  GetInstanceRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  GetInstanceRequest copyWith(void Function(GetInstanceRequest) updates) =>
      super.copyWith((message) => updates(message as GetInstanceRequest))
          as GetInstanceRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use GetInstanceRequest() / GetInstanceRequest.new instead')
  static GetInstanceRequest create() => GetInstanceRequest._();
  static $pb.GeneratedMessage $_createMessage() => GetInstanceRequest._();
  @$core.override
  GetInstanceRequest createEmptyInstance() => GetInstanceRequest._();
  @$core.pragma('dart2js:noInline')
  static GetInstanceRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<GetInstanceRequest>(
          GetInstanceRequest.$_createMessage);
  static GetInstanceRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);
}

class CreateOfflineAccountRequest extends $pb.GeneratedMessage {
  factory CreateOfflineAccountRequest({
    $core.String? username,
  }) {
    final result = CreateOfflineAccountRequest._();
    if (username != null) result.username = username;
    return result;
  }

  CreateOfflineAccountRequest._();

  factory CreateOfflineAccountRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CreateOfflineAccountRequest()..mergeFromBuffer(data, registry);
  factory CreateOfflineAccountRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CreateOfflineAccountRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'CreateOfflineAccountRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: CreateOfflineAccountRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'username')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CreateOfflineAccountRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CreateOfflineAccountRequest copyWith(
          void Function(CreateOfflineAccountRequest) updates) =>
      super.copyWith(
              (message) => updates(message as CreateOfflineAccountRequest))
          as CreateOfflineAccountRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use CreateOfflineAccountRequest() / CreateOfflineAccountRequest.new instead')
  static CreateOfflineAccountRequest create() =>
      CreateOfflineAccountRequest._();
  static $pb.GeneratedMessage $_createMessage() =>
      CreateOfflineAccountRequest._();
  @$core.override
  CreateOfflineAccountRequest createEmptyInstance() =>
      CreateOfflineAccountRequest._();
  @$core.pragma('dart2js:noInline')
  static CreateOfflineAccountRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<CreateOfflineAccountRequest>(
          CreateOfflineAccountRequest.$_createMessage);
  static CreateOfflineAccountRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get username => $_getSZ(0);
  @$pb.TagNumber(1)
  set username($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasUsername() => $_has(0);
  @$pb.TagNumber(1)
  void clearUsername() => $_clearField(1);
}

class CreateInstanceRequest extends $pb.GeneratedMessage {
  factory CreateInstanceRequest({
    $core.String? name,
    $core.String? gameVersion,
    $core.String? loader,
    $core.String? loaderVersion,
    $core.String? accountId,
  }) {
    final result = CreateInstanceRequest._();
    if (name != null) result.name = name;
    if (gameVersion != null) result.gameVersion = gameVersion;
    if (loader != null) result.loader = loader;
    if (loaderVersion != null) result.loaderVersion = loaderVersion;
    if (accountId != null) result.accountId = accountId;
    return result;
  }

  CreateInstanceRequest._();

  factory CreateInstanceRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CreateInstanceRequest()..mergeFromBuffer(data, registry);
  factory CreateInstanceRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CreateInstanceRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'CreateInstanceRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: CreateInstanceRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'name')
    ..aOS(2, _omitFieldNames ? '' : 'gameVersion')
    ..aOS(3, _omitFieldNames ? '' : 'loader')
    ..aOS(4, _omitFieldNames ? '' : 'loaderVersion')
    ..aOS(5, _omitFieldNames ? '' : 'accountId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CreateInstanceRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CreateInstanceRequest copyWith(
          void Function(CreateInstanceRequest) updates) =>
      super.copyWith((message) => updates(message as CreateInstanceRequest))
          as CreateInstanceRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use CreateInstanceRequest() / CreateInstanceRequest.new instead')
  static CreateInstanceRequest create() => CreateInstanceRequest._();
  static $pb.GeneratedMessage $_createMessage() => CreateInstanceRequest._();
  @$core.override
  CreateInstanceRequest createEmptyInstance() => CreateInstanceRequest._();
  @$core.pragma('dart2js:noInline')
  static CreateInstanceRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<CreateInstanceRequest>(
          CreateInstanceRequest.$_createMessage);
  static CreateInstanceRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get name => $_getSZ(0);
  @$pb.TagNumber(1)
  set name($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasName() => $_has(0);
  @$pb.TagNumber(1)
  void clearName() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get gameVersion => $_getSZ(1);
  @$pb.TagNumber(2)
  set gameVersion($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasGameVersion() => $_has(1);
  @$pb.TagNumber(2)
  void clearGameVersion() => $_clearField(2);

  /// Empty means vanilla. When a loader is named, loader_version must be set.
  @$pb.TagNumber(3)
  $core.String get loader => $_getSZ(2);
  @$pb.TagNumber(3)
  set loader($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasLoader() => $_has(2);
  @$pb.TagNumber(3)
  void clearLoader() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get loaderVersion => $_getSZ(3);
  @$pb.TagNumber(4)
  set loaderVersion($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasLoaderVersion() => $_has(3);
  @$pb.TagNumber(4)
  void clearLoaderVersion() => $_clearField(4);

  /// Optional account id to bind to the instance; empty uses the selected one.
  @$pb.TagNumber(5)
  $core.String get accountId => $_getSZ(4);
  @$pb.TagNumber(5)
  set accountId($core.String value) => $_setString(4, value);
  @$pb.TagNumber(5)
  $core.bool hasAccountId() => $_has(4);
  @$pb.TagNumber(5)
  void clearAccountId() => $_clearField(5);
}

class ListLoaderVersionsRequest extends $pb.GeneratedMessage {
  factory ListLoaderVersionsRequest({
    $core.String? loader,
    $core.String? minecraft,
  }) {
    final result = ListLoaderVersionsRequest._();
    if (loader != null) result.loader = loader;
    if (minecraft != null) result.minecraft = minecraft;
    return result;
  }

  ListLoaderVersionsRequest._();

  factory ListLoaderVersionsRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ListLoaderVersionsRequest()..mergeFromBuffer(data, registry);
  factory ListLoaderVersionsRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ListLoaderVersionsRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'ListLoaderVersionsRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: ListLoaderVersionsRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'loader')
    ..aOS(2, _omitFieldNames ? '' : 'minecraft')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ListLoaderVersionsRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ListLoaderVersionsRequest copyWith(
          void Function(ListLoaderVersionsRequest) updates) =>
      super.copyWith((message) => updates(message as ListLoaderVersionsRequest))
          as ListLoaderVersionsRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use ListLoaderVersionsRequest() / ListLoaderVersionsRequest.new instead')
  static ListLoaderVersionsRequest create() => ListLoaderVersionsRequest._();
  static $pb.GeneratedMessage $_createMessage() =>
      ListLoaderVersionsRequest._();
  @$core.override
  ListLoaderVersionsRequest createEmptyInstance() =>
      ListLoaderVersionsRequest._();
  @$core.pragma('dart2js:noInline')
  static ListLoaderVersionsRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<ListLoaderVersionsRequest>(
          ListLoaderVersionsRequest.$_createMessage);
  static ListLoaderVersionsRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get loader => $_getSZ(0);
  @$pb.TagNumber(1)
  set loader($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasLoader() => $_has(0);
  @$pb.TagNumber(1)
  void clearLoader() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get minecraft => $_getSZ(1);
  @$pb.TagNumber(2)
  set minecraft($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasMinecraft() => $_has(1);
  @$pb.TagNumber(2)
  void clearMinecraft() => $_clearField(2);
}

class LoaderVersionList extends $pb.GeneratedMessage {
  factory LoaderVersionList({
    $core.String? loader,
    $core.String? minecraft,
    $core.Iterable<LoaderVersion>? versions,
  }) {
    final result = LoaderVersionList._();
    if (loader != null) result.loader = loader;
    if (minecraft != null) result.minecraft = minecraft;
    if (versions != null) result.versions.addAll(versions);
    return result;
  }

  LoaderVersionList._();

  factory LoaderVersionList.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      LoaderVersionList()..mergeFromBuffer(data, registry);
  factory LoaderVersionList.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      LoaderVersionList()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'LoaderVersionList',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: LoaderVersionList.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'loader')
    ..aOS(2, _omitFieldNames ? '' : 'minecraft')
    ..pPM<LoaderVersion>(3, _omitFieldNames ? '' : 'versions',
        subBuilder: LoaderVersion.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  LoaderVersionList clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  LoaderVersionList copyWith(void Function(LoaderVersionList) updates) =>
      super.copyWith((message) => updates(message as LoaderVersionList))
          as LoaderVersionList;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use LoaderVersionList() / LoaderVersionList.new instead')
  static LoaderVersionList create() => LoaderVersionList._();
  static $pb.GeneratedMessage $_createMessage() => LoaderVersionList._();
  @$core.override
  LoaderVersionList createEmptyInstance() => LoaderVersionList._();
  @$core.pragma('dart2js:noInline')
  static LoaderVersionList getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<LoaderVersionList>(
          LoaderVersionList.$_createMessage);
  static LoaderVersionList? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get loader => $_getSZ(0);
  @$pb.TagNumber(1)
  set loader($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasLoader() => $_has(0);
  @$pb.TagNumber(1)
  void clearLoader() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get minecraft => $_getSZ(1);
  @$pb.TagNumber(2)
  set minecraft($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasMinecraft() => $_has(1);
  @$pb.TagNumber(2)
  void clearMinecraft() => $_clearField(2);

  @$pb.TagNumber(3)
  $pb.PbList<LoaderVersion> get versions => $_getList(2);
}

class LoaderVersion extends $pb.GeneratedMessage {
  factory LoaderVersion({
    $core.String? loader,
    $core.String? uid,
    $core.String? version,
    $core.String? name,
    $core.String? releaseType,
    $core.String? releaseTime,
    $core.String? minecraftCompatibility,
    $core.bool? recommended,
    $core.bool? supported,
  }) {
    final result = LoaderVersion._();
    if (loader != null) result.loader = loader;
    if (uid != null) result.uid = uid;
    if (version != null) result.version = version;
    if (name != null) result.name = name;
    if (releaseType != null) result.releaseType = releaseType;
    if (releaseTime != null) result.releaseTime = releaseTime;
    if (minecraftCompatibility != null)
      result.minecraftCompatibility = minecraftCompatibility;
    if (recommended != null) result.recommended = recommended;
    if (supported != null) result.supported = supported;
    return result;
  }

  LoaderVersion._();

  factory LoaderVersion.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      LoaderVersion()..mergeFromBuffer(data, registry);
  factory LoaderVersion.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      LoaderVersion()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'LoaderVersion',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: LoaderVersion.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'loader')
    ..aOS(2, _omitFieldNames ? '' : 'uid')
    ..aOS(3, _omitFieldNames ? '' : 'version')
    ..aOS(4, _omitFieldNames ? '' : 'name')
    ..aOS(5, _omitFieldNames ? '' : 'releaseType')
    ..aOS(6, _omitFieldNames ? '' : 'releaseTime')
    ..aOS(7, _omitFieldNames ? '' : 'minecraftCompatibility')
    ..aOB(8, _omitFieldNames ? '' : 'recommended')
    ..aOB(9, _omitFieldNames ? '' : 'supported')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  LoaderVersion clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  LoaderVersion copyWith(void Function(LoaderVersion) updates) =>
      super.copyWith((message) => updates(message as LoaderVersion))
          as LoaderVersion;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use LoaderVersion() / LoaderVersion.new instead')
  static LoaderVersion create() => LoaderVersion._();
  static $pb.GeneratedMessage $_createMessage() => LoaderVersion._();
  @$core.override
  LoaderVersion createEmptyInstance() => LoaderVersion._();
  @$core.pragma('dart2js:noInline')
  static LoaderVersion getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<LoaderVersion>(
          LoaderVersion.$_createMessage);
  static LoaderVersion? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get loader => $_getSZ(0);
  @$pb.TagNumber(1)
  set loader($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasLoader() => $_has(0);
  @$pb.TagNumber(1)
  void clearLoader() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get uid => $_getSZ(1);
  @$pb.TagNumber(2)
  set uid($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasUid() => $_has(1);
  @$pb.TagNumber(2)
  void clearUid() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get version => $_getSZ(2);
  @$pb.TagNumber(3)
  set version($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasVersion() => $_has(2);
  @$pb.TagNumber(3)
  void clearVersion() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get name => $_getSZ(3);
  @$pb.TagNumber(4)
  set name($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasName() => $_has(3);
  @$pb.TagNumber(4)
  void clearName() => $_clearField(4);

  @$pb.TagNumber(5)
  $core.String get releaseType => $_getSZ(4);
  @$pb.TagNumber(5)
  set releaseType($core.String value) => $_setString(4, value);
  @$pb.TagNumber(5)
  $core.bool hasReleaseType() => $_has(4);
  @$pb.TagNumber(5)
  void clearReleaseType() => $_clearField(5);

  @$pb.TagNumber(6)
  $core.String get releaseTime => $_getSZ(5);
  @$pb.TagNumber(6)
  set releaseTime($core.String value) => $_setString(5, value);
  @$pb.TagNumber(6)
  $core.bool hasReleaseTime() => $_has(5);
  @$pb.TagNumber(6)
  void clearReleaseTime() => $_clearField(6);

  @$pb.TagNumber(7)
  $core.String get minecraftCompatibility => $_getSZ(6);
  @$pb.TagNumber(7)
  set minecraftCompatibility($core.String value) => $_setString(6, value);
  @$pb.TagNumber(7)
  $core.bool hasMinecraftCompatibility() => $_has(6);
  @$pb.TagNumber(7)
  void clearMinecraftCompatibility() => $_clearField(7);

  @$pb.TagNumber(8)
  $core.bool get recommended => $_getBF(7);
  @$pb.TagNumber(8)
  set recommended($core.bool value) => $_setBool(7, value);
  @$pb.TagNumber(8)
  $core.bool hasRecommended() => $_has(7);
  @$pb.TagNumber(8)
  void clearRecommended() => $_clearField(8);

  @$pb.TagNumber(9)
  $core.bool get supported => $_getBF(8);
  @$pb.TagNumber(9)
  set supported($core.bool value) => $_setBool(8, value);
  @$pb.TagNumber(9)
  $core.bool hasSupported() => $_has(8);
  @$pb.TagNumber(9)
  void clearSupported() => $_clearField(9);
}

class SelectInstanceRequest extends $pb.GeneratedMessage {
  factory SelectInstanceRequest({
    $core.String? instanceId,
  }) {
    final result = SelectInstanceRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    return result;
  }

  SelectInstanceRequest._();

  factory SelectInstanceRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      SelectInstanceRequest()..mergeFromBuffer(data, registry);
  factory SelectInstanceRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      SelectInstanceRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'SelectInstanceRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: SelectInstanceRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  SelectInstanceRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  SelectInstanceRequest copyWith(
          void Function(SelectInstanceRequest) updates) =>
      super.copyWith((message) => updates(message as SelectInstanceRequest))
          as SelectInstanceRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use SelectInstanceRequest() / SelectInstanceRequest.new instead')
  static SelectInstanceRequest create() => SelectInstanceRequest._();
  static $pb.GeneratedMessage $_createMessage() => SelectInstanceRequest._();
  @$core.override
  SelectInstanceRequest createEmptyInstance() => SelectInstanceRequest._();
  @$core.pragma('dart2js:noInline')
  static SelectInstanceRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<SelectInstanceRequest>(
          SelectInstanceRequest.$_createMessage);
  static SelectInstanceRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);
}

class DeleteInstanceRequest extends $pb.GeneratedMessage {
  factory DeleteInstanceRequest({
    $core.String? instanceId,
    $core.bool? confirmed,
  }) {
    final result = DeleteInstanceRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    if (confirmed != null) result.confirmed = confirmed;
    return result;
  }

  DeleteInstanceRequest._();

  factory DeleteInstanceRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      DeleteInstanceRequest()..mergeFromBuffer(data, registry);
  factory DeleteInstanceRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      DeleteInstanceRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'DeleteInstanceRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: DeleteInstanceRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..aOB(2, _omitFieldNames ? '' : 'confirmed')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  DeleteInstanceRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  DeleteInstanceRequest copyWith(
          void Function(DeleteInstanceRequest) updates) =>
      super.copyWith((message) => updates(message as DeleteInstanceRequest))
          as DeleteInstanceRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use DeleteInstanceRequest() / DeleteInstanceRequest.new instead')
  static DeleteInstanceRequest create() => DeleteInstanceRequest._();
  static $pb.GeneratedMessage $_createMessage() => DeleteInstanceRequest._();
  @$core.override
  DeleteInstanceRequest createEmptyInstance() => DeleteInstanceRequest._();
  @$core.pragma('dart2js:noInline')
  static DeleteInstanceRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<DeleteInstanceRequest>(
          DeleteInstanceRequest.$_createMessage);
  static DeleteInstanceRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.bool get confirmed => $_getBF(1);
  @$pb.TagNumber(2)
  set confirmed($core.bool value) => $_setBool(1, value);
  @$pb.TagNumber(2)
  $core.bool hasConfirmed() => $_has(1);
  @$pb.TagNumber(2)
  void clearConfirmed() => $_clearField(2);
}

class DeleteInstanceResponse extends $pb.GeneratedMessage {
  factory DeleteInstanceResponse({
    $core.bool? deleted,
  }) {
    final result = DeleteInstanceResponse._();
    if (deleted != null) result.deleted = deleted;
    return result;
  }

  DeleteInstanceResponse._();

  factory DeleteInstanceResponse.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      DeleteInstanceResponse()..mergeFromBuffer(data, registry);
  factory DeleteInstanceResponse.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      DeleteInstanceResponse()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'DeleteInstanceResponse',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: DeleteInstanceResponse.$_createMessage)
    ..aOB(1, _omitFieldNames ? '' : 'deleted')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  DeleteInstanceResponse clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  DeleteInstanceResponse copyWith(
          void Function(DeleteInstanceResponse) updates) =>
      super.copyWith((message) => updates(message as DeleteInstanceResponse))
          as DeleteInstanceResponse;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use DeleteInstanceResponse() / DeleteInstanceResponse.new instead')
  static DeleteInstanceResponse create() => DeleteInstanceResponse._();
  static $pb.GeneratedMessage $_createMessage() => DeleteInstanceResponse._();
  @$core.override
  DeleteInstanceResponse createEmptyInstance() => DeleteInstanceResponse._();
  @$core.pragma('dart2js:noInline')
  static DeleteInstanceResponse getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<DeleteInstanceResponse>(
          DeleteInstanceResponse.$_createMessage);
  static DeleteInstanceResponse? _defaultInstance;

  @$pb.TagNumber(1)
  $core.bool get deleted => $_getBF(0);
  @$pb.TagNumber(1)
  set deleted($core.bool value) => $_setBool(0, value);
  @$pb.TagNumber(1)
  $core.bool hasDeleted() => $_has(0);
  @$pb.TagNumber(1)
  void clearDeleted() => $_clearField(1);
}

class ListModsRequest extends $pb.GeneratedMessage {
  factory ListModsRequest({
    $core.String? instanceId,
  }) {
    final result = ListModsRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    return result;
  }

  ListModsRequest._();

  factory ListModsRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ListModsRequest()..mergeFromBuffer(data, registry);
  factory ListModsRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ListModsRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'ListModsRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: ListModsRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ListModsRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ListModsRequest copyWith(void Function(ListModsRequest) updates) =>
      super.copyWith((message) => updates(message as ListModsRequest))
          as ListModsRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use ListModsRequest() / ListModsRequest.new instead')
  static ListModsRequest create() => ListModsRequest._();
  static $pb.GeneratedMessage $_createMessage() => ListModsRequest._();
  @$core.override
  ListModsRequest createEmptyInstance() => ListModsRequest._();
  @$core.pragma('dart2js:noInline')
  static ListModsRequest getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<ListModsRequest>(
          ListModsRequest.$_createMessage);
  static ListModsRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);
}

class ModList extends $pb.GeneratedMessage {
  factory ModList({
    $core.String? instanceId,
    $core.Iterable<Mod>? mods,
  }) {
    final result = ModList._();
    if (instanceId != null) result.instanceId = instanceId;
    if (mods != null) result.mods.addAll(mods);
    return result;
  }

  ModList._();

  factory ModList.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ModList()..mergeFromBuffer(data, registry);
  factory ModList.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ModList()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'ModList',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: ModList.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..pPM<Mod>(2, _omitFieldNames ? '' : 'mods',
        subBuilder: Mod.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ModList clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ModList copyWith(void Function(ModList) updates) =>
      super.copyWith((message) => updates(message as ModList)) as ModList;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use ModList() / ModList.new instead')
  static ModList create() => ModList._();
  static $pb.GeneratedMessage $_createMessage() => ModList._();
  @$core.override
  ModList createEmptyInstance() => ModList._();
  @$core.pragma('dart2js:noInline')
  static ModList getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<ModList>(ModList.$_createMessage);
  static ModList? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);

  @$pb.TagNumber(2)
  $pb.PbList<Mod> get mods => $_getList(1);
}

class Mod extends $pb.GeneratedMessage {
  factory Mod({
    $core.String? provider,
    $core.String? projectId,
    $core.bool? enabled,
    $core.String? version,
  }) {
    final result = Mod._();
    if (provider != null) result.provider = provider;
    if (projectId != null) result.projectId = projectId;
    if (enabled != null) result.enabled = enabled;
    if (version != null) result.version = version;
    return result;
  }

  Mod._();

  factory Mod.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Mod()..mergeFromBuffer(data, registry);
  factory Mod.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Mod()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Mod',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Mod.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'provider')
    ..aOS(2, _omitFieldNames ? '' : 'projectId')
    ..aOB(3, _omitFieldNames ? '' : 'enabled')
    ..aOS(4, _omitFieldNames ? '' : 'version')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Mod clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Mod copyWith(void Function(Mod) updates) =>
      super.copyWith((message) => updates(message as Mod)) as Mod;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Mod() / Mod.new instead')
  static Mod create() => Mod._();
  static $pb.GeneratedMessage $_createMessage() => Mod._();
  @$core.override
  Mod createEmptyInstance() => Mod._();
  @$core.pragma('dart2js:noInline')
  static Mod getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Mod>(Mod.$_createMessage);
  static Mod? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get provider => $_getSZ(0);
  @$pb.TagNumber(1)
  set provider($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasProvider() => $_has(0);
  @$pb.TagNumber(1)
  void clearProvider() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get projectId => $_getSZ(1);
  @$pb.TagNumber(2)
  set projectId($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasProjectId() => $_has(1);
  @$pb.TagNumber(2)
  void clearProjectId() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.bool get enabled => $_getBF(2);
  @$pb.TagNumber(3)
  set enabled($core.bool value) => $_setBool(2, value);
  @$pb.TagNumber(3)
  $core.bool hasEnabled() => $_has(2);
  @$pb.TagNumber(3)
  void clearEnabled() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get version => $_getSZ(3);
  @$pb.TagNumber(4)
  set version($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasVersion() => $_has(3);
  @$pb.TagNumber(4)
  void clearVersion() => $_clearField(4);
}

class SearchModsRequest extends $pb.GeneratedMessage {
  factory SearchModsRequest({
    $core.String? instanceId,
    $core.String? query,
  }) {
    final result = SearchModsRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    if (query != null) result.query = query;
    return result;
  }

  SearchModsRequest._();

  factory SearchModsRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      SearchModsRequest()..mergeFromBuffer(data, registry);
  factory SearchModsRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      SearchModsRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'SearchModsRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: SearchModsRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..aOS(2, _omitFieldNames ? '' : 'query')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  SearchModsRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  SearchModsRequest copyWith(void Function(SearchModsRequest) updates) =>
      super.copyWith((message) => updates(message as SearchModsRequest))
          as SearchModsRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use SearchModsRequest() / SearchModsRequest.new instead')
  static SearchModsRequest create() => SearchModsRequest._();
  static $pb.GeneratedMessage $_createMessage() => SearchModsRequest._();
  @$core.override
  SearchModsRequest createEmptyInstance() => SearchModsRequest._();
  @$core.pragma('dart2js:noInline')
  static SearchModsRequest getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<SearchModsRequest>(
          SearchModsRequest.$_createMessage);
  static SearchModsRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get query => $_getSZ(1);
  @$pb.TagNumber(2)
  set query($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasQuery() => $_has(1);
  @$pb.TagNumber(2)
  void clearQuery() => $_clearField(2);
}

class ModSearchResult extends $pb.GeneratedMessage {
  factory ModSearchResult({
    $core.String? instanceId,
    $core.String? query,
    $core.Iterable<ModHit>? mods,
  }) {
    final result = ModSearchResult._();
    if (instanceId != null) result.instanceId = instanceId;
    if (query != null) result.query = query;
    if (mods != null) result.mods.addAll(mods);
    return result;
  }

  ModSearchResult._();

  factory ModSearchResult.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ModSearchResult()..mergeFromBuffer(data, registry);
  factory ModSearchResult.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ModSearchResult()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'ModSearchResult',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: ModSearchResult.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..aOS(2, _omitFieldNames ? '' : 'query')
    ..pPM<ModHit>(3, _omitFieldNames ? '' : 'mods',
        subBuilder: ModHit.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ModSearchResult clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ModSearchResult copyWith(void Function(ModSearchResult) updates) =>
      super.copyWith((message) => updates(message as ModSearchResult))
          as ModSearchResult;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use ModSearchResult() / ModSearchResult.new instead')
  static ModSearchResult create() => ModSearchResult._();
  static $pb.GeneratedMessage $_createMessage() => ModSearchResult._();
  @$core.override
  ModSearchResult createEmptyInstance() => ModSearchResult._();
  @$core.pragma('dart2js:noInline')
  static ModSearchResult getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<ModSearchResult>(
          ModSearchResult.$_createMessage);
  static ModSearchResult? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get query => $_getSZ(1);
  @$pb.TagNumber(2)
  set query($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasQuery() => $_has(1);
  @$pb.TagNumber(2)
  void clearQuery() => $_clearField(2);

  @$pb.TagNumber(3)
  $pb.PbList<ModHit> get mods => $_getList(2);
}

class ModHit extends $pb.GeneratedMessage {
  factory ModHit({
    $core.String? provider,
    $core.String? projectId,
    $core.String? title,
    $core.String? summary,
  }) {
    final result = ModHit._();
    if (provider != null) result.provider = provider;
    if (projectId != null) result.projectId = projectId;
    if (title != null) result.title = title;
    if (summary != null) result.summary = summary;
    return result;
  }

  ModHit._();

  factory ModHit.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ModHit()..mergeFromBuffer(data, registry);
  factory ModHit.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ModHit()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'ModHit',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: ModHit.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'provider')
    ..aOS(2, _omitFieldNames ? '' : 'projectId')
    ..aOS(3, _omitFieldNames ? '' : 'title')
    ..aOS(4, _omitFieldNames ? '' : 'summary')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ModHit clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ModHit copyWith(void Function(ModHit) updates) =>
      super.copyWith((message) => updates(message as ModHit)) as ModHit;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use ModHit() / ModHit.new instead')
  static ModHit create() => ModHit._();
  static $pb.GeneratedMessage $_createMessage() => ModHit._();
  @$core.override
  ModHit createEmptyInstance() => ModHit._();
  @$core.pragma('dart2js:noInline')
  static ModHit getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<ModHit>(ModHit.$_createMessage);
  static ModHit? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get provider => $_getSZ(0);
  @$pb.TagNumber(1)
  set provider($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasProvider() => $_has(0);
  @$pb.TagNumber(1)
  void clearProvider() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get projectId => $_getSZ(1);
  @$pb.TagNumber(2)
  set projectId($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasProjectId() => $_has(1);
  @$pb.TagNumber(2)
  void clearProjectId() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get title => $_getSZ(2);
  @$pb.TagNumber(3)
  set title($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasTitle() => $_has(2);
  @$pb.TagNumber(3)
  void clearTitle() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get summary => $_getSZ(3);
  @$pb.TagNumber(4)
  set summary($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasSummary() => $_has(3);
  @$pb.TagNumber(4)
  void clearSummary() => $_clearField(4);
}

class AddModRequest extends $pb.GeneratedMessage {
  factory AddModRequest({
    $core.String? instanceId,
    $core.String? provider,
    $core.String? projectId,
    $core.String? version,
  }) {
    final result = AddModRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    if (provider != null) result.provider = provider;
    if (projectId != null) result.projectId = projectId;
    if (version != null) result.version = version;
    return result;
  }

  AddModRequest._();

  factory AddModRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      AddModRequest()..mergeFromBuffer(data, registry);
  factory AddModRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      AddModRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'AddModRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: AddModRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..aOS(2, _omitFieldNames ? '' : 'provider')
    ..aOS(3, _omitFieldNames ? '' : 'projectId')
    ..aOS(4, _omitFieldNames ? '' : 'version')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  AddModRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  AddModRequest copyWith(void Function(AddModRequest) updates) =>
      super.copyWith((message) => updates(message as AddModRequest))
          as AddModRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use AddModRequest() / AddModRequest.new instead')
  static AddModRequest create() => AddModRequest._();
  static $pb.GeneratedMessage $_createMessage() => AddModRequest._();
  @$core.override
  AddModRequest createEmptyInstance() => AddModRequest._();
  @$core.pragma('dart2js:noInline')
  static AddModRequest getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<AddModRequest>(
          AddModRequest.$_createMessage);
  static AddModRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get provider => $_getSZ(1);
  @$pb.TagNumber(2)
  set provider($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasProvider() => $_has(1);
  @$pb.TagNumber(2)
  void clearProvider() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get projectId => $_getSZ(2);
  @$pb.TagNumber(3)
  set projectId($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasProjectId() => $_has(2);
  @$pb.TagNumber(3)
  void clearProjectId() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get version => $_getSZ(3);
  @$pb.TagNumber(4)
  set version($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasVersion() => $_has(3);
  @$pb.TagNumber(4)
  void clearVersion() => $_clearField(4);
}

class RemoveModRequest extends $pb.GeneratedMessage {
  factory RemoveModRequest({
    $core.String? instanceId,
    $core.String? provider,
    $core.String? projectId,
  }) {
    final result = RemoveModRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    if (provider != null) result.provider = provider;
    if (projectId != null) result.projectId = projectId;
    return result;
  }

  RemoveModRequest._();

  factory RemoveModRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      RemoveModRequest()..mergeFromBuffer(data, registry);
  factory RemoveModRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      RemoveModRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'RemoveModRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: RemoveModRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..aOS(2, _omitFieldNames ? '' : 'provider')
    ..aOS(3, _omitFieldNames ? '' : 'projectId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  RemoveModRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  RemoveModRequest copyWith(void Function(RemoveModRequest) updates) =>
      super.copyWith((message) => updates(message as RemoveModRequest))
          as RemoveModRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use RemoveModRequest() / RemoveModRequest.new instead')
  static RemoveModRequest create() => RemoveModRequest._();
  static $pb.GeneratedMessage $_createMessage() => RemoveModRequest._();
  @$core.override
  RemoveModRequest createEmptyInstance() => RemoveModRequest._();
  @$core.pragma('dart2js:noInline')
  static RemoveModRequest getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<RemoveModRequest>(
          RemoveModRequest.$_createMessage);
  static RemoveModRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get provider => $_getSZ(1);
  @$pb.TagNumber(2)
  set provider($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasProvider() => $_has(1);
  @$pb.TagNumber(2)
  void clearProvider() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get projectId => $_getSZ(2);
  @$pb.TagNumber(3)
  set projectId($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasProjectId() => $_has(2);
  @$pb.TagNumber(3)
  void clearProjectId() => $_clearField(3);
}

class SetModEnabledRequest extends $pb.GeneratedMessage {
  factory SetModEnabledRequest({
    $core.String? instanceId,
    $core.String? provider,
    $core.String? projectId,
    $core.bool? enabled,
  }) {
    final result = SetModEnabledRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    if (provider != null) result.provider = provider;
    if (projectId != null) result.projectId = projectId;
    if (enabled != null) result.enabled = enabled;
    return result;
  }

  SetModEnabledRequest._();

  factory SetModEnabledRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      SetModEnabledRequest()..mergeFromBuffer(data, registry);
  factory SetModEnabledRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      SetModEnabledRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'SetModEnabledRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: SetModEnabledRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..aOS(2, _omitFieldNames ? '' : 'provider')
    ..aOS(3, _omitFieldNames ? '' : 'projectId')
    ..aOB(4, _omitFieldNames ? '' : 'enabled')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  SetModEnabledRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  SetModEnabledRequest copyWith(void Function(SetModEnabledRequest) updates) =>
      super.copyWith((message) => updates(message as SetModEnabledRequest))
          as SetModEnabledRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use SetModEnabledRequest() / SetModEnabledRequest.new instead')
  static SetModEnabledRequest create() => SetModEnabledRequest._();
  static $pb.GeneratedMessage $_createMessage() => SetModEnabledRequest._();
  @$core.override
  SetModEnabledRequest createEmptyInstance() => SetModEnabledRequest._();
  @$core.pragma('dart2js:noInline')
  static SetModEnabledRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<SetModEnabledRequest>(
          SetModEnabledRequest.$_createMessage);
  static SetModEnabledRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get provider => $_getSZ(1);
  @$pb.TagNumber(2)
  set provider($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasProvider() => $_has(1);
  @$pb.TagNumber(2)
  void clearProvider() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get projectId => $_getSZ(2);
  @$pb.TagNumber(3)
  set projectId($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasProjectId() => $_has(2);
  @$pb.TagNumber(3)
  void clearProjectId() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.bool get enabled => $_getBF(3);
  @$pb.TagNumber(4)
  set enabled($core.bool value) => $_setBool(3, value);
  @$pb.TagNumber(4)
  $core.bool hasEnabled() => $_has(3);
  @$pb.TagNumber(4)
  void clearEnabled() => $_clearField(4);
}

class UpdateModsRequest extends $pb.GeneratedMessage {
  factory UpdateModsRequest({
    $core.String? instanceId,
  }) {
    final result = UpdateModsRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    return result;
  }

  UpdateModsRequest._();

  factory UpdateModsRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      UpdateModsRequest()..mergeFromBuffer(data, registry);
  factory UpdateModsRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      UpdateModsRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'UpdateModsRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: UpdateModsRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  UpdateModsRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  UpdateModsRequest copyWith(void Function(UpdateModsRequest) updates) =>
      super.copyWith((message) => updates(message as UpdateModsRequest))
          as UpdateModsRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use UpdateModsRequest() / UpdateModsRequest.new instead')
  static UpdateModsRequest create() => UpdateModsRequest._();
  static $pb.GeneratedMessage $_createMessage() => UpdateModsRequest._();
  @$core.override
  UpdateModsRequest createEmptyInstance() => UpdateModsRequest._();
  @$core.pragma('dart2js:noInline')
  static UpdateModsRequest getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<UpdateModsRequest>(
          UpdateModsRequest.$_createMessage);
  static UpdateModsRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);
}

class PlanInstallRequest extends $pb.GeneratedMessage {
  factory PlanInstallRequest({
    $core.String? instanceId,
  }) {
    final result = PlanInstallRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    return result;
  }

  PlanInstallRequest._();

  factory PlanInstallRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      PlanInstallRequest()..mergeFromBuffer(data, registry);
  factory PlanInstallRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      PlanInstallRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'PlanInstallRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: PlanInstallRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  PlanInstallRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  PlanInstallRequest copyWith(void Function(PlanInstallRequest) updates) =>
      super.copyWith((message) => updates(message as PlanInstallRequest))
          as PlanInstallRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use PlanInstallRequest() / PlanInstallRequest.new instead')
  static PlanInstallRequest create() => PlanInstallRequest._();
  static $pb.GeneratedMessage $_createMessage() => PlanInstallRequest._();
  @$core.override
  PlanInstallRequest createEmptyInstance() => PlanInstallRequest._();
  @$core.pragma('dart2js:noInline')
  static PlanInstallRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<PlanInstallRequest>(
          PlanInstallRequest.$_createMessage);
  static PlanInstallRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);
}

class StartInstallRequest extends $pb.GeneratedMessage {
  factory StartInstallRequest({
    $core.String? planId,
    $core.String? instanceId,
    $core.Iterable<$core.String>? allowSources,
    $core.bool? allowAllSources,
  }) {
    final result = StartInstallRequest._();
    if (planId != null) result.planId = planId;
    if (instanceId != null) result.instanceId = instanceId;
    if (allowSources != null) result.allowSources.addAll(allowSources);
    if (allowAllSources != null) result.allowAllSources = allowAllSources;
    return result;
  }

  StartInstallRequest._();

  factory StartInstallRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      StartInstallRequest()..mergeFromBuffer(data, registry);
  factory StartInstallRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      StartInstallRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'StartInstallRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: StartInstallRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'planId')
    ..aOS(2, _omitFieldNames ? '' : 'instanceId')
    ..pPS(3, _omitFieldNames ? '' : 'allowSources')
    ..aOB(4, _omitFieldNames ? '' : 'allowAllSources')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  StartInstallRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  StartInstallRequest copyWith(void Function(StartInstallRequest) updates) =>
      super.copyWith((message) => updates(message as StartInstallRequest))
          as StartInstallRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core
      .Deprecated('Use StartInstallRequest() / StartInstallRequest.new instead')
  static StartInstallRequest create() => StartInstallRequest._();
  static $pb.GeneratedMessage $_createMessage() => StartInstallRequest._();
  @$core.override
  StartInstallRequest createEmptyInstance() => StartInstallRequest._();
  @$core.pragma('dart2js:noInline')
  static StartInstallRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<StartInstallRequest>(
          StartInstallRequest.$_createMessage);
  static StartInstallRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get planId => $_getSZ(0);
  @$pb.TagNumber(1)
  set planId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasPlanId() => $_has(0);
  @$pb.TagNumber(1)
  void clearPlanId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get instanceId => $_getSZ(1);
  @$pb.TagNumber(2)
  set instanceId($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasInstanceId() => $_has(1);
  @$pb.TagNumber(2)
  void clearInstanceId() => $_clearField(2);

  /// Exact prefixes the person approved. Empty means none; use allow_all_sources
  /// only when the surface explicitly showed and approved every declared host.
  @$pb.TagNumber(3)
  $pb.PbList<$core.String> get allowSources => $_getList(2);

  @$pb.TagNumber(4)
  $core.bool get allowAllSources => $_getBF(3);
  @$pb.TagNumber(4)
  set allowAllSources($core.bool value) => $_setBool(3, value);
  @$pb.TagNumber(4)
  $core.bool hasAllowAllSources() => $_has(3);
  @$pb.TagNumber(4)
  void clearAllowAllSources() => $_clearField(4);
}

class StartLaunchRequest extends $pb.GeneratedMessage {
  factory StartLaunchRequest({
    $core.String? instanceId,
    $core.bool? allowLaunch,
  }) {
    final result = StartLaunchRequest._();
    if (instanceId != null) result.instanceId = instanceId;
    if (allowLaunch != null) result.allowLaunch = allowLaunch;
    return result;
  }

  StartLaunchRequest._();

  factory StartLaunchRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      StartLaunchRequest()..mergeFromBuffer(data, registry);
  factory StartLaunchRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      StartLaunchRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'StartLaunchRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: StartLaunchRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'instanceId')
    ..aOB(2, _omitFieldNames ? '' : 'allowLaunch')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  StartLaunchRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  StartLaunchRequest copyWith(void Function(StartLaunchRequest) updates) =>
      super.copyWith((message) => updates(message as StartLaunchRequest))
          as StartLaunchRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use StartLaunchRequest() / StartLaunchRequest.new instead')
  static StartLaunchRequest create() => StartLaunchRequest._();
  static $pb.GeneratedMessage $_createMessage() => StartLaunchRequest._();
  @$core.override
  StartLaunchRequest createEmptyInstance() => StartLaunchRequest._();
  @$core.pragma('dart2js:noInline')
  static StartLaunchRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<StartLaunchRequest>(
          StartLaunchRequest.$_createMessage);
  static StartLaunchRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get instanceId => $_getSZ(0);
  @$pb.TagNumber(1)
  set instanceId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasInstanceId() => $_has(0);
  @$pb.TagNumber(1)
  void clearInstanceId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.bool get allowLaunch => $_getBF(1);
  @$pb.TagNumber(2)
  set allowLaunch($core.bool value) => $_setBool(1, value);
  @$pb.TagNumber(2)
  $core.bool hasAllowLaunch() => $_has(1);
  @$pb.TagNumber(2)
  void clearAllowLaunch() => $_clearField(2);
}

class CancelOperationRequest extends $pb.GeneratedMessage {
  factory CancelOperationRequest({
    $core.String? operationId,
  }) {
    final result = CancelOperationRequest._();
    if (operationId != null) result.operationId = operationId;
    return result;
  }

  CancelOperationRequest._();

  factory CancelOperationRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CancelOperationRequest()..mergeFromBuffer(data, registry);
  factory CancelOperationRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CancelOperationRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'CancelOperationRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: CancelOperationRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'operationId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CancelOperationRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CancelOperationRequest copyWith(
          void Function(CancelOperationRequest) updates) =>
      super.copyWith((message) => updates(message as CancelOperationRequest))
          as CancelOperationRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use CancelOperationRequest() / CancelOperationRequest.new instead')
  static CancelOperationRequest create() => CancelOperationRequest._();
  static $pb.GeneratedMessage $_createMessage() => CancelOperationRequest._();
  @$core.override
  CancelOperationRequest createEmptyInstance() => CancelOperationRequest._();
  @$core.pragma('dart2js:noInline')
  static CancelOperationRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<CancelOperationRequest>(
          CancelOperationRequest.$_createMessage);
  static CancelOperationRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get operationId => $_getSZ(0);
  @$pb.TagNumber(1)
  set operationId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasOperationId() => $_has(0);
  @$pb.TagNumber(1)
  void clearOperationId() => $_clearField(1);
}

class CancelOperationResponse extends $pb.GeneratedMessage {
  factory CancelOperationResponse({
    $core.bool? accepted,
  }) {
    final result = CancelOperationResponse._();
    if (accepted != null) result.accepted = accepted;
    return result;
  }

  CancelOperationResponse._();

  factory CancelOperationResponse.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CancelOperationResponse()..mergeFromBuffer(data, registry);
  factory CancelOperationResponse.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      CancelOperationResponse()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'CancelOperationResponse',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: CancelOperationResponse.$_createMessage)
    ..aOB(1, _omitFieldNames ? '' : 'accepted')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CancelOperationResponse clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  CancelOperationResponse copyWith(
          void Function(CancelOperationResponse) updates) =>
      super.copyWith((message) => updates(message as CancelOperationResponse))
          as CancelOperationResponse;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use CancelOperationResponse() / CancelOperationResponse.new instead')
  static CancelOperationResponse create() => CancelOperationResponse._();
  static $pb.GeneratedMessage $_createMessage() => CancelOperationResponse._();
  @$core.override
  CancelOperationResponse createEmptyInstance() => CancelOperationResponse._();
  @$core.pragma('dart2js:noInline')
  static CancelOperationResponse getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<CancelOperationResponse>(
          CancelOperationResponse.$_createMessage);
  static CancelOperationResponse? _defaultInstance;

  @$pb.TagNumber(1)
  $core.bool get accepted => $_getBF(0);
  @$pb.TagNumber(1)
  set accepted($core.bool value) => $_setBool(0, value);
  @$pb.TagNumber(1)
  $core.bool hasAccepted() => $_has(0);
  @$pb.TagNumber(1)
  void clearAccepted() => $_clearField(1);
}

class WatchEventsRequest extends $pb.GeneratedMessage {
  factory WatchEventsRequest({
    $core.String? operationId,
    $fixnum.Int64? afterSequence,
  }) {
    final result = WatchEventsRequest._();
    if (operationId != null) result.operationId = operationId;
    if (afterSequence != null) result.afterSequence = afterSequence;
    return result;
  }

  WatchEventsRequest._();

  factory WatchEventsRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      WatchEventsRequest()..mergeFromBuffer(data, registry);
  factory WatchEventsRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      WatchEventsRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'WatchEventsRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: WatchEventsRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'operationId')
    ..aInt64(2, _omitFieldNames ? '' : 'afterSequence')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  WatchEventsRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  WatchEventsRequest copyWith(void Function(WatchEventsRequest) updates) =>
      super.copyWith((message) => updates(message as WatchEventsRequest))
          as WatchEventsRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use WatchEventsRequest() / WatchEventsRequest.new instead')
  static WatchEventsRequest create() => WatchEventsRequest._();
  static $pb.GeneratedMessage $_createMessage() => WatchEventsRequest._();
  @$core.override
  WatchEventsRequest createEmptyInstance() => WatchEventsRequest._();
  @$core.pragma('dart2js:noInline')
  static WatchEventsRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<WatchEventsRequest>(
          WatchEventsRequest.$_createMessage);
  static WatchEventsRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get operationId => $_getSZ(0);
  @$pb.TagNumber(1)
  set operationId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasOperationId() => $_has(0);
  @$pb.TagNumber(1)
  void clearOperationId() => $_clearField(1);

  @$pb.TagNumber(2)
  $fixnum.Int64 get afterSequence => $_getI64(1);
  @$pb.TagNumber(2)
  set afterSequence($fixnum.Int64 value) => $_setInt64(1, value);
  @$pb.TagNumber(2)
  $core.bool hasAfterSequence() => $_has(1);
  @$pb.TagNumber(2)
  void clearAfterSequence() => $_clearField(2);
}

class RespondPromptRequest extends $pb.GeneratedMessage {
  factory RespondPromptRequest({
    $core.String? promptId,
    $core.bool? confirmed,
    $core.String? value,
    $core.int? selectedIndex,
  }) {
    final result = RespondPromptRequest._();
    if (promptId != null) result.promptId = promptId;
    if (confirmed != null) result.confirmed = confirmed;
    if (value != null) result.value = value;
    if (selectedIndex != null) result.selectedIndex = selectedIndex;
    return result;
  }

  RespondPromptRequest._();

  factory RespondPromptRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      RespondPromptRequest()..mergeFromBuffer(data, registry);
  factory RespondPromptRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      RespondPromptRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'RespondPromptRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: RespondPromptRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'promptId')
    ..aOB(2, _omitFieldNames ? '' : 'confirmed')
    ..aOS(3, _omitFieldNames ? '' : 'value')
    ..aI(4, _omitFieldNames ? '' : 'selectedIndex')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  RespondPromptRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  RespondPromptRequest copyWith(void Function(RespondPromptRequest) updates) =>
      super.copyWith((message) => updates(message as RespondPromptRequest))
          as RespondPromptRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use RespondPromptRequest() / RespondPromptRequest.new instead')
  static RespondPromptRequest create() => RespondPromptRequest._();
  static $pb.GeneratedMessage $_createMessage() => RespondPromptRequest._();
  @$core.override
  RespondPromptRequest createEmptyInstance() => RespondPromptRequest._();
  @$core.pragma('dart2js:noInline')
  static RespondPromptRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<RespondPromptRequest>(
          RespondPromptRequest.$_createMessage);
  static RespondPromptRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get promptId => $_getSZ(0);
  @$pb.TagNumber(1)
  set promptId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasPromptId() => $_has(0);
  @$pb.TagNumber(1)
  void clearPromptId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.bool get confirmed => $_getBF(1);
  @$pb.TagNumber(2)
  set confirmed($core.bool value) => $_setBool(1, value);
  @$pb.TagNumber(2)
  $core.bool hasConfirmed() => $_has(1);
  @$pb.TagNumber(2)
  void clearConfirmed() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get value => $_getSZ(2);
  @$pb.TagNumber(3)
  set value($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasValue() => $_has(2);
  @$pb.TagNumber(3)
  void clearValue() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.int get selectedIndex => $_getIZ(3);
  @$pb.TagNumber(4)
  set selectedIndex($core.int value) => $_setSignedInt32(3, value);
  @$pb.TagNumber(4)
  $core.bool hasSelectedIndex() => $_has(3);
  @$pb.TagNumber(4)
  void clearSelectedIndex() => $_clearField(4);
}

class RespondPromptResponse extends $pb.GeneratedMessage {
  factory RespondPromptResponse({
    $core.bool? accepted,
  }) {
    final result = RespondPromptResponse._();
    if (accepted != null) result.accepted = accepted;
    return result;
  }

  RespondPromptResponse._();

  factory RespondPromptResponse.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      RespondPromptResponse()..mergeFromBuffer(data, registry);
  factory RespondPromptResponse.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      RespondPromptResponse()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'RespondPromptResponse',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: RespondPromptResponse.$_createMessage)
    ..aOB(1, _omitFieldNames ? '' : 'accepted')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  RespondPromptResponse clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  RespondPromptResponse copyWith(
          void Function(RespondPromptResponse) updates) =>
      super.copyWith((message) => updates(message as RespondPromptResponse))
          as RespondPromptResponse;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use RespondPromptResponse() / RespondPromptResponse.new instead')
  static RespondPromptResponse create() => RespondPromptResponse._();
  static $pb.GeneratedMessage $_createMessage() => RespondPromptResponse._();
  @$core.override
  RespondPromptResponse createEmptyInstance() => RespondPromptResponse._();
  @$core.pragma('dart2js:noInline')
  static RespondPromptResponse getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<RespondPromptResponse>(
          RespondPromptResponse.$_createMessage);
  static RespondPromptResponse? _defaultInstance;

  @$pb.TagNumber(1)
  $core.bool get accepted => $_getBF(0);
  @$pb.TagNumber(1)
  set accepted($core.bool value) => $_setBool(0, value);
  @$pb.TagNumber(1)
  $core.bool hasAccepted() => $_has(0);
  @$pb.TagNumber(1)
  void clearAccepted() => $_clearField(1);
}

class Overview extends $pb.GeneratedMessage {
  factory Overview({
    $core.int? schemaVersion,
    $core.Iterable<Account>? accounts,
    $core.String? selectedAccountId,
    $core.Iterable<Game>? games,
  }) {
    final result = Overview._();
    if (schemaVersion != null) result.schemaVersion = schemaVersion;
    if (accounts != null) result.accounts.addAll(accounts);
    if (selectedAccountId != null) result.selectedAccountId = selectedAccountId;
    if (games != null) result.games.addAll(games);
    return result;
  }

  Overview._();

  factory Overview.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Overview()..mergeFromBuffer(data, registry);
  factory Overview.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Overview()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Overview',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Overview.$_createMessage)
    ..aI(1, _omitFieldNames ? '' : 'schemaVersion')
    ..pPM<Account>(2, _omitFieldNames ? '' : 'accounts',
        subBuilder: Account.$_createMessage)
    ..aOS(3, _omitFieldNames ? '' : 'selectedAccountId')
    ..pPM<Game>(4, _omitFieldNames ? '' : 'games',
        subBuilder: Game.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Overview clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Overview copyWith(void Function(Overview) updates) =>
      super.copyWith((message) => updates(message as Overview)) as Overview;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Overview() / Overview.new instead')
  static Overview create() => Overview._();
  static $pb.GeneratedMessage $_createMessage() => Overview._();
  @$core.override
  Overview createEmptyInstance() => Overview._();
  @$core.pragma('dart2js:noInline')
  static Overview getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Overview>(Overview.$_createMessage);
  static Overview? _defaultInstance;

  @$pb.TagNumber(1)
  $core.int get schemaVersion => $_getIZ(0);
  @$pb.TagNumber(1)
  set schemaVersion($core.int value) => $_setSignedInt32(0, value);
  @$pb.TagNumber(1)
  $core.bool hasSchemaVersion() => $_has(0);
  @$pb.TagNumber(1)
  void clearSchemaVersion() => $_clearField(1);

  @$pb.TagNumber(2)
  $pb.PbList<Account> get accounts => $_getList(1);

  @$pb.TagNumber(3)
  $core.String get selectedAccountId => $_getSZ(2);
  @$pb.TagNumber(3)
  set selectedAccountId($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasSelectedAccountId() => $_has(2);
  @$pb.TagNumber(3)
  void clearSelectedAccountId() => $_clearField(3);

  @$pb.TagNumber(4)
  $pb.PbList<Game> get games => $_getList(3);
}

class Account extends $pb.GeneratedMessage {
  factory Account({
    $core.String? id,
    $core.String? provider,
    $core.String? username,
    $core.bool? offline,
    $core.bool? selected,
  }) {
    final result = Account._();
    if (id != null) result.id = id;
    if (provider != null) result.provider = provider;
    if (username != null) result.username = username;
    if (offline != null) result.offline = offline;
    if (selected != null) result.selected = selected;
    return result;
  }

  Account._();

  factory Account.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Account()..mergeFromBuffer(data, registry);
  factory Account.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Account()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Account',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Account.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'id')
    ..aOS(2, _omitFieldNames ? '' : 'provider')
    ..aOS(3, _omitFieldNames ? '' : 'username')
    ..aOB(4, _omitFieldNames ? '' : 'offline')
    ..aOB(5, _omitFieldNames ? '' : 'selected')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Account clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Account copyWith(void Function(Account) updates) =>
      super.copyWith((message) => updates(message as Account)) as Account;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Account() / Account.new instead')
  static Account create() => Account._();
  static $pb.GeneratedMessage $_createMessage() => Account._();
  @$core.override
  Account createEmptyInstance() => Account._();
  @$core.pragma('dart2js:noInline')
  static Account getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Account>(Account.$_createMessage);
  static Account? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get id => $_getSZ(0);
  @$pb.TagNumber(1)
  set id($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasId() => $_has(0);
  @$pb.TagNumber(1)
  void clearId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get provider => $_getSZ(1);
  @$pb.TagNumber(2)
  set provider($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasProvider() => $_has(1);
  @$pb.TagNumber(2)
  void clearProvider() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get username => $_getSZ(2);
  @$pb.TagNumber(3)
  set username($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasUsername() => $_has(2);
  @$pb.TagNumber(3)
  void clearUsername() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.bool get offline => $_getBF(3);
  @$pb.TagNumber(4)
  set offline($core.bool value) => $_setBool(3, value);
  @$pb.TagNumber(4)
  $core.bool hasOffline() => $_has(3);
  @$pb.TagNumber(4)
  void clearOffline() => $_clearField(4);

  @$pb.TagNumber(5)
  $core.bool get selected => $_getBF(4);
  @$pb.TagNumber(5)
  set selected($core.bool value) => $_setBool(4, value);
  @$pb.TagNumber(5)
  $core.bool hasSelected() => $_has(4);
  @$pb.TagNumber(5)
  void clearSelected() => $_clearField(5);
}

class Game extends $pb.GeneratedMessage {
  factory Game({
    $core.String? id,
    $core.String? name,
    $core.bool? ready,
    $core.String? summary,
    $core.String? next,
    $core.Iterable<Step>? steps,
    $core.String? selectedAccountId,
    $core.String? selectedInstanceId,
    $core.Iterable<Instance>? instances,
  }) {
    final result = Game._();
    if (id != null) result.id = id;
    if (name != null) result.name = name;
    if (ready != null) result.ready = ready;
    if (summary != null) result.summary = summary;
    if (next != null) result.next = next;
    if (steps != null) result.steps.addAll(steps);
    if (selectedAccountId != null) result.selectedAccountId = selectedAccountId;
    if (selectedInstanceId != null)
      result.selectedInstanceId = selectedInstanceId;
    if (instances != null) result.instances.addAll(instances);
    return result;
  }

  Game._();

  factory Game.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Game()..mergeFromBuffer(data, registry);
  factory Game.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Game()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Game',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Game.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'id')
    ..aOS(2, _omitFieldNames ? '' : 'name')
    ..aOB(3, _omitFieldNames ? '' : 'ready')
    ..aOS(4, _omitFieldNames ? '' : 'summary')
    ..aOS(5, _omitFieldNames ? '' : 'next')
    ..pPM<Step>(6, _omitFieldNames ? '' : 'steps',
        subBuilder: Step.$_createMessage)
    ..aOS(7, _omitFieldNames ? '' : 'selectedAccountId')
    ..aOS(8, _omitFieldNames ? '' : 'selectedInstanceId')
    ..pPM<Instance>(9, _omitFieldNames ? '' : 'instances',
        subBuilder: Instance.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Game clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Game copyWith(void Function(Game) updates) =>
      super.copyWith((message) => updates(message as Game)) as Game;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Game() / Game.new instead')
  static Game create() => Game._();
  static $pb.GeneratedMessage $_createMessage() => Game._();
  @$core.override
  Game createEmptyInstance() => Game._();
  @$core.pragma('dart2js:noInline')
  static Game getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Game>(Game.$_createMessage);
  static Game? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get id => $_getSZ(0);
  @$pb.TagNumber(1)
  set id($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasId() => $_has(0);
  @$pb.TagNumber(1)
  void clearId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get name => $_getSZ(1);
  @$pb.TagNumber(2)
  set name($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasName() => $_has(1);
  @$pb.TagNumber(2)
  void clearName() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.bool get ready => $_getBF(2);
  @$pb.TagNumber(3)
  set ready($core.bool value) => $_setBool(2, value);
  @$pb.TagNumber(3)
  $core.bool hasReady() => $_has(2);
  @$pb.TagNumber(3)
  void clearReady() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get summary => $_getSZ(3);
  @$pb.TagNumber(4)
  set summary($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasSummary() => $_has(3);
  @$pb.TagNumber(4)
  void clearSummary() => $_clearField(4);

  @$pb.TagNumber(5)
  $core.String get next => $_getSZ(4);
  @$pb.TagNumber(5)
  set next($core.String value) => $_setString(4, value);
  @$pb.TagNumber(5)
  $core.bool hasNext() => $_has(4);
  @$pb.TagNumber(5)
  void clearNext() => $_clearField(5);

  @$pb.TagNumber(6)
  $pb.PbList<Step> get steps => $_getList(5);

  @$pb.TagNumber(7)
  $core.String get selectedAccountId => $_getSZ(6);
  @$pb.TagNumber(7)
  set selectedAccountId($core.String value) => $_setString(6, value);
  @$pb.TagNumber(7)
  $core.bool hasSelectedAccountId() => $_has(6);
  @$pb.TagNumber(7)
  void clearSelectedAccountId() => $_clearField(7);

  @$pb.TagNumber(8)
  $core.String get selectedInstanceId => $_getSZ(7);
  @$pb.TagNumber(8)
  set selectedInstanceId($core.String value) => $_setString(7, value);
  @$pb.TagNumber(8)
  $core.bool hasSelectedInstanceId() => $_has(7);
  @$pb.TagNumber(8)
  void clearSelectedInstanceId() => $_clearField(8);

  @$pb.TagNumber(9)
  $pb.PbList<Instance> get instances => $_getList(8);
}

class Step extends $pb.GeneratedMessage {
  factory Step({
    $core.String? label,
    $core.bool? done,
    $core.String? command,
  }) {
    final result = Step._();
    if (label != null) result.label = label;
    if (done != null) result.done = done;
    if (command != null) result.command = command;
    return result;
  }

  Step._();

  factory Step.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Step()..mergeFromBuffer(data, registry);
  factory Step.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Step()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Step',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Step.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'label')
    ..aOB(2, _omitFieldNames ? '' : 'done')
    ..aOS(3, _omitFieldNames ? '' : 'command')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Step clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Step copyWith(void Function(Step) updates) =>
      super.copyWith((message) => updates(message as Step)) as Step;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Step() / Step.new instead')
  static Step create() => Step._();
  static $pb.GeneratedMessage $_createMessage() => Step._();
  @$core.override
  Step createEmptyInstance() => Step._();
  @$core.pragma('dart2js:noInline')
  static Step getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Step>(Step.$_createMessage);
  static Step? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get label => $_getSZ(0);
  @$pb.TagNumber(1)
  set label($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasLabel() => $_has(0);
  @$pb.TagNumber(1)
  void clearLabel() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.bool get done => $_getBF(1);
  @$pb.TagNumber(2)
  set done($core.bool value) => $_setBool(1, value);
  @$pb.TagNumber(2)
  $core.bool hasDone() => $_has(1);
  @$pb.TagNumber(2)
  void clearDone() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get command => $_getSZ(2);
  @$pb.TagNumber(3)
  set command($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasCommand() => $_has(2);
  @$pb.TagNumber(3)
  void clearCommand() => $_clearField(3);
}

class Instance extends $pb.GeneratedMessage {
  factory Instance({
    $core.String? id,
    $core.String? name,
    $core.String? gameId,
    $core.String? gameVersion,
    Loader? loader,
    $core.bool? selected,
    $core.bool? installed,
    $core.bool? pendingInstall,
    $core.String? accountId,
    JavaPolicy? java,
    LaunchSettings? launch,
  }) {
    final result = Instance._();
    if (id != null) result.id = id;
    if (name != null) result.name = name;
    if (gameId != null) result.gameId = gameId;
    if (gameVersion != null) result.gameVersion = gameVersion;
    if (loader != null) result.loader = loader;
    if (selected != null) result.selected = selected;
    if (installed != null) result.installed = installed;
    if (pendingInstall != null) result.pendingInstall = pendingInstall;
    if (accountId != null) result.accountId = accountId;
    if (java != null) result.java = java;
    if (launch != null) result.launch = launch;
    return result;
  }

  Instance._();

  factory Instance.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Instance()..mergeFromBuffer(data, registry);
  factory Instance.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Instance()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Instance',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Instance.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'id')
    ..aOS(2, _omitFieldNames ? '' : 'name')
    ..aOS(3, _omitFieldNames ? '' : 'gameId')
    ..aOS(4, _omitFieldNames ? '' : 'gameVersion')
    ..aOM<Loader>(5, _omitFieldNames ? '' : 'loader',
        subBuilder: Loader.$_createMessage)
    ..aOB(6, _omitFieldNames ? '' : 'selected')
    ..aOB(7, _omitFieldNames ? '' : 'installed')
    ..aOB(8, _omitFieldNames ? '' : 'pendingInstall')
    ..aOS(9, _omitFieldNames ? '' : 'accountId')
    ..aOM<JavaPolicy>(10, _omitFieldNames ? '' : 'java',
        subBuilder: JavaPolicy.$_createMessage)
    ..aOM<LaunchSettings>(11, _omitFieldNames ? '' : 'launch',
        subBuilder: LaunchSettings.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Instance clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Instance copyWith(void Function(Instance) updates) =>
      super.copyWith((message) => updates(message as Instance)) as Instance;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Instance() / Instance.new instead')
  static Instance create() => Instance._();
  static $pb.GeneratedMessage $_createMessage() => Instance._();
  @$core.override
  Instance createEmptyInstance() => Instance._();
  @$core.pragma('dart2js:noInline')
  static Instance getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Instance>(Instance.$_createMessage);
  static Instance? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get id => $_getSZ(0);
  @$pb.TagNumber(1)
  set id($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasId() => $_has(0);
  @$pb.TagNumber(1)
  void clearId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get name => $_getSZ(1);
  @$pb.TagNumber(2)
  set name($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasName() => $_has(1);
  @$pb.TagNumber(2)
  void clearName() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get gameId => $_getSZ(2);
  @$pb.TagNumber(3)
  set gameId($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasGameId() => $_has(2);
  @$pb.TagNumber(3)
  void clearGameId() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get gameVersion => $_getSZ(3);
  @$pb.TagNumber(4)
  set gameVersion($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasGameVersion() => $_has(3);
  @$pb.TagNumber(4)
  void clearGameVersion() => $_clearField(4);

  @$pb.TagNumber(5)
  Loader get loader => $_getN(4);
  @$pb.TagNumber(5)
  set loader(Loader value) => $_setField(5, value);
  @$pb.TagNumber(5)
  $core.bool hasLoader() => $_has(4);
  @$pb.TagNumber(5)
  void clearLoader() => $_clearField(5);
  @$pb.TagNumber(5)
  Loader ensureLoader() => $_ensure(4);

  @$pb.TagNumber(6)
  $core.bool get selected => $_getBF(5);
  @$pb.TagNumber(6)
  set selected($core.bool value) => $_setBool(5, value);
  @$pb.TagNumber(6)
  $core.bool hasSelected() => $_has(5);
  @$pb.TagNumber(6)
  void clearSelected() => $_clearField(6);

  @$pb.TagNumber(7)
  $core.bool get installed => $_getBF(6);
  @$pb.TagNumber(7)
  set installed($core.bool value) => $_setBool(6, value);
  @$pb.TagNumber(7)
  $core.bool hasInstalled() => $_has(6);
  @$pb.TagNumber(7)
  void clearInstalled() => $_clearField(7);

  @$pb.TagNumber(8)
  $core.bool get pendingInstall => $_getBF(7);
  @$pb.TagNumber(8)
  set pendingInstall($core.bool value) => $_setBool(7, value);
  @$pb.TagNumber(8)
  $core.bool hasPendingInstall() => $_has(7);
  @$pb.TagNumber(8)
  void clearPendingInstall() => $_clearField(8);

  @$pb.TagNumber(9)
  $core.String get accountId => $_getSZ(8);
  @$pb.TagNumber(9)
  set accountId($core.String value) => $_setString(8, value);
  @$pb.TagNumber(9)
  $core.bool hasAccountId() => $_has(8);
  @$pb.TagNumber(9)
  void clearAccountId() => $_clearField(9);

  @$pb.TagNumber(10)
  JavaPolicy get java => $_getN(9);
  @$pb.TagNumber(10)
  set java(JavaPolicy value) => $_setField(10, value);
  @$pb.TagNumber(10)
  $core.bool hasJava() => $_has(9);
  @$pb.TagNumber(10)
  void clearJava() => $_clearField(10);
  @$pb.TagNumber(10)
  JavaPolicy ensureJava() => $_ensure(9);

  @$pb.TagNumber(11)
  LaunchSettings get launch => $_getN(10);
  @$pb.TagNumber(11)
  set launch(LaunchSettings value) => $_setField(11, value);
  @$pb.TagNumber(11)
  $core.bool hasLaunch() => $_has(10);
  @$pb.TagNumber(11)
  void clearLaunch() => $_clearField(11);
  @$pb.TagNumber(11)
  LaunchSettings ensureLaunch() => $_ensure(10);
}

class JavaPolicy extends $pb.GeneratedMessage {
  factory JavaPolicy({
    $core.String? mode,
    $core.String? target,
    $core.int? requiredMajor,
  }) {
    final result = JavaPolicy._();
    if (mode != null) result.mode = mode;
    if (target != null) result.target = target;
    if (requiredMajor != null) result.requiredMajor = requiredMajor;
    return result;
  }

  JavaPolicy._();

  factory JavaPolicy.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      JavaPolicy()..mergeFromBuffer(data, registry);
  factory JavaPolicy.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      JavaPolicy()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'JavaPolicy',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: JavaPolicy.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'mode')
    ..aOS(2, _omitFieldNames ? '' : 'target')
    ..aI(3, _omitFieldNames ? '' : 'requiredMajor')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  JavaPolicy clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  JavaPolicy copyWith(void Function(JavaPolicy) updates) =>
      super.copyWith((message) => updates(message as JavaPolicy)) as JavaPolicy;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use JavaPolicy() / JavaPolicy.new instead')
  static JavaPolicy create() => JavaPolicy._();
  static $pb.GeneratedMessage $_createMessage() => JavaPolicy._();
  @$core.override
  JavaPolicy createEmptyInstance() => JavaPolicy._();
  @$core.pragma('dart2js:noInline')
  static JavaPolicy getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<JavaPolicy>(JavaPolicy.$_createMessage);
  static JavaPolicy? _defaultInstance;

  /// Automatic, Managed or Explicit, as the core names them.
  @$pb.TagNumber(1)
  $core.String get mode => $_getSZ(0);
  @$pb.TagNumber(1)
  set mode($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasMode() => $_has(0);
  @$pb.TagNumber(1)
  void clearMode() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get target => $_getSZ(1);
  @$pb.TagNumber(2)
  set target($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasTarget() => $_has(1);
  @$pb.TagNumber(2)
  void clearTarget() => $_clearField(2);

  /// Zero means the instance did not resolve a required major.
  @$pb.TagNumber(3)
  $core.int get requiredMajor => $_getIZ(2);
  @$pb.TagNumber(3)
  set requiredMajor($core.int value) => $_setSignedInt32(2, value);
  @$pb.TagNumber(3)
  $core.bool hasRequiredMajor() => $_has(2);
  @$pb.TagNumber(3)
  void clearRequiredMajor() => $_clearField(3);
}

class WindowSettings extends $pb.GeneratedMessage {
  factory WindowSettings({
    $core.int? width,
    $core.int? height,
    $core.bool? fullscreen,
  }) {
    final result = WindowSettings._();
    if (width != null) result.width = width;
    if (height != null) result.height = height;
    if (fullscreen != null) result.fullscreen = fullscreen;
    return result;
  }

  WindowSettings._();

  factory WindowSettings.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      WindowSettings()..mergeFromBuffer(data, registry);
  factory WindowSettings.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      WindowSettings()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'WindowSettings',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: WindowSettings.$_createMessage)
    ..aI(1, _omitFieldNames ? '' : 'width')
    ..aI(2, _omitFieldNames ? '' : 'height')
    ..aOB(3, _omitFieldNames ? '' : 'fullscreen')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  WindowSettings clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  WindowSettings copyWith(void Function(WindowSettings) updates) =>
      super.copyWith((message) => updates(message as WindowSettings))
          as WindowSettings;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use WindowSettings() / WindowSettings.new instead')
  static WindowSettings create() => WindowSettings._();
  static $pb.GeneratedMessage $_createMessage() => WindowSettings._();
  @$core.override
  WindowSettings createEmptyInstance() => WindowSettings._();
  @$core.pragma('dart2js:noInline')
  static WindowSettings getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<WindowSettings>(
          WindowSettings.$_createMessage);
  static WindowSettings? _defaultInstance;

  @$pb.TagNumber(1)
  $core.int get width => $_getIZ(0);
  @$pb.TagNumber(1)
  set width($core.int value) => $_setSignedInt32(0, value);
  @$pb.TagNumber(1)
  $core.bool hasWidth() => $_has(0);
  @$pb.TagNumber(1)
  void clearWidth() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.int get height => $_getIZ(1);
  @$pb.TagNumber(2)
  set height($core.int value) => $_setSignedInt32(1, value);
  @$pb.TagNumber(2)
  $core.bool hasHeight() => $_has(1);
  @$pb.TagNumber(2)
  void clearHeight() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.bool get fullscreen => $_getBF(2);
  @$pb.TagNumber(3)
  set fullscreen($core.bool value) => $_setBool(2, value);
  @$pb.TagNumber(3)
  $core.bool hasFullscreen() => $_has(2);
  @$pb.TagNumber(3)
  void clearFullscreen() => $_clearField(3);
}

class ServerSettings extends $pb.GeneratedMessage {
  factory ServerSettings({
    $core.String? address,
    $core.int? port,
  }) {
    final result = ServerSettings._();
    if (address != null) result.address = address;
    if (port != null) result.port = port;
    return result;
  }

  ServerSettings._();

  factory ServerSettings.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ServerSettings()..mergeFromBuffer(data, registry);
  factory ServerSettings.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ServerSettings()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'ServerSettings',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: ServerSettings.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'address')
    ..aI(2, _omitFieldNames ? '' : 'port')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ServerSettings clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ServerSettings copyWith(void Function(ServerSettings) updates) =>
      super.copyWith((message) => updates(message as ServerSettings))
          as ServerSettings;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use ServerSettings() / ServerSettings.new instead')
  static ServerSettings create() => ServerSettings._();
  static $pb.GeneratedMessage $_createMessage() => ServerSettings._();
  @$core.override
  ServerSettings createEmptyInstance() => ServerSettings._();
  @$core.pragma('dart2js:noInline')
  static ServerSettings getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<ServerSettings>(
          ServerSettings.$_createMessage);
  static ServerSettings? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get address => $_getSZ(0);
  @$pb.TagNumber(1)
  set address($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasAddress() => $_has(0);
  @$pb.TagNumber(1)
  void clearAddress() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.int get port => $_getIZ(1);
  @$pb.TagNumber(2)
  set port($core.int value) => $_setSignedInt32(1, value);
  @$pb.TagNumber(2)
  $core.bool hasPort() => $_has(1);
  @$pb.TagNumber(2)
  void clearPort() => $_clearField(2);
}

class LaunchSettings extends $pb.GeneratedMessage {
  factory LaunchSettings({
    $core.int? minimumMemoryMib,
    $core.int? maximumMemoryMib,
    WindowSettings? window,
    ServerSettings? server,
    $core.Iterable<$core.String>? extraJvmArguments,
    $core.Iterable<$core.MapEntry<$core.String, $core.String>>?
        environmentVariables,
    $core.String? preLaunchCommand,
    $core.String? postExitCommand,
  }) {
    final result = LaunchSettings._();
    if (minimumMemoryMib != null) result.minimumMemoryMib = minimumMemoryMib;
    if (maximumMemoryMib != null) result.maximumMemoryMib = maximumMemoryMib;
    if (window != null) result.window = window;
    if (server != null) result.server = server;
    if (extraJvmArguments != null)
      result.extraJvmArguments.addAll(extraJvmArguments);
    if (environmentVariables != null)
      result.environmentVariables.addEntries(environmentVariables);
    if (preLaunchCommand != null) result.preLaunchCommand = preLaunchCommand;
    if (postExitCommand != null) result.postExitCommand = postExitCommand;
    return result;
  }

  LaunchSettings._();

  factory LaunchSettings.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      LaunchSettings()..mergeFromBuffer(data, registry);
  factory LaunchSettings.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      LaunchSettings()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'LaunchSettings',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: LaunchSettings.$_createMessage)
    ..aI(1, _omitFieldNames ? '' : 'minimumMemoryMib')
    ..aI(2, _omitFieldNames ? '' : 'maximumMemoryMib')
    ..aOM<WindowSettings>(3, _omitFieldNames ? '' : 'window',
        subBuilder: WindowSettings.$_createMessage)
    ..aOM<ServerSettings>(4, _omitFieldNames ? '' : 'server',
        subBuilder: ServerSettings.$_createMessage)
    ..pPS(5, _omitFieldNames ? '' : 'extraJvmArguments')
    ..m<$core.String, $core.String>(
        6, _omitFieldNames ? '' : 'environmentVariables',
        entryClassName: 'LaunchSettings.EnvironmentVariablesEntry',
        keyFieldType: $pb.PbFieldType.OS,
        valueFieldType: $pb.PbFieldType.OS,
        packageName: const $pb.PackageName('relauncher.v1'))
    ..aOS(7, _omitFieldNames ? '' : 'preLaunchCommand')
    ..aOS(8, _omitFieldNames ? '' : 'postExitCommand')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  LaunchSettings clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  LaunchSettings copyWith(void Function(LaunchSettings) updates) =>
      super.copyWith((message) => updates(message as LaunchSettings))
          as LaunchSettings;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use LaunchSettings() / LaunchSettings.new instead')
  static LaunchSettings create() => LaunchSettings._();
  static $pb.GeneratedMessage $_createMessage() => LaunchSettings._();
  @$core.override
  LaunchSettings createEmptyInstance() => LaunchSettings._();
  @$core.pragma('dart2js:noInline')
  static LaunchSettings getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<LaunchSettings>(
          LaunchSettings.$_createMessage);
  static LaunchSettings? _defaultInstance;

  @$pb.TagNumber(1)
  $core.int get minimumMemoryMib => $_getIZ(0);
  @$pb.TagNumber(1)
  set minimumMemoryMib($core.int value) => $_setSignedInt32(0, value);
  @$pb.TagNumber(1)
  $core.bool hasMinimumMemoryMib() => $_has(0);
  @$pb.TagNumber(1)
  void clearMinimumMemoryMib() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.int get maximumMemoryMib => $_getIZ(1);
  @$pb.TagNumber(2)
  set maximumMemoryMib($core.int value) => $_setSignedInt32(1, value);
  @$pb.TagNumber(2)
  $core.bool hasMaximumMemoryMib() => $_has(1);
  @$pb.TagNumber(2)
  void clearMaximumMemoryMib() => $_clearField(2);

  @$pb.TagNumber(3)
  WindowSettings get window => $_getN(2);
  @$pb.TagNumber(3)
  set window(WindowSettings value) => $_setField(3, value);
  @$pb.TagNumber(3)
  $core.bool hasWindow() => $_has(2);
  @$pb.TagNumber(3)
  void clearWindow() => $_clearField(3);
  @$pb.TagNumber(3)
  WindowSettings ensureWindow() => $_ensure(2);

  @$pb.TagNumber(4)
  ServerSettings get server => $_getN(3);
  @$pb.TagNumber(4)
  set server(ServerSettings value) => $_setField(4, value);
  @$pb.TagNumber(4)
  $core.bool hasServer() => $_has(3);
  @$pb.TagNumber(4)
  void clearServer() => $_clearField(4);
  @$pb.TagNumber(4)
  ServerSettings ensureServer() => $_ensure(3);

  @$pb.TagNumber(5)
  $pb.PbList<$core.String> get extraJvmArguments => $_getList(4);

  @$pb.TagNumber(6)
  $pb.PbMap<$core.String, $core.String> get environmentVariables => $_getMap(5);

  @$pb.TagNumber(7)
  $core.String get preLaunchCommand => $_getSZ(6);
  @$pb.TagNumber(7)
  set preLaunchCommand($core.String value) => $_setString(6, value);
  @$pb.TagNumber(7)
  $core.bool hasPreLaunchCommand() => $_has(6);
  @$pb.TagNumber(7)
  void clearPreLaunchCommand() => $_clearField(7);

  @$pb.TagNumber(8)
  $core.String get postExitCommand => $_getSZ(7);
  @$pb.TagNumber(8)
  set postExitCommand($core.String value) => $_setString(7, value);
  @$pb.TagNumber(8)
  $core.bool hasPostExitCommand() => $_has(7);
  @$pb.TagNumber(8)
  void clearPostExitCommand() => $_clearField(8);
}

class Loader extends $pb.GeneratedMessage {
  factory Loader({
    $core.String? uid,
    $core.String? name,
    $core.String? version,
  }) {
    final result = Loader._();
    if (uid != null) result.uid = uid;
    if (name != null) result.name = name;
    if (version != null) result.version = version;
    return result;
  }

  Loader._();

  factory Loader.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Loader()..mergeFromBuffer(data, registry);
  factory Loader.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Loader()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Loader',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Loader.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'uid')
    ..aOS(2, _omitFieldNames ? '' : 'name')
    ..aOS(3, _omitFieldNames ? '' : 'version')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Loader clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Loader copyWith(void Function(Loader) updates) =>
      super.copyWith((message) => updates(message as Loader)) as Loader;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Loader() / Loader.new instead')
  static Loader create() => Loader._();
  static $pb.GeneratedMessage $_createMessage() => Loader._();
  @$core.override
  Loader createEmptyInstance() => Loader._();
  @$core.pragma('dart2js:noInline')
  static Loader getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Loader>(Loader.$_createMessage);
  static Loader? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get uid => $_getSZ(0);
  @$pb.TagNumber(1)
  set uid($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasUid() => $_has(0);
  @$pb.TagNumber(1)
  void clearUid() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get name => $_getSZ(1);
  @$pb.TagNumber(2)
  set name($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasName() => $_has(1);
  @$pb.TagNumber(2)
  void clearName() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get version => $_getSZ(2);
  @$pb.TagNumber(3)
  set version($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasVersion() => $_has(2);
  @$pb.TagNumber(3)
  void clearVersion() => $_clearField(3);
}

class InstallPlan extends $pb.GeneratedMessage {
  factory InstallPlan({
    $core.String? planId,
    $core.String? instanceId,
    $fixnum.Int64? networkBytes,
    $core.Iterable<Source>? sources,
    $core.Iterable<Stage>? stages,
  }) {
    final result = InstallPlan._();
    if (planId != null) result.planId = planId;
    if (instanceId != null) result.instanceId = instanceId;
    if (networkBytes != null) result.networkBytes = networkBytes;
    if (sources != null) result.sources.addAll(sources);
    if (stages != null) result.stages.addAll(stages);
    return result;
  }

  InstallPlan._();

  factory InstallPlan.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      InstallPlan()..mergeFromBuffer(data, registry);
  factory InstallPlan.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      InstallPlan()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'InstallPlan',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: InstallPlan.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'planId')
    ..aOS(2, _omitFieldNames ? '' : 'instanceId')
    ..aInt64(3, _omitFieldNames ? '' : 'networkBytes')
    ..pPM<Source>(4, _omitFieldNames ? '' : 'sources',
        subBuilder: Source.$_createMessage)
    ..pPM<Stage>(5, _omitFieldNames ? '' : 'stages',
        subBuilder: Stage.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  InstallPlan clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  InstallPlan copyWith(void Function(InstallPlan) updates) =>
      super.copyWith((message) => updates(message as InstallPlan))
          as InstallPlan;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use InstallPlan() / InstallPlan.new instead')
  static InstallPlan create() => InstallPlan._();
  static $pb.GeneratedMessage $_createMessage() => InstallPlan._();
  @$core.override
  InstallPlan createEmptyInstance() => InstallPlan._();
  @$core.pragma('dart2js:noInline')
  static InstallPlan getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<InstallPlan>(
          InstallPlan.$_createMessage);
  static InstallPlan? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get planId => $_getSZ(0);
  @$pb.TagNumber(1)
  set planId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasPlanId() => $_has(0);
  @$pb.TagNumber(1)
  void clearPlanId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get instanceId => $_getSZ(1);
  @$pb.TagNumber(2)
  set instanceId($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasInstanceId() => $_has(1);
  @$pb.TagNumber(2)
  void clearInstanceId() => $_clearField(2);

  @$pb.TagNumber(3)
  $fixnum.Int64 get networkBytes => $_getI64(2);
  @$pb.TagNumber(3)
  set networkBytes($fixnum.Int64 value) => $_setInt64(2, value);
  @$pb.TagNumber(3)
  $core.bool hasNetworkBytes() => $_has(2);
  @$pb.TagNumber(3)
  void clearNetworkBytes() => $_clearField(3);

  @$pb.TagNumber(4)
  $pb.PbList<Source> get sources => $_getList(3);

  @$pb.TagNumber(5)
  $pb.PbList<Stage> get stages => $_getList(4);
}

class Source extends $pb.GeneratedMessage {
  factory Source({
    $core.String? kind,
    $core.String? prefix,
    $core.String? purpose,
  }) {
    final result = Source._();
    if (kind != null) result.kind = kind;
    if (prefix != null) result.prefix = prefix;
    if (purpose != null) result.purpose = purpose;
    return result;
  }

  Source._();

  factory Source.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Source()..mergeFromBuffer(data, registry);
  factory Source.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Source()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Source',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Source.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'kind')
    ..aOS(2, _omitFieldNames ? '' : 'prefix')
    ..aOS(3, _omitFieldNames ? '' : 'purpose')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Source clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Source copyWith(void Function(Source) updates) =>
      super.copyWith((message) => updates(message as Source)) as Source;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Source() / Source.new instead')
  static Source create() => Source._();
  static $pb.GeneratedMessage $_createMessage() => Source._();
  @$core.override
  Source createEmptyInstance() => Source._();
  @$core.pragma('dart2js:noInline')
  static Source getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Source>(Source.$_createMessage);
  static Source? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get kind => $_getSZ(0);
  @$pb.TagNumber(1)
  set kind($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasKind() => $_has(0);
  @$pb.TagNumber(1)
  void clearKind() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get prefix => $_getSZ(1);
  @$pb.TagNumber(2)
  set prefix($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasPrefix() => $_has(1);
  @$pb.TagNumber(2)
  void clearPrefix() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get purpose => $_getSZ(2);
  @$pb.TagNumber(3)
  set purpose($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasPurpose() => $_has(2);
  @$pb.TagNumber(3)
  void clearPurpose() => $_clearField(3);
}

class Stage extends $pb.GeneratedMessage {
  factory Stage({
    $core.int? stage,
    $core.int? steps,
    $fixnum.Int64? payloadBytes,
    $core.bool? irreversible,
    $core.String? consent,
    $core.Iterable<$core.String>? refusalCodes,
  }) {
    final result = Stage._();
    if (stage != null) result.stage = stage;
    if (steps != null) result.steps = steps;
    if (payloadBytes != null) result.payloadBytes = payloadBytes;
    if (irreversible != null) result.irreversible = irreversible;
    if (consent != null) result.consent = consent;
    if (refusalCodes != null) result.refusalCodes.addAll(refusalCodes);
    return result;
  }

  Stage._();

  factory Stage.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Stage()..mergeFromBuffer(data, registry);
  factory Stage.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Stage()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Stage',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Stage.$_createMessage)
    ..aI(1, _omitFieldNames ? '' : 'stage')
    ..aI(2, _omitFieldNames ? '' : 'steps')
    ..aInt64(3, _omitFieldNames ? '' : 'payloadBytes')
    ..aOB(4, _omitFieldNames ? '' : 'irreversible')
    ..aOS(5, _omitFieldNames ? '' : 'consent')
    ..pPS(6, _omitFieldNames ? '' : 'refusalCodes')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Stage clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Stage copyWith(void Function(Stage) updates) =>
      super.copyWith((message) => updates(message as Stage)) as Stage;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Stage() / Stage.new instead')
  static Stage create() => Stage._();
  static $pb.GeneratedMessage $_createMessage() => Stage._();
  @$core.override
  Stage createEmptyInstance() => Stage._();
  @$core.pragma('dart2js:noInline')
  static Stage getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Stage>(Stage.$_createMessage);
  static Stage? _defaultInstance;

  @$pb.TagNumber(1)
  $core.int get stage => $_getIZ(0);
  @$pb.TagNumber(1)
  set stage($core.int value) => $_setSignedInt32(0, value);
  @$pb.TagNumber(1)
  $core.bool hasStage() => $_has(0);
  @$pb.TagNumber(1)
  void clearStage() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.int get steps => $_getIZ(1);
  @$pb.TagNumber(2)
  set steps($core.int value) => $_setSignedInt32(1, value);
  @$pb.TagNumber(2)
  $core.bool hasSteps() => $_has(1);
  @$pb.TagNumber(2)
  void clearSteps() => $_clearField(2);

  @$pb.TagNumber(3)
  $fixnum.Int64 get payloadBytes => $_getI64(2);
  @$pb.TagNumber(3)
  set payloadBytes($fixnum.Int64 value) => $_setInt64(2, value);
  @$pb.TagNumber(3)
  $core.bool hasPayloadBytes() => $_has(2);
  @$pb.TagNumber(3)
  void clearPayloadBytes() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.bool get irreversible => $_getBF(3);
  @$pb.TagNumber(4)
  set irreversible($core.bool value) => $_setBool(3, value);
  @$pb.TagNumber(4)
  $core.bool hasIrreversible() => $_has(3);
  @$pb.TagNumber(4)
  void clearIrreversible() => $_clearField(4);

  @$pb.TagNumber(5)
  $core.String get consent => $_getSZ(4);
  @$pb.TagNumber(5)
  set consent($core.String value) => $_setString(4, value);
  @$pb.TagNumber(5)
  $core.bool hasConsent() => $_has(4);
  @$pb.TagNumber(5)
  void clearConsent() => $_clearField(5);

  @$pb.TagNumber(6)
  $pb.PbList<$core.String> get refusalCodes => $_getList(5);
}

class StartOperationResponse extends $pb.GeneratedMessage {
  factory StartOperationResponse({
    $core.String? operationId,
  }) {
    final result = StartOperationResponse._();
    if (operationId != null) result.operationId = operationId;
    return result;
  }

  StartOperationResponse._();

  factory StartOperationResponse.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      StartOperationResponse()..mergeFromBuffer(data, registry);
  factory StartOperationResponse.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      StartOperationResponse()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'StartOperationResponse',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: StartOperationResponse.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'operationId')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  StartOperationResponse clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  StartOperationResponse copyWith(
          void Function(StartOperationResponse) updates) =>
      super.copyWith((message) => updates(message as StartOperationResponse))
          as StartOperationResponse;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use StartOperationResponse() / StartOperationResponse.new instead')
  static StartOperationResponse create() => StartOperationResponse._();
  static $pb.GeneratedMessage $_createMessage() => StartOperationResponse._();
  @$core.override
  StartOperationResponse createEmptyInstance() => StartOperationResponse._();
  @$core.pragma('dart2js:noInline')
  static StartOperationResponse getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<StartOperationResponse>(
          StartOperationResponse.$_createMessage);
  static StartOperationResponse? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get operationId => $_getSZ(0);
  @$pb.TagNumber(1)
  set operationId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasOperationId() => $_has(0);
  @$pb.TagNumber(1)
  void clearOperationId() => $_clearField(1);
}

enum Event_Kind { progress, log, prompt, finished, command, notSet }

class Event extends $pb.GeneratedMessage {
  factory Event({
    $core.String? operationId,
    $fixnum.Int64? sequence,
    $fixnum.Int64? occurredAtMs,
    Progress? progress,
    LogLine? log,
    PromptRequest? prompt,
    OperationFinished? finished,
    CommandResult? command,
  }) {
    final result = Event._();
    if (operationId != null) result.operationId = operationId;
    if (sequence != null) result.sequence = sequence;
    if (occurredAtMs != null) result.occurredAtMs = occurredAtMs;
    if (progress != null) result.progress = progress;
    if (log != null) result.log = log;
    if (prompt != null) result.prompt = prompt;
    if (finished != null) result.finished = finished;
    if (command != null) result.command = command;
    return result;
  }

  Event._();

  factory Event.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Event()..mergeFromBuffer(data, registry);
  factory Event.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Event()..mergeFromJson(json, registry);

  static const $core.Map<$core.int, Event_Kind> _Event_KindByTag = {
    10: Event_Kind.progress,
    11: Event_Kind.log,
    12: Event_Kind.prompt,
    13: Event_Kind.finished,
    14: Event_Kind.command,
    0: Event_Kind.notSet
  };
  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Event',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Event.$_createMessage)
    ..oo(0, [10, 11, 12, 13, 14])
    ..aOS(1, _omitFieldNames ? '' : 'operationId')
    ..aInt64(2, _omitFieldNames ? '' : 'sequence')
    ..aInt64(3, _omitFieldNames ? '' : 'occurredAtMs')
    ..aOM<Progress>(10, _omitFieldNames ? '' : 'progress',
        subBuilder: Progress.$_createMessage)
    ..aOM<LogLine>(11, _omitFieldNames ? '' : 'log',
        subBuilder: LogLine.$_createMessage)
    ..aOM<PromptRequest>(12, _omitFieldNames ? '' : 'prompt',
        subBuilder: PromptRequest.$_createMessage)
    ..aOM<OperationFinished>(13, _omitFieldNames ? '' : 'finished',
        subBuilder: OperationFinished.$_createMessage)
    ..aOM<CommandResult>(14, _omitFieldNames ? '' : 'command',
        subBuilder: CommandResult.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Event clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Event copyWith(void Function(Event) updates) =>
      super.copyWith((message) => updates(message as Event)) as Event;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Event() / Event.new instead')
  static Event create() => Event._();
  static $pb.GeneratedMessage $_createMessage() => Event._();
  @$core.override
  Event createEmptyInstance() => Event._();
  @$core.pragma('dart2js:noInline')
  static Event getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Event>(Event.$_createMessage);
  static Event? _defaultInstance;

  @$pb.TagNumber(10)
  @$pb.TagNumber(11)
  @$pb.TagNumber(12)
  @$pb.TagNumber(13)
  @$pb.TagNumber(14)
  Event_Kind whichKind() => _Event_KindByTag[$_whichOneof(0)]!;
  @$pb.TagNumber(10)
  @$pb.TagNumber(11)
  @$pb.TagNumber(12)
  @$pb.TagNumber(13)
  @$pb.TagNumber(14)
  void clearKind() => $_clearField($_whichOneof(0));

  @$pb.TagNumber(1)
  $core.String get operationId => $_getSZ(0);
  @$pb.TagNumber(1)
  set operationId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasOperationId() => $_has(0);
  @$pb.TagNumber(1)
  void clearOperationId() => $_clearField(1);

  @$pb.TagNumber(2)
  $fixnum.Int64 get sequence => $_getI64(1);
  @$pb.TagNumber(2)
  set sequence($fixnum.Int64 value) => $_setInt64(1, value);
  @$pb.TagNumber(2)
  $core.bool hasSequence() => $_has(1);
  @$pb.TagNumber(2)
  void clearSequence() => $_clearField(2);

  @$pb.TagNumber(3)
  $fixnum.Int64 get occurredAtMs => $_getI64(2);
  @$pb.TagNumber(3)
  set occurredAtMs($fixnum.Int64 value) => $_setInt64(2, value);
  @$pb.TagNumber(3)
  $core.bool hasOccurredAtMs() => $_has(2);
  @$pb.TagNumber(3)
  void clearOccurredAtMs() => $_clearField(3);

  @$pb.TagNumber(10)
  Progress get progress => $_getN(3);
  @$pb.TagNumber(10)
  set progress(Progress value) => $_setField(10, value);
  @$pb.TagNumber(10)
  $core.bool hasProgress() => $_has(3);
  @$pb.TagNumber(10)
  void clearProgress() => $_clearField(10);
  @$pb.TagNumber(10)
  Progress ensureProgress() => $_ensure(3);

  @$pb.TagNumber(11)
  LogLine get log => $_getN(4);
  @$pb.TagNumber(11)
  set log(LogLine value) => $_setField(11, value);
  @$pb.TagNumber(11)
  $core.bool hasLog() => $_has(4);
  @$pb.TagNumber(11)
  void clearLog() => $_clearField(11);
  @$pb.TagNumber(11)
  LogLine ensureLog() => $_ensure(4);

  @$pb.TagNumber(12)
  PromptRequest get prompt => $_getN(5);
  @$pb.TagNumber(12)
  set prompt(PromptRequest value) => $_setField(12, value);
  @$pb.TagNumber(12)
  $core.bool hasPrompt() => $_has(5);
  @$pb.TagNumber(12)
  void clearPrompt() => $_clearField(12);
  @$pb.TagNumber(12)
  PromptRequest ensurePrompt() => $_ensure(5);

  @$pb.TagNumber(13)
  OperationFinished get finished => $_getN(6);
  @$pb.TagNumber(13)
  set finished(OperationFinished value) => $_setField(13, value);
  @$pb.TagNumber(13)
  $core.bool hasFinished() => $_has(6);
  @$pb.TagNumber(13)
  void clearFinished() => $_clearField(13);
  @$pb.TagNumber(13)
  OperationFinished ensureFinished() => $_ensure(6);

  /// The parsed terminal result of a StartCommand invocation. It precedes the
  /// Finished event so a surface can retain the fields and typed payload.
  @$pb.TagNumber(14)
  CommandResult get command => $_getN(7);
  @$pb.TagNumber(14)
  set command(CommandResult value) => $_setField(14, value);
  @$pb.TagNumber(14)
  $core.bool hasCommand() => $_has(7);
  @$pb.TagNumber(14)
  void clearCommand() => $_clearField(14);
  @$pb.TagNumber(14)
  CommandResult ensureCommand() => $_ensure(7);
}

class Progress extends $pb.GeneratedMessage {
  factory Progress({
    $core.String? stageKey,
    $core.String? stage,
    $core.double? fraction,
    $fixnum.Int64? completedFiles,
    $fixnum.Int64? totalFiles,
    $fixnum.Int64? completedBytes,
    $fixnum.Int64? totalBytes,
    $core.String? currentItem,
  }) {
    final result = Progress._();
    if (stageKey != null) result.stageKey = stageKey;
    if (stage != null) result.stage = stage;
    if (fraction != null) result.fraction = fraction;
    if (completedFiles != null) result.completedFiles = completedFiles;
    if (totalFiles != null) result.totalFiles = totalFiles;
    if (completedBytes != null) result.completedBytes = completedBytes;
    if (totalBytes != null) result.totalBytes = totalBytes;
    if (currentItem != null) result.currentItem = currentItem;
    return result;
  }

  Progress._();

  factory Progress.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Progress()..mergeFromBuffer(data, registry);
  factory Progress.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Progress()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Progress',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Progress.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'stageKey')
    ..aOS(2, _omitFieldNames ? '' : 'stage')
    ..aD(3, _omitFieldNames ? '' : 'fraction')
    ..aInt64(4, _omitFieldNames ? '' : 'completedFiles')
    ..aInt64(5, _omitFieldNames ? '' : 'totalFiles')
    ..aInt64(6, _omitFieldNames ? '' : 'completedBytes')
    ..aInt64(7, _omitFieldNames ? '' : 'totalBytes')
    ..aOS(8, _omitFieldNames ? '' : 'currentItem')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Progress clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Progress copyWith(void Function(Progress) updates) =>
      super.copyWith((message) => updates(message as Progress)) as Progress;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Progress() / Progress.new instead')
  static Progress create() => Progress._();
  static $pb.GeneratedMessage $_createMessage() => Progress._();
  @$core.override
  Progress createEmptyInstance() => Progress._();
  @$core.pragma('dart2js:noInline')
  static Progress getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Progress>(Progress.$_createMessage);
  static Progress? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get stageKey => $_getSZ(0);
  @$pb.TagNumber(1)
  set stageKey($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasStageKey() => $_has(0);
  @$pb.TagNumber(1)
  void clearStageKey() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get stage => $_getSZ(1);
  @$pb.TagNumber(2)
  set stage($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasStage() => $_has(1);
  @$pb.TagNumber(2)
  void clearStage() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.double get fraction => $_getN(2);
  @$pb.TagNumber(3)
  set fraction($core.double value) => $_setDouble(2, value);
  @$pb.TagNumber(3)
  $core.bool hasFraction() => $_has(2);
  @$pb.TagNumber(3)
  void clearFraction() => $_clearField(3);

  @$pb.TagNumber(4)
  $fixnum.Int64 get completedFiles => $_getI64(3);
  @$pb.TagNumber(4)
  set completedFiles($fixnum.Int64 value) => $_setInt64(3, value);
  @$pb.TagNumber(4)
  $core.bool hasCompletedFiles() => $_has(3);
  @$pb.TagNumber(4)
  void clearCompletedFiles() => $_clearField(4);

  @$pb.TagNumber(5)
  $fixnum.Int64 get totalFiles => $_getI64(4);
  @$pb.TagNumber(5)
  set totalFiles($fixnum.Int64 value) => $_setInt64(4, value);
  @$pb.TagNumber(5)
  $core.bool hasTotalFiles() => $_has(4);
  @$pb.TagNumber(5)
  void clearTotalFiles() => $_clearField(5);

  @$pb.TagNumber(6)
  $fixnum.Int64 get completedBytes => $_getI64(5);
  @$pb.TagNumber(6)
  set completedBytes($fixnum.Int64 value) => $_setInt64(5, value);
  @$pb.TagNumber(6)
  $core.bool hasCompletedBytes() => $_has(5);
  @$pb.TagNumber(6)
  void clearCompletedBytes() => $_clearField(6);

  @$pb.TagNumber(7)
  $fixnum.Int64 get totalBytes => $_getI64(6);
  @$pb.TagNumber(7)
  set totalBytes($fixnum.Int64 value) => $_setInt64(6, value);
  @$pb.TagNumber(7)
  $core.bool hasTotalBytes() => $_has(6);
  @$pb.TagNumber(7)
  void clearTotalBytes() => $_clearField(7);

  @$pb.TagNumber(8)
  $core.String get currentItem => $_getSZ(7);
  @$pb.TagNumber(8)
  set currentItem($core.String value) => $_setString(7, value);
  @$pb.TagNumber(8)
  $core.bool hasCurrentItem() => $_has(7);
  @$pb.TagNumber(8)
  void clearCurrentItem() => $_clearField(8);
}

class LogLine extends $pb.GeneratedMessage {
  factory LogLine({
    $core.String? level,
    $core.String? message,
  }) {
    final result = LogLine._();
    if (level != null) result.level = level;
    if (message != null) result.message = message;
    return result;
  }

  LogLine._();

  factory LogLine.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      LogLine()..mergeFromBuffer(data, registry);
  factory LogLine.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      LogLine()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'LogLine',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: LogLine.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'level')
    ..aOS(2, _omitFieldNames ? '' : 'message')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  LogLine clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  LogLine copyWith(void Function(LogLine) updates) =>
      super.copyWith((message) => updates(message as LogLine)) as LogLine;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use LogLine() / LogLine.new instead')
  static LogLine create() => LogLine._();
  static $pb.GeneratedMessage $_createMessage() => LogLine._();
  @$core.override
  LogLine createEmptyInstance() => LogLine._();
  @$core.pragma('dart2js:noInline')
  static LogLine getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<LogLine>(LogLine.$_createMessage);
  static LogLine? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get level => $_getSZ(0);
  @$pb.TagNumber(1)
  set level($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasLevel() => $_has(0);
  @$pb.TagNumber(1)
  void clearLevel() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get message => $_getSZ(1);
  @$pb.TagNumber(2)
  set message($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasMessage() => $_has(1);
  @$pb.TagNumber(2)
  void clearMessage() => $_clearField(2);
}

class PromptRequest extends $pb.GeneratedMessage {
  factory PromptRequest({
    $core.String? promptId,
    $core.String? kind,
    $core.String? question,
    $core.Iterable<$core.String>? options,
    $core.String? defaultValue,
  }) {
    final result = PromptRequest._();
    if (promptId != null) result.promptId = promptId;
    if (kind != null) result.kind = kind;
    if (question != null) result.question = question;
    if (options != null) result.options.addAll(options);
    if (defaultValue != null) result.defaultValue = defaultValue;
    return result;
  }

  PromptRequest._();

  factory PromptRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      PromptRequest()..mergeFromBuffer(data, registry);
  factory PromptRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      PromptRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'PromptRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: PromptRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'promptId')
    ..aOS(2, _omitFieldNames ? '' : 'kind')
    ..aOS(3, _omitFieldNames ? '' : 'question')
    ..pPS(4, _omitFieldNames ? '' : 'options')
    ..aOS(5, _omitFieldNames ? '' : 'defaultValue')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  PromptRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  PromptRequest copyWith(void Function(PromptRequest) updates) =>
      super.copyWith((message) => updates(message as PromptRequest))
          as PromptRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use PromptRequest() / PromptRequest.new instead')
  static PromptRequest create() => PromptRequest._();
  static $pb.GeneratedMessage $_createMessage() => PromptRequest._();
  @$core.override
  PromptRequest createEmptyInstance() => PromptRequest._();
  @$core.pragma('dart2js:noInline')
  static PromptRequest getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<PromptRequest>(
          PromptRequest.$_createMessage);
  static PromptRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get promptId => $_getSZ(0);
  @$pb.TagNumber(1)
  set promptId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasPromptId() => $_has(0);
  @$pb.TagNumber(1)
  void clearPromptId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get kind => $_getSZ(1);
  @$pb.TagNumber(2)
  set kind($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasKind() => $_has(1);
  @$pb.TagNumber(2)
  void clearKind() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get question => $_getSZ(2);
  @$pb.TagNumber(3)
  set question($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasQuestion() => $_has(2);
  @$pb.TagNumber(3)
  void clearQuestion() => $_clearField(3);

  @$pb.TagNumber(4)
  $pb.PbList<$core.String> get options => $_getList(3);

  @$pb.TagNumber(5)
  $core.String get defaultValue => $_getSZ(4);
  @$pb.TagNumber(5)
  set defaultValue($core.String value) => $_setString(4, value);
  @$pb.TagNumber(5)
  $core.bool hasDefaultValue() => $_has(4);
  @$pb.TagNumber(5)
  void clearDefaultValue() => $_clearField(5);
}

class OperationFinished extends $pb.GeneratedMessage {
  factory OperationFinished({
    $core.String? status,
    $core.String? error,
    $fixnum.Int64? exitCode,
  }) {
    final result = OperationFinished._();
    if (status != null) result.status = status;
    if (error != null) result.error = error;
    if (exitCode != null) result.exitCode = exitCode;
    return result;
  }

  OperationFinished._();

  factory OperationFinished.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      OperationFinished()..mergeFromBuffer(data, registry);
  factory OperationFinished.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      OperationFinished()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'OperationFinished',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: OperationFinished.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'status')
    ..aOS(2, _omitFieldNames ? '' : 'error')
    ..aInt64(3, _omitFieldNames ? '' : 'exitCode')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  OperationFinished clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  OperationFinished copyWith(void Function(OperationFinished) updates) =>
      super.copyWith((message) => updates(message as OperationFinished))
          as OperationFinished;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use OperationFinished() / OperationFinished.new instead')
  static OperationFinished create() => OperationFinished._();
  static $pb.GeneratedMessage $_createMessage() => OperationFinished._();
  @$core.override
  OperationFinished createEmptyInstance() => OperationFinished._();
  @$core.pragma('dart2js:noInline')
  static OperationFinished getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<OperationFinished>(
          OperationFinished.$_createMessage);
  static OperationFinished? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get status => $_getSZ(0);
  @$pb.TagNumber(1)
  set status($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasStatus() => $_has(0);
  @$pb.TagNumber(1)
  void clearStatus() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get error => $_getSZ(1);
  @$pb.TagNumber(2)
  set error($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasError() => $_has(1);
  @$pb.TagNumber(2)
  void clearError() => $_clearField(2);

  @$pb.TagNumber(3)
  $fixnum.Int64 get exitCode => $_getI64(2);
  @$pb.TagNumber(3)
  set exitCode($fixnum.Int64 value) => $_setInt64(2, value);
  @$pb.TagNumber(3)
  $core.bool hasExitCode() => $_has(2);
  @$pb.TagNumber(3)
  void clearExitCode() => $_clearField(3);
}

const $core.bool _omitFieldNames =
    $core.bool.fromEnvironment('protobuf.omit_field_names');
const $core.bool _omitMessageNames =
    $core.bool.fromEnvironment('protobuf.omit_message_names');
