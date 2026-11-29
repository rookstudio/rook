// This is a generated file - do not edit.
//
// Generated from relauncher/v1/launcher.proto.

// @dart = 3.3

// ignore_for_file: annotate_overrides, camel_case_types, comment_references
// ignore_for_file: constant_identifier_names
// ignore_for_file: curly_braces_in_flow_control_structures
// ignore_for_file: deprecated_member_use_from_same_package, library_prefixes
// ignore_for_file: non_constant_identifier_names, prefer_relative_imports
// ignore_for_file: unused_import

import 'dart:convert' as $convert;
import 'dart:core' as $core;
import 'dart:typed_data' as $typed_data;

@$core.Deprecated('Use helloRequestDescriptor instead')
const HelloRequest$json = {
  '1': 'HelloRequest',
  '2': [
    {'1': 'protocol_version', '3': 1, '4': 1, '5': 5, '10': 'protocolVersion'},
    {'1': 'app_version', '3': 2, '4': 1, '5': 9, '10': 'appVersion'},
  ],
};

/// Descriptor for `HelloRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List helloRequestDescriptor = $convert.base64Decode(
    'CgxIZWxsb1JlcXVlc3QSKQoQcHJvdG9jb2xfdmVyc2lvbhgBIAEoBVIPcHJvdG9jb2xWZXJzaW'
    '9uEh8KC2FwcF92ZXJzaW9uGAIgASgJUgphcHBWZXJzaW9u');

@$core.Deprecated('Use helloResponseDescriptor instead')
const HelloResponse$json = {
  '1': 'HelloResponse',
  '2': [
    {'1': 'protocol_version', '3': 1, '4': 1, '5': 5, '10': 'protocolVersion'},
    {'1': 'daemon_version', '3': 2, '4': 1, '5': 9, '10': 'daemonVersion'},
    {'1': 'schema_version', '3': 3, '4': 1, '5': 5, '10': 'schemaVersion'},
  ],
};

/// Descriptor for `HelloResponse`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List helloResponseDescriptor = $convert.base64Decode(
    'Cg1IZWxsb1Jlc3BvbnNlEikKEHByb3RvY29sX3ZlcnNpb24YASABKAVSD3Byb3RvY29sVmVyc2'
    'lvbhIlCg5kYWVtb25fdmVyc2lvbhgCIAEoCVINZGFlbW9uVmVyc2lvbhIlCg5zY2hlbWFfdmVy'
    'c2lvbhgDIAEoBVINc2NoZW1hVmVyc2lvbg==');

@$core.Deprecated('Use runCommandRequestDescriptor instead')
const RunCommandRequest$json = {
  '1': 'RunCommandRequest',
  '2': [
    {'1': 'argv', '3': 1, '4': 3, '5': 9, '10': 'argv'},
  ],
};

/// Descriptor for `RunCommandRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List runCommandRequestDescriptor = $convert
    .base64Decode('ChFSdW5Db21tYW5kUmVxdWVzdBISCgRhcmd2GAEgAygJUgRhcmd2');

@$core.Deprecated('Use startCommandRequestDescriptor instead')
const StartCommandRequest$json = {
  '1': 'StartCommandRequest',
  '2': [
    {'1': 'argv', '3': 1, '4': 3, '5': 9, '10': 'argv'},
  ],
};

/// Descriptor for `StartCommandRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List startCommandRequestDescriptor = $convert
    .base64Decode('ChNTdGFydENvbW1hbmRSZXF1ZXN0EhIKBGFyZ3YYASADKAlSBGFyZ3Y=');

@$core.Deprecated('Use commandFieldDescriptor instead')
const CommandField$json = {
  '1': 'CommandField',
  '2': [
    {'1': 'label', '3': 1, '4': 1, '5': 9, '10': 'label'},
    {'1': 'value', '3': 2, '4': 1, '5': 9, '10': 'value'},
  ],
};

