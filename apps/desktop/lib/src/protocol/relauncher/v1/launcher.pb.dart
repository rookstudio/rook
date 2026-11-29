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
/// protocol. payload_type names the payload's contract and schema_version states
/// which version of that contract the JSON follows; both are empty/zero when the
/// command declares no typed payload. diagnostics carries the machine-readable
/// failure details behind a non-empty error.
class CommandResult extends $pb.GeneratedMessage {
  factory CommandResult({
    $core.bool? succeeded,
    $core.Iterable<CommandField>? fields,
    $core.String? payloadJson,
    $core.String? dataJson,
    $core.String? error,
    $core.int? exitCode,
    $core.String? payloadType,
    $core.int? schemaVersion,
    $core.Iterable<Diagnostic>? diagnostics,
  }) {
    final result = CommandResult._();
    if (succeeded != null) result.succeeded = succeeded;
    if (fields != null) result.fields.addAll(fields);
    if (payloadJson != null) result.payloadJson = payloadJson;
    if (dataJson != null) result.dataJson = dataJson;
    if (error != null) result.error = error;
    if (exitCode != null) result.exitCode = exitCode;
    if (payloadType != null) result.payloadType = payloadType;
    if (schemaVersion != null) result.schemaVersion = schemaVersion;
    if (diagnostics != null) result.diagnostics.addAll(diagnostics);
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
    ..aOS(7, _omitFieldNames ? '' : 'payloadType')
    ..aI(8, _omitFieldNames ? '' : 'schemaVersion')
    ..pPM<Diagnostic>(9, _omitFieldNames ? '' : 'diagnostics',
        subBuilder: Diagnostic.$_createMessage)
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

  @$pb.TagNumber(7)
  $core.String get payloadType => $_getSZ(6);
  @$pb.TagNumber(7)
  set payloadType($core.String value) => $_setString(6, value);
  @$pb.TagNumber(7)
  $core.bool hasPayloadType() => $_has(6);
  @$pb.TagNumber(7)
  void clearPayloadType() => $_clearField(7);

  @$pb.TagNumber(8)
  $core.int get schemaVersion => $_getIZ(7);
  @$pb.TagNumber(8)
  set schemaVersion($core.int value) => $_setSignedInt32(7, value);
  @$pb.TagNumber(8)
  $core.bool hasSchemaVersion() => $_has(7);
  @$pb.TagNumber(8)
  void clearSchemaVersion() => $_clearField(8);

  @$pb.TagNumber(9)
  $pb.PbList<Diagnostic> get diagnostics => $_getList(8);
}

/// One machine-readable failure detail. code is stable and branchable; hint and
/// next are optional recovery actions. next is an argv without the executable.
class Diagnostic extends $pb.GeneratedMessage {
  factory Diagnostic({
    $core.String? code,
    $core.String? severity,
    $core.String? message,
    $core.String? hint,
    $core.Iterable<$core.String>? next,
  }) {
    final result = Diagnostic._();
    if (code != null) result.code = code;
    if (severity != null) result.severity = severity;
    if (message != null) result.message = message;
    if (hint != null) result.hint = hint;
    if (next != null) result.next.addAll(next);
    return result;
  }

  Diagnostic._();

  factory Diagnostic.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Diagnostic()..mergeFromBuffer(data, registry);
  factory Diagnostic.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      Diagnostic()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Diagnostic',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Diagnostic.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'code')
    ..aOS(2, _omitFieldNames ? '' : 'severity')
    ..aOS(3, _omitFieldNames ? '' : 'message')
    ..aOS(4, _omitFieldNames ? '' : 'hint')
    ..pPS(5, _omitFieldNames ? '' : 'next')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Diagnostic clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  Diagnostic copyWith(void Function(Diagnostic) updates) =>
      super.copyWith((message) => updates(message as Diagnostic)) as Diagnostic;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use Diagnostic() / Diagnostic.new instead')
  static Diagnostic create() => Diagnostic._();
  static $pb.GeneratedMessage $_createMessage() => Diagnostic._();
  @$core.override
  Diagnostic createEmptyInstance() => Diagnostic._();
  @$core.pragma('dart2js:noInline')
  static Diagnostic getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<Diagnostic>(Diagnostic.$_createMessage);
  static Diagnostic? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get code => $_getSZ(0);
  @$pb.TagNumber(1)
  set code($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasCode() => $_has(0);
  @$pb.TagNumber(1)
  void clearCode() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get severity => $_getSZ(1);
  @$pb.TagNumber(2)
  set severity($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasSeverity() => $_has(1);
  @$pb.TagNumber(2)
  void clearSeverity() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get message => $_getSZ(2);
  @$pb.TagNumber(3)
  set message($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasMessage() => $_has(2);
  @$pb.TagNumber(3)
  void clearMessage() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get hint => $_getSZ(3);
  @$pb.TagNumber(4)
  set hint($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasHint() => $_has(3);
  @$pb.TagNumber(4)
  void clearHint() => $_clearField(4);

  @$pb.TagNumber(5)
  $pb.PbList<$core.String> get next => $_getList(4);
}

class ListOperationsRequest extends $pb.GeneratedMessage {
  factory ListOperationsRequest() => ListOperationsRequest._();

  ListOperationsRequest._();

  factory ListOperationsRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ListOperationsRequest()..mergeFromBuffer(data, registry);
  factory ListOperationsRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      ListOperationsRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'ListOperationsRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: ListOperationsRequest.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ListOperationsRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  ListOperationsRequest copyWith(
          void Function(ListOperationsRequest) updates) =>
      super.copyWith((message) => updates(message as ListOperationsRequest))
          as ListOperationsRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use ListOperationsRequest() / ListOperationsRequest.new instead')
  static ListOperationsRequest create() => ListOperationsRequest._();
  static $pb.GeneratedMessage $_createMessage() => ListOperationsRequest._();
  @$core.override
  ListOperationsRequest createEmptyInstance() => ListOperationsRequest._();
  @$core.pragma('dart2js:noInline')
  static ListOperationsRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<ListOperationsRequest>(
          ListOperationsRequest.$_createMessage);
  static ListOperationsRequest? _defaultInstance;
}

/// One streamed command the daemon retains. finished_at_ms is zero while the
/// operation is still running.
class OperationSummary extends $pb.GeneratedMessage {
  factory OperationSummary({
    $core.String? operationId,
    $core.String? label,
    $core.String? status,
    $fixnum.Int64? startedAtMs,
    $fixnum.Int64? finishedAtMs,
    $fixnum.Int64? lastSequence,
  }) {
    final result = OperationSummary._();
    if (operationId != null) result.operationId = operationId;
    if (label != null) result.label = label;
    if (status != null) result.status = status;
    if (startedAtMs != null) result.startedAtMs = startedAtMs;
    if (finishedAtMs != null) result.finishedAtMs = finishedAtMs;
    if (lastSequence != null) result.lastSequence = lastSequence;
    return result;
  }

  OperationSummary._();

  factory OperationSummary.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      OperationSummary()..mergeFromBuffer(data, registry);
  factory OperationSummary.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      OperationSummary()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'OperationSummary',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: OperationSummary.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'operationId')
    ..aOS(2, _omitFieldNames ? '' : 'label')
    ..aOS(3, _omitFieldNames ? '' : 'status')
    ..aInt64(4, _omitFieldNames ? '' : 'startedAtMs')
    ..aInt64(5, _omitFieldNames ? '' : 'finishedAtMs')
    ..aInt64(6, _omitFieldNames ? '' : 'lastSequence')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  OperationSummary clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  OperationSummary copyWith(void Function(OperationSummary) updates) =>
      super.copyWith((message) => updates(message as OperationSummary))
          as OperationSummary;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use OperationSummary() / OperationSummary.new instead')
  static OperationSummary create() => OperationSummary._();
  static $pb.GeneratedMessage $_createMessage() => OperationSummary._();
  @$core.override
  OperationSummary createEmptyInstance() => OperationSummary._();
  @$core.pragma('dart2js:noInline')
  static OperationSummary getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<OperationSummary>(
          OperationSummary.$_createMessage);
  static OperationSummary? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get operationId => $_getSZ(0);
  @$pb.TagNumber(1)
  set operationId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasOperationId() => $_has(0);
  @$pb.TagNumber(1)
  void clearOperationId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get label => $_getSZ(1);
  @$pb.TagNumber(2)
  set label($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasLabel() => $_has(1);
  @$pb.TagNumber(2)
  void clearLabel() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get status => $_getSZ(2);
  @$pb.TagNumber(3)
  set status($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasStatus() => $_has(2);
  @$pb.TagNumber(3)
  void clearStatus() => $_clearField(3);

  @$pb.TagNumber(4)
  $fixnum.Int64 get startedAtMs => $_getI64(3);
  @$pb.TagNumber(4)
  set startedAtMs($fixnum.Int64 value) => $_setInt64(3, value);
  @$pb.TagNumber(4)
  $core.bool hasStartedAtMs() => $_has(3);
  @$pb.TagNumber(4)
  void clearStartedAtMs() => $_clearField(4);

  @$pb.TagNumber(5)
  $fixnum.Int64 get finishedAtMs => $_getI64(4);
  @$pb.TagNumber(5)
  set finishedAtMs($fixnum.Int64 value) => $_setInt64(4, value);
  @$pb.TagNumber(5)
  $core.bool hasFinishedAtMs() => $_has(4);
  @$pb.TagNumber(5)
  void clearFinishedAtMs() => $_clearField(5);

  @$pb.TagNumber(6)
  $fixnum.Int64 get lastSequence => $_getI64(5);
  @$pb.TagNumber(6)
  set lastSequence($fixnum.Int64 value) => $_setInt64(5, value);
  @$pb.TagNumber(6)
  $core.bool hasLastSequence() => $_has(5);
  @$pb.TagNumber(6)
  void clearLastSequence() => $_clearField(6);
}

class OperationList extends $pb.GeneratedMessage {
  factory OperationList({
    $core.Iterable<OperationSummary>? operations,
  }) {
    final result = OperationList._();
    if (operations != null) result.operations.addAll(operations);
    return result;
  }

  OperationList._();

  factory OperationList.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      OperationList()..mergeFromBuffer(data, registry);
  factory OperationList.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      OperationList()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'OperationList',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: OperationList.$_createMessage)
    ..pPM<OperationSummary>(1, _omitFieldNames ? '' : 'operations',
        subBuilder: OperationSummary.$_createMessage)
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  OperationList clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  OperationList copyWith(void Function(OperationList) updates) =>
      super.copyWith((message) => updates(message as OperationList))
          as OperationList;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated('Use OperationList() / OperationList.new instead')
  static OperationList create() => OperationList._();
  static $pb.GeneratedMessage $_createMessage() => OperationList._();
  @$core.override
  OperationList createEmptyInstance() => OperationList._();
  @$core.pragma('dart2js:noInline')
  static OperationList getDefault() =>
      _defaultInstance ??= $pb.GeneratedMessage.$_defaultFor<OperationList>(
          OperationList.$_createMessage);
  static OperationList? _defaultInstance;

  @$pb.TagNumber(1)
  $pb.PbList<OperationSummary> get operations => $_getList(0);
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

class AnswerPromptRequest extends $pb.GeneratedMessage {
  factory AnswerPromptRequest({
    $core.String? operationId,
    $core.String? promptId,
    $core.bool? confirmed,
    $core.String? text,
    $core.int? selectedIndex,
    $core.bool? hasSelection,
  }) {
    final result = AnswerPromptRequest._();
    if (operationId != null) result.operationId = operationId;
    if (promptId != null) result.promptId = promptId;
    if (confirmed != null) result.confirmed = confirmed;
    if (text != null) result.text = text;
    if (selectedIndex != null) result.selectedIndex = selectedIndex;
    if (hasSelection != null) result.hasSelection = hasSelection;
    return result;
  }

  AnswerPromptRequest._();

  factory AnswerPromptRequest.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      AnswerPromptRequest()..mergeFromBuffer(data, registry);
  factory AnswerPromptRequest.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      AnswerPromptRequest()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'AnswerPromptRequest',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: AnswerPromptRequest.$_createMessage)
    ..aOS(1, _omitFieldNames ? '' : 'operationId')
    ..aOS(2, _omitFieldNames ? '' : 'promptId')
    ..aOB(3, _omitFieldNames ? '' : 'confirmed')
    ..aOS(4, _omitFieldNames ? '' : 'text')
    ..aI(5, _omitFieldNames ? '' : 'selectedIndex')
    ..aOB(6, _omitFieldNames ? '' : 'hasSelection')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  AnswerPromptRequest clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  AnswerPromptRequest copyWith(void Function(AnswerPromptRequest) updates) =>
      super.copyWith((message) => updates(message as AnswerPromptRequest))
          as AnswerPromptRequest;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core
      .Deprecated('Use AnswerPromptRequest() / AnswerPromptRequest.new instead')
  static AnswerPromptRequest create() => AnswerPromptRequest._();
  static $pb.GeneratedMessage $_createMessage() => AnswerPromptRequest._();
  @$core.override
  AnswerPromptRequest createEmptyInstance() => AnswerPromptRequest._();
  @$core.pragma('dart2js:noInline')
  static AnswerPromptRequest getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<AnswerPromptRequest>(
          AnswerPromptRequest.$_createMessage);
  static AnswerPromptRequest? _defaultInstance;

  @$pb.TagNumber(1)
  $core.String get operationId => $_getSZ(0);
  @$pb.TagNumber(1)
  set operationId($core.String value) => $_setString(0, value);
  @$pb.TagNumber(1)
  $core.bool hasOperationId() => $_has(0);
  @$pb.TagNumber(1)
  void clearOperationId() => $_clearField(1);

  @$pb.TagNumber(2)
  $core.String get promptId => $_getSZ(1);
  @$pb.TagNumber(2)
  set promptId($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasPromptId() => $_has(1);
  @$pb.TagNumber(2)
  void clearPromptId() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.bool get confirmed => $_getBF(2);
  @$pb.TagNumber(3)
  set confirmed($core.bool value) => $_setBool(2, value);
  @$pb.TagNumber(3)
  $core.bool hasConfirmed() => $_has(2);
  @$pb.TagNumber(3)
  void clearConfirmed() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get text => $_getSZ(3);
  @$pb.TagNumber(4)
  set text($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasText() => $_has(3);
  @$pb.TagNumber(4)
  void clearText() => $_clearField(4);

  @$pb.TagNumber(5)
  $core.int get selectedIndex => $_getIZ(4);
  @$pb.TagNumber(5)
  set selectedIndex($core.int value) => $_setSignedInt32(4, value);
  @$pb.TagNumber(5)
  $core.bool hasSelectedIndex() => $_has(4);
  @$pb.TagNumber(5)
  void clearSelectedIndex() => $_clearField(5);

  @$pb.TagNumber(6)
  $core.bool get hasSelection => $_getBF(5);
  @$pb.TagNumber(6)
  set hasSelection($core.bool value) => $_setBool(5, value);
  @$pb.TagNumber(6)
  $core.bool hasHasSelection() => $_has(5);
  @$pb.TagNumber(6)
  void clearHasSelection() => $_clearField(6);
}

class AnswerPromptResponse extends $pb.GeneratedMessage {
  factory AnswerPromptResponse({
    $core.bool? accepted,
  }) {
    final result = AnswerPromptResponse._();
    if (accepted != null) result.accepted = accepted;
    return result;
  }

  AnswerPromptResponse._();

  factory AnswerPromptResponse.fromBuffer($core.List<$core.int> data,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      AnswerPromptResponse()..mergeFromBuffer(data, registry);
  factory AnswerPromptResponse.fromJson($core.String json,
          [$pb.ExtensionRegistry registry = $pb.ExtensionRegistry.EMPTY]) =>
      AnswerPromptResponse()..mergeFromJson(json, registry);

  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'AnswerPromptResponse',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: AnswerPromptResponse.$_createMessage)
    ..aOB(1, _omitFieldNames ? '' : 'accepted')
    ..hasRequiredFields = false;

  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  AnswerPromptResponse clone() => deepCopy();
  @$core.Deprecated('See https://github.com/google/protobuf.dart/issues/998.')
  AnswerPromptResponse copyWith(void Function(AnswerPromptResponse) updates) =>
      super.copyWith((message) => updates(message as AnswerPromptResponse))
          as AnswerPromptResponse;

  @$core.override
  $pb.BuilderInfo get info_ => _i;

  @$core.pragma('dart2js:noInline')
  @$core.Deprecated(
      'Use AnswerPromptResponse() / AnswerPromptResponse.new instead')
  static AnswerPromptResponse create() => AnswerPromptResponse._();
  static $pb.GeneratedMessage $_createMessage() => AnswerPromptResponse._();
  @$core.override
  AnswerPromptResponse createEmptyInstance() => AnswerPromptResponse._();
  @$core.pragma('dart2js:noInline')
  static AnswerPromptResponse getDefault() => _defaultInstance ??=
      $pb.GeneratedMessage.$_defaultFor<AnswerPromptResponse>(
          AnswerPromptResponse.$_createMessage);
  static AnswerPromptResponse? _defaultInstance;

  @$pb.TagNumber(1)
  $core.bool get accepted => $_getBF(0);
  @$pb.TagNumber(1)
  set accepted($core.bool value) => $_setBool(0, value);
  @$pb.TagNumber(1)
  $core.bool hasAccepted() => $_has(0);
  @$pb.TagNumber(1)
  void clearAccepted() => $_clearField(1);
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

enum Event_Kind { progress, log, finished, command, prompt, notSet }

class Event extends $pb.GeneratedMessage {
  factory Event({
    $core.String? operationId,
    $fixnum.Int64? sequence,
    $fixnum.Int64? occurredAtMs,
    Progress? progress,
    LogLine? log,
    OperationFinished? finished,
    CommandResult? command,
    PromptRequest? prompt,
  }) {
    final result = Event._();
    if (operationId != null) result.operationId = operationId;
    if (sequence != null) result.sequence = sequence;
    if (occurredAtMs != null) result.occurredAtMs = occurredAtMs;
    if (progress != null) result.progress = progress;
    if (log != null) result.log = log;
    if (finished != null) result.finished = finished;
    if (command != null) result.command = command;
    if (prompt != null) result.prompt = prompt;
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
    13: Event_Kind.finished,
    14: Event_Kind.command,
    15: Event_Kind.prompt,
    0: Event_Kind.notSet
  };
  static final $pb.BuilderInfo _i = $pb.BuilderInfo(
      _omitMessageNames ? '' : 'Event',
      package: const $pb.PackageName(_omitMessageNames ? '' : 'relauncher.v1'),
      createEmptyInstance: Event.$_createMessage)
    ..oo(0, [10, 11, 13, 14, 15])
    ..aOS(1, _omitFieldNames ? '' : 'operationId')
    ..aInt64(2, _omitFieldNames ? '' : 'sequence')
    ..aInt64(3, _omitFieldNames ? '' : 'occurredAtMs')
    ..aOM<Progress>(10, _omitFieldNames ? '' : 'progress',
        subBuilder: Progress.$_createMessage)
    ..aOM<LogLine>(11, _omitFieldNames ? '' : 'log',
        subBuilder: LogLine.$_createMessage)
    ..aOM<OperationFinished>(13, _omitFieldNames ? '' : 'finished',
        subBuilder: OperationFinished.$_createMessage)
    ..aOM<CommandResult>(14, _omitFieldNames ? '' : 'command',
        subBuilder: CommandResult.$_createMessage)
    ..aOM<PromptRequest>(15, _omitFieldNames ? '' : 'prompt',
        subBuilder: PromptRequest.$_createMessage)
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
  @$pb.TagNumber(13)
  @$pb.TagNumber(14)
  @$pb.TagNumber(15)
  Event_Kind whichKind() => _Event_KindByTag[$_whichOneof(0)]!;
  @$pb.TagNumber(10)
  @$pb.TagNumber(11)
  @$pb.TagNumber(13)
  @$pb.TagNumber(14)
  @$pb.TagNumber(15)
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

  @$pb.TagNumber(13)
  OperationFinished get finished => $_getN(5);
  @$pb.TagNumber(13)
  set finished(OperationFinished value) => $_setField(13, value);
  @$pb.TagNumber(13)
  $core.bool hasFinished() => $_has(5);
  @$pb.TagNumber(13)
  void clearFinished() => $_clearField(13);
  @$pb.TagNumber(13)
  OperationFinished ensureFinished() => $_ensure(5);

  /// The parsed terminal result of a StartCommand invocation. It precedes the
  /// Finished event so a surface can retain the fields and typed payload.
  @$pb.TagNumber(14)
  CommandResult get command => $_getN(6);
  @$pb.TagNumber(14)
  set command(CommandResult value) => $_setField(14, value);
  @$pb.TagNumber(14)
  $core.bool hasCommand() => $_has(6);
  @$pb.TagNumber(14)
  void clearCommand() => $_clearField(14);
  @$pb.TagNumber(14)
  CommandResult ensureCommand() => $_ensure(6);

  /// A question from a streamed command. A surface answers it with AnswerPrompt.
  @$pb.TagNumber(15)
  PromptRequest get prompt => $_getN(7);
  @$pb.TagNumber(15)
  set prompt(PromptRequest value) => $_setField(15, value);
  @$pb.TagNumber(15)
  $core.bool hasPrompt() => $_has(7);
  @$pb.TagNumber(15)
  void clearPrompt() => $_clearField(15);
  @$pb.TagNumber(15)
  PromptRequest ensurePrompt() => $_ensure(7);
}

class PromptRequest extends $pb.GeneratedMessage {
  factory PromptRequest({
    $core.String? promptId,
    $core.String? kind,
    $core.String? label,
    $core.String? defaultText,
    $core.bool? defaultConfirmed,
    $core.Iterable<$core.String>? options,
    $core.int? defaultIndex,
    $core.Iterable<$core.String>? lines,
    $core.bool? requiresAnswer,
  }) {
    final result = PromptRequest._();
    if (promptId != null) result.promptId = promptId;
    if (kind != null) result.kind = kind;
    if (label != null) result.label = label;
    if (defaultText != null) result.defaultText = defaultText;
    if (defaultConfirmed != null) result.defaultConfirmed = defaultConfirmed;
    if (options != null) result.options.addAll(options);
    if (defaultIndex != null) result.defaultIndex = defaultIndex;
    if (lines != null) result.lines.addAll(lines);
    if (requiresAnswer != null) result.requiresAnswer = requiresAnswer;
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
    ..aOS(3, _omitFieldNames ? '' : 'label')
    ..aOS(4, _omitFieldNames ? '' : 'defaultText')
    ..aOB(5, _omitFieldNames ? '' : 'defaultConfirmed')
    ..pPS(6, _omitFieldNames ? '' : 'options')
    ..aI(7, _omitFieldNames ? '' : 'defaultIndex')
    ..pPS(8, _omitFieldNames ? '' : 'lines')
    ..aOB(9, _omitFieldNames ? '' : 'requiresAnswer')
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

  /// confirm, ask, select or show.
  @$pb.TagNumber(2)
  $core.String get kind => $_getSZ(1);
  @$pb.TagNumber(2)
  set kind($core.String value) => $_setString(1, value);
  @$pb.TagNumber(2)
  $core.bool hasKind() => $_has(1);
  @$pb.TagNumber(2)
  void clearKind() => $_clearField(2);

  @$pb.TagNumber(3)
  $core.String get label => $_getSZ(2);
  @$pb.TagNumber(3)
  set label($core.String value) => $_setString(2, value);
  @$pb.TagNumber(3)
  $core.bool hasLabel() => $_has(2);
  @$pb.TagNumber(3)
  void clearLabel() => $_clearField(3);

  @$pb.TagNumber(4)
  $core.String get defaultText => $_getSZ(3);
  @$pb.TagNumber(4)
  set defaultText($core.String value) => $_setString(3, value);
  @$pb.TagNumber(4)
  $core.bool hasDefaultText() => $_has(3);
  @$pb.TagNumber(4)
  void clearDefaultText() => $_clearField(4);

  @$pb.TagNumber(5)
  $core.bool get defaultConfirmed => $_getBF(4);
  @$pb.TagNumber(5)
  set defaultConfirmed($core.bool value) => $_setBool(4, value);
  @$pb.TagNumber(5)
  $core.bool hasDefaultConfirmed() => $_has(4);
  @$pb.TagNumber(5)
  void clearDefaultConfirmed() => $_clearField(5);

  @$pb.TagNumber(6)
  $pb.PbList<$core.String> get options => $_getList(5);

  @$pb.TagNumber(7)
  $core.int get defaultIndex => $_getIZ(6);
  @$pb.TagNumber(7)
  set defaultIndex($core.int value) => $_setSignedInt32(6, value);
  @$pb.TagNumber(7)
  $core.bool hasDefaultIndex() => $_has(6);
  @$pb.TagNumber(7)
  void clearDefaultIndex() => $_clearField(7);

  @$pb.TagNumber(8)
  $pb.PbList<$core.String> get lines => $_getList(7);

  /// False for read-only instructions; the command continues without an answer.
  @$pb.TagNumber(9)
  $core.bool get requiresAnswer => $_getBF(8);
  @$pb.TagNumber(9)
  set requiresAnswer($core.bool value) => $_setBool(8, value);
  @$pb.TagNumber(9)
  $core.bool hasRequiresAnswer() => $_has(8);
  @$pb.TagNumber(9)
  void clearRequiresAnswer() => $_clearField(9);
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