/// Descriptor for `CommandField`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List commandFieldDescriptor = $convert.base64Decode(
    'CgxDb21tYW5kRmllbGQSFAoFbGFiZWwYASABKAlSBWxhYmVsEhQKBXZhbHVlGAIgASgJUgV2YW'
    'x1ZQ==');

@$core.Deprecated('Use commandResultDescriptor instead')
const CommandResult$json = {
  '1': 'CommandResult',
  '2': [
    {'1': 'succeeded', '3': 1, '4': 1, '5': 8, '10': 'succeeded'},
    {
      '1': 'fields',
      '3': 2,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.CommandField',
      '10': 'fields'
    },
    {'1': 'payload_json', '3': 3, '4': 1, '5': 9, '10': 'payloadJson'},
    {'1': 'data_json', '3': 4, '4': 1, '5': 9, '10': 'dataJson'},
    {'1': 'error', '3': 5, '4': 1, '5': 9, '10': 'error'},
    {'1': 'exit_code', '3': 6, '4': 1, '5': 5, '10': 'exitCode'},
    {'1': 'payload_type', '3': 7, '4': 1, '5': 9, '10': 'payloadType'},
    {'1': 'schema_version', '3': 8, '4': 1, '5': 5, '10': 'schemaVersion'},
    {
      '1': 'diagnostics',
      '3': 9,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.Diagnostic',
      '10': 'diagnostics'
    },
  ],
};

/// Descriptor for `CommandResult`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List commandResultDescriptor = $convert.base64Decode(
    'Cg1Db21tYW5kUmVzdWx0EhwKCXN1Y2NlZWRlZBgBIAEoCFIJc3VjY2VlZGVkEjMKBmZpZWxkcx'
    'gCIAMoCzIbLnJlbGF1bmNoZXIudjEuQ29tbWFuZEZpZWxkUgZmaWVsZHMSIQoMcGF5bG9hZF9q'
    'c29uGAMgASgJUgtwYXlsb2FkSnNvbhIbCglkYXRhX2pzb24YBCABKAlSCGRhdGFKc29uEhQKBW'
    'Vycm9yGAUgASgJUgVlcnJvchIbCglleGl0X2NvZGUYBiABKAVSCGV4aXRDb2RlEiEKDHBheWxv'
    'YWRfdHlwZRgHIAEoCVILcGF5bG9hZFR5cGUSJQoOc2NoZW1hX3ZlcnNpb24YCCABKAVSDXNjaG'
    'VtYVZlcnNpb24SOwoLZGlhZ25vc3RpY3MYCSADKAsyGS5yZWxhdW5jaGVyLnYxLkRpYWdub3N0'
    'aWNSC2RpYWdub3N0aWNz');

@$core.Deprecated('Use diagnosticDescriptor instead')
const Diagnostic$json = {
  '1': 'Diagnostic',
  '2': [
    {'1': 'code', '3': 1, '4': 1, '5': 9, '10': 'code'},
    {'1': 'severity', '3': 2, '4': 1, '5': 9, '10': 'severity'},
    {'1': 'message', '3': 3, '4': 1, '5': 9, '10': 'message'},
    {'1': 'hint', '3': 4, '4': 1, '5': 9, '10': 'hint'},
    {'1': 'next', '3': 5, '4': 3, '5': 9, '10': 'next'},
  ],
};

/// Descriptor for `Diagnostic`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List diagnosticDescriptor = $convert.base64Decode(
    'CgpEaWFnbm9zdGljEhIKBGNvZGUYASABKAlSBGNvZGUSGgoIc2V2ZXJpdHkYAiABKAlSCHNldm'
    'VyaXR5EhgKB21lc3NhZ2UYAyABKAlSB21lc3NhZ2USEgoEaGludBgEIAEoCVIEaGludBISCgRu'
    'ZXh0GAUgAygJUgRuZXh0');

@$core.Deprecated('Use listOperationsRequestDescriptor instead')
const ListOperationsRequest$json = {
  '1': 'ListOperationsRequest',
};

/// Descriptor for `ListOperationsRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List listOperationsRequestDescriptor =
    $convert.base64Decode('ChVMaXN0T3BlcmF0aW9uc1JlcXVlc3Q=');

@$core.Deprecated('Use operationSummaryDescriptor instead')
const OperationSummary$json = {
  '1': 'OperationSummary',
  '2': [
    {'1': 'operation_id', '3': 1, '4': 1, '5': 9, '10': 'operationId'},
    {'1': 'label', '3': 2, '4': 1, '5': 9, '10': 'label'},
    {'1': 'status', '3': 3, '4': 1, '5': 9, '10': 'status'},
    {'1': 'started_at_ms', '3': 4, '4': 1, '5': 3, '10': 'startedAtMs'},
    {'1': 'finished_at_ms', '3': 5, '4': 1, '5': 3, '10': 'finishedAtMs'},
    {'1': 'last_sequence', '3': 6, '4': 1, '5': 3, '10': 'lastSequence'},
  ],
};

/// Descriptor for `OperationSummary`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List operationSummaryDescriptor = $convert.base64Decode(
    'ChBPcGVyYXRpb25TdW1tYXJ5EiEKDG9wZXJhdGlvbl9pZBgBIAEoCVILb3BlcmF0aW9uSWQSFA'
    'oFbGFiZWwYAiABKAlSBWxhYmVsEhYKBnN0YXR1cxgDIAEoCVIGc3RhdHVzEiIKDXN0YXJ0ZWRf'
    'YXRfbXMYBCABKANSC3N0YXJ0ZWRBdE1zEiQKDmZpbmlzaGVkX2F0X21zGAUgASgDUgxmaW5pc2'
    'hlZEF0TXMSIwoNbGFzdF9zZXF1ZW5jZRgGIAEoA1IMbGFzdFNlcXVlbmNl');

@$core.Deprecated('Use operationListDescriptor instead')
const OperationList$json = {
  '1': 'OperationList',
  '2': [
    {
      '1': 'operations',
      '3': 1,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.OperationSummary',
      '10': 'operations'
    },
  ],
};

/// Descriptor for `OperationList`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List operationListDescriptor = $convert.base64Decode(
    'Cg1PcGVyYXRpb25MaXN0Ej8KCm9wZXJhdGlvbnMYASADKAsyHy5yZWxhdW5jaGVyLnYxLk9wZX'
    'JhdGlvblN1bW1hcnlSCm9wZXJhdGlvbnM=');

@$core.Deprecated('Use cancelOperationRequestDescriptor instead')
const CancelOperationRequest$json = {
  '1': 'CancelOperationRequest',
  '2': [
    {'1': 'operation_id', '3': 1, '4': 1, '5': 9, '10': 'operationId'},
  ],
};

/// Descriptor for `CancelOperationRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List cancelOperationRequestDescriptor =
    $convert.base64Decode(
        'ChZDYW5jZWxPcGVyYXRpb25SZXF1ZXN0EiEKDG9wZXJhdGlvbl9pZBgBIAEoCVILb3BlcmF0aW'
        '9uSWQ=');

@$core.Deprecated('Use cancelOperationResponseDescriptor instead')
const CancelOperationResponse$json = {
  '1': 'CancelOperationResponse',
  '2': [
    {'1': 'accepted', '3': 1, '4': 1, '5': 8, '10': 'accepted'},
  ],
};

/// Descriptor for `CancelOperationResponse`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List cancelOperationResponseDescriptor =
    $convert.base64Decode(
        'ChdDYW5jZWxPcGVyYXRpb25SZXNwb25zZRIaCghhY2NlcHRlZBgBIAEoCFIIYWNjZXB0ZWQ=');

@$core.Deprecated('Use watchEventsRequestDescriptor instead')
const WatchEventsRequest$json = {
  '1': 'WatchEventsRequest',
  '2': [
    {'1': 'operation_id', '3': 1, '4': 1, '5': 9, '10': 'operationId'},
    {'1': 'after_sequence', '3': 2, '4': 1, '5': 3, '10': 'afterSequence'},
  ],
};

/// Descriptor for `WatchEventsRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List watchEventsRequestDescriptor = $convert.base64Decode(
    'ChJXYXRjaEV2ZW50c1JlcXVlc3QSIQoMb3BlcmF0aW9uX2lkGAEgASgJUgtvcGVyYXRpb25JZB'
    'IlCg5hZnRlcl9zZXF1ZW5jZRgCIAEoA1INYWZ0ZXJTZXF1ZW5jZQ==');

@$core.Deprecated('Use answerPromptRequestDescriptor instead')
const AnswerPromptRequest$json = {
  '1': 'AnswerPromptRequest',
  '2': [
    {'1': 'operation_id', '3': 1, '4': 1, '5': 9, '10': 'operationId'},
    {'1': 'prompt_id', '3': 2, '4': 1, '5': 9, '10': 'promptId'},
    {'1': 'confirmed', '3': 3, '4': 1, '5': 8, '10': 'confirmed'},
    {'1': 'text', '3': 4, '4': 1, '5': 9, '10': 'text'},
    {'1': 'selected_index', '3': 5, '4': 1, '5': 5, '10': 'selectedIndex'},
    {'1': 'has_selection', '3': 6, '4': 1, '5': 8, '10': 'hasSelection'},
  ],
};

/// Descriptor for `AnswerPromptRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List answerPromptRequestDescriptor = $convert.base64Decode(
    'ChNBbnN3ZXJQcm9tcHRSZXF1ZXN0EiEKDG9wZXJhdGlvbl9pZBgBIAEoCVILb3BlcmF0aW9uSW'
    'QSGwoJcHJvbXB0X2lkGAIgASgJUghwcm9tcHRJZBIcCgljb25maXJtZWQYAyABKAhSCWNvbmZp'
    'cm1lZBISCgR0ZXh0GAQgASgJUgR0ZXh0EiUKDnNlbGVjdGVkX2luZGV4GAUgASgFUg1zZWxlY3'
    'RlZEluZGV4EiMKDWhhc19zZWxlY3Rpb24YBiABKAhSDGhhc1NlbGVjdGlvbg==');

@$core.Deprecated('Use answerPromptResponseDescriptor instead')
const AnswerPromptResponse$json = {
  '1': 'AnswerPromptResponse',
  '2': [
    {'1': 'accepted', '3': 1, '4': 1, '5': 8, '10': 'accepted'},
  ],
};

/// Descriptor for `AnswerPromptResponse`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List answerPromptResponseDescriptor =
    $convert.base64Decode(
        'ChRBbnN3ZXJQcm9tcHRSZXNwb25zZRIaCghhY2NlcHRlZBgBIAEoCFIIYWNjZXB0ZWQ=');

@$core.Deprecated('Use startOperationResponseDescriptor instead')
const StartOperationResponse$json = {
  '1': 'StartOperationResponse',
  '2': [
    {'1': 'operation_id', '3': 1, '4': 1, '5': 9, '10': 'operationId'},
  ],
};

/// Descriptor for `StartOperationResponse`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List startOperationResponseDescriptor =
    $convert.base64Decode(
        'ChZTdGFydE9wZXJhdGlvblJlc3BvbnNlEiEKDG9wZXJhdGlvbl9pZBgBIAEoCVILb3BlcmF0aW'
        '9uSWQ=');

@$core.Deprecated('Use eventDescriptor instead')
const Event$json = {
  '1': 'Event',
  '2': [
    {'1': 'operation_id', '3': 1, '4': 1, '5': 9, '10': 'operationId'},
    {'1': 'sequence', '3': 2, '4': 1, '5': 3, '10': 'sequence'},
    {'1': 'occurred_at_ms', '3': 3, '4': 1, '5': 3, '10': 'occurredAtMs'},
    {
      '1': 'progress',
      '3': 10,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.Progress',
      '9': 0,
      '10': 'progress'
    },
    {
      '1': 'log',
      '3': 11,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.LogLine',
      '9': 0,
      '10': 'log'
    },
    {
      '1': 'finished',
      '3': 13,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.OperationFinished',
      '9': 0,
      '10': 'finished'
    },
    {
      '1': 'command',
      '3': 14,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.CommandResult',
      '9': 0,
      '10': 'command'
    },
    {
      '1': 'prompt',
      '3': 15,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.PromptRequest',
      '9': 0,
      '10': 'prompt'
    },
  ],
  '8': [
    {'1': 'kind'},
  ],
  '9': [
    {'1': 12, '2': 13},
  ],
};

/// Descriptor for `Event`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List eventDescriptor = $convert.base64Decode(
    'CgVFdmVudBIhCgxvcGVyYXRpb25faWQYASABKAlSC29wZXJhdGlvbklkEhoKCHNlcXVlbmNlGA'
    'IgASgDUghzZXF1ZW5jZRIkCg5vY2N1cnJlZF9hdF9tcxgDIAEoA1IMb2NjdXJyZWRBdE1zEjUK'
    'CHByb2dyZXNzGAogASgLMhcucmVsYXVuY2hlci52MS5Qcm9ncmVzc0gAUghwcm9ncmVzcxIqCg'
    'Nsb2cYCyABKAsyFi5yZWxhdW5jaGVyLnYxLkxvZ0xpbmVIAFIDbG9nEj4KCGZpbmlzaGVkGA0g'
    'ASgLMiAucmVsYXVuY2hlci52MS5PcGVyYXRpb25GaW5pc2hlZEgAUghmaW5pc2hlZBI4Cgdjb2'
    '1tYW5kGA4gASgLMhwucmVsYXVuY2hlci52MS5Db21tYW5kUmVzdWx0SABSB2NvbW1hbmQSNgoG'
    'cHJvbXB0GA8gASgLMhwucmVsYXVuY2hlci52MS5Qcm9tcHRSZXF1ZXN0SABSBnByb21wdEIGCg'
    'RraW5kSgQIDBAN');

@$core.Deprecated('Use promptRequestDescriptor instead')
const PromptRequest$json = {
  '1': 'PromptRequest',
  '2': [
    {'1': 'prompt_id', '3': 1, '4': 1, '5': 9, '10': 'promptId'},
    {'1': 'kind', '3': 2, '4': 1, '5': 9, '10': 'kind'},
    {'1': 'label', '3': 3, '4': 1, '5': 9, '10': 'label'},
    {'1': 'default_text', '3': 4, '4': 1, '5': 9, '10': 'defaultText'},
    {
      '1': 'default_confirmed',
      '3': 5,
      '4': 1,
      '5': 8,
      '10': 'defaultConfirmed'
    },
    {'1': 'options', '3': 6, '4': 3, '5': 9, '10': 'options'},
    {'1': 'default_index', '3': 7, '4': 1, '5': 5, '10': 'defaultIndex'},
    {'1': 'lines', '3': 8, '4': 3, '5': 9, '10': 'lines'},
    {'1': 'requires_answer', '3': 9, '4': 1, '5': 8, '10': 'requiresAnswer'},
  ],
};

/// Descriptor for `PromptRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List promptRequestDescriptor = $convert.base64Decode(
    'Cg1Qcm9tcHRSZXF1ZXN0EhsKCXByb21wdF9pZBgBIAEoCVIIcHJvbXB0SWQSEgoEa2luZBgCIA'
    'EoCVIEa2luZBIUCgVsYWJlbBgDIAEoCVIFbGFiZWwSIQoMZGVmYXVsdF90ZXh0GAQgASgJUgtk'
    'ZWZhdWx0VGV4dBIrChFkZWZhdWx0X2NvbmZpcm1lZBgFIAEoCFIQZGVmYXVsdENvbmZpcm1lZB'
    'IYCgdvcHRpb25zGAYgAygJUgdvcHRpb25zEiMKDWRlZmF1bHRfaW5kZXgYByABKAVSDGRlZmF1'
    'bHRJbmRleBIUCgVsaW5lcxgIIAMoCVIFbGluZXMSJwoPcmVxdWlyZXNfYW5zd2VyGAkgASgIUg'
    '5yZXF1aXJlc0Fuc3dlcg==');

@$core.Deprecated('Use progressDescriptor instead')
const Progress$json = {
  '1': 'Progress',
  '2': [
    {'1': 'stage_key', '3': 1, '4': 1, '5': 9, '10': 'stageKey'},
    {'1': 'stage', '3': 2, '4': 1, '5': 9, '10': 'stage'},
    {'1': 'fraction', '3': 3, '4': 1, '5': 1, '10': 'fraction'},
    {'1': 'completed_files', '3': 4, '4': 1, '5': 3, '10': 'completedFiles'},
    {'1': 'total_files', '3': 5, '4': 1, '5': 3, '10': 'totalFiles'},
    {'1': 'completed_bytes', '3': 6, '4': 1, '5': 3, '10': 'completedBytes'},
    {'1': 'total_bytes', '3': 7, '4': 1, '5': 3, '10': 'totalBytes'},
    {'1': 'current_item', '3': 8, '4': 1, '5': 9, '10': 'currentItem'},
  ],
};

/// Descriptor for `Progress`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List progressDescriptor = $convert.base64Decode(
    'CghQcm9ncmVzcxIbCglzdGFnZV9rZXkYASABKAlSCHN0YWdlS2V5EhQKBXN0YWdlGAIgASgJUg'
    'VzdGFnZRIaCghmcmFjdGlvbhgDIAEoAVIIZnJhY3Rpb24SJwoPY29tcGxldGVkX2ZpbGVzGAQg'
    'ASgDUg5jb21wbGV0ZWRGaWxlcxIfCgt0b3RhbF9maWxlcxgFIAEoA1IKdG90YWxGaWxlcxInCg'
    '9jb21wbGV0ZWRfYnl0ZXMYBiABKANSDmNvbXBsZXRlZEJ5dGVzEh8KC3RvdGFsX2J5dGVzGAcg'
    'ASgDUgp0b3RhbEJ5dGVzEiEKDGN1cnJlbnRfaXRlbRgIIAEoCVILY3VycmVudEl0ZW0=');

@$core.Deprecated('Use logLineDescriptor instead')
const LogLine$json = {
  '1': 'LogLine',
  '2': [
    {'1': 'level', '3': 1, '4': 1, '5': 9, '10': 'level'},
    {'1': 'message', '3': 2, '4': 1, '5': 9, '10': 'message'},
  ],
};

/// Descriptor for `LogLine`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List logLineDescriptor = $convert.base64Decode(
    'CgdMb2dMaW5lEhQKBWxldmVsGAEgASgJUgVsZXZlbBIYCgdtZXNzYWdlGAIgASgJUgdtZXNzYW'
    'dl');

@$core.Deprecated('Use operationFinishedDescriptor instead')
const OperationFinished$json = {
  '1': 'OperationFinished',
  '2': [
    {'1': 'status', '3': 1, '4': 1, '5': 9, '10': 'status'},
    {'1': 'error', '3': 2, '4': 1, '5': 9, '10': 'error'},
    {'1': 'exit_code', '3': 3, '4': 1, '5': 3, '10': 'exitCode'},
  ],
};

/// Descriptor for `OperationFinished`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List operationFinishedDescriptor = $convert.base64Decode(
    'ChFPcGVyYXRpb25GaW5pc2hlZBIWCgZzdGF0dXMYASABKAlSBnN0YXR1cxIUCgVlcnJvchgCIA'
    'EoCVIFZXJyb3ISGwoJZXhpdF9jb2RlGAMgASgDUghleGl0Q29kZQ==');
