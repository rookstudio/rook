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

@$core.Deprecated('Use getOverviewRequestDescriptor instead')
const GetOverviewRequest$json = {
  '1': 'GetOverviewRequest',
};

/// Descriptor for `GetOverviewRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List getOverviewRequestDescriptor =
    $convert.base64Decode('ChJHZXRPdmVydmlld1JlcXVlc3Q=');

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
  ],
};

/// Descriptor for `CommandResult`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List commandResultDescriptor = $convert.base64Decode(
    'Cg1Db21tYW5kUmVzdWx0EhwKCXN1Y2NlZWRlZBgBIAEoCFIJc3VjY2VlZGVkEjMKBmZpZWxkcx'
    'gCIAMoCzIbLnJlbGF1bmNoZXIudjEuQ29tbWFuZEZpZWxkUgZmaWVsZHMSIQoMcGF5bG9hZF9q'
    'c29uGAMgASgJUgtwYXlsb2FkSnNvbhIbCglkYXRhX2pzb24YBCABKAlSCGRhdGFKc29uEhQKBW'
    'Vycm9yGAUgASgJUgVlcnJvchIbCglleGl0X2NvZGUYBiABKAVSCGV4aXRDb2Rl');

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

@$core.Deprecated('Use overviewDescriptor instead')
const Overview$json = {
  '1': 'Overview',
  '2': [
    {'1': 'schema_version', '3': 1, '4': 1, '5': 5, '10': 'schemaVersion'},
    {
      '1': 'accounts',
      '3': 2,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.Account',
      '10': 'accounts'
    },
    {
      '1': 'selected_account_id',
      '3': 3,
      '4': 1,
      '5': 9,
      '10': 'selectedAccountId'
    },
    {
      '1': 'games',
      '3': 4,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.Game',
      '10': 'games'
    },
  ],
};

/// Descriptor for `Overview`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List overviewDescriptor = $convert.base64Decode(
    'CghPdmVydmlldxIlCg5zY2hlbWFfdmVyc2lvbhgBIAEoBVINc2NoZW1hVmVyc2lvbhIyCghhY2'
    'NvdW50cxgCIAMoCzIWLnJlbGF1bmNoZXIudjEuQWNjb3VudFIIYWNjb3VudHMSLgoTc2VsZWN0'
    'ZWRfYWNjb3VudF9pZBgDIAEoCVIRc2VsZWN0ZWRBY2NvdW50SWQSKQoFZ2FtZXMYBCADKAsyEy'
    '5yZWxhdW5jaGVyLnYxLkdhbWVSBWdhbWVz');

@$core.Deprecated('Use accountDescriptor instead')
const Account$json = {
  '1': 'Account',
  '2': [
    {'1': 'id', '3': 1, '4': 1, '5': 9, '10': 'id'},
    {'1': 'provider', '3': 2, '4': 1, '5': 9, '10': 'provider'},
    {'1': 'username', '3': 3, '4': 1, '5': 9, '10': 'username'},
    {'1': 'offline', '3': 4, '4': 1, '5': 8, '10': 'offline'},
    {'1': 'selected', '3': 5, '4': 1, '5': 8, '10': 'selected'},
  ],
};

/// Descriptor for `Account`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List accountDescriptor = $convert.base64Decode(
    'CgdBY2NvdW50Eg4KAmlkGAEgASgJUgJpZBIaCghwcm92aWRlchgCIAEoCVIIcHJvdmlkZXISGg'
    'oIdXNlcm5hbWUYAyABKAlSCHVzZXJuYW1lEhgKB29mZmxpbmUYBCABKAhSB29mZmxpbmUSGgoI'
    'c2VsZWN0ZWQYBSABKAhSCHNlbGVjdGVk');

@$core.Deprecated('Use gameDescriptor instead')
const Game$json = {
  '1': 'Game',
  '2': [
    {'1': 'id', '3': 1, '4': 1, '5': 9, '10': 'id'},
    {'1': 'name', '3': 2, '4': 1, '5': 9, '10': 'name'},
    {'1': 'ready', '3': 3, '4': 1, '5': 8, '10': 'ready'},
    {'1': 'summary', '3': 4, '4': 1, '5': 9, '10': 'summary'},
    {'1': 'next', '3': 5, '4': 1, '5': 9, '10': 'next'},
    {
      '1': 'steps',
      '3': 6,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.Step',
      '10': 'steps'
    },
    {
      '1': 'selected_account_id',
      '3': 7,
      '4': 1,
      '5': 9,
      '10': 'selectedAccountId'
    },
    {
      '1': 'selected_instance_id',
      '3': 8,
      '4': 1,
      '5': 9,
      '10': 'selectedInstanceId'
    },
    {
      '1': 'instances',
      '3': 9,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.Instance',
      '10': 'instances'
    },
    {
      '1': 'capabilities',
      '3': 11,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.GameCapabilities',
      '10': 'capabilities'
    },
    {'1': 'install_state', '3': 12, '4': 1, '5': 9, '10': 'installState'},
    {'1': 'install_detail', '3': 13, '4': 1, '5': 9, '10': 'installDetail'},
    {
      '1': 'install_evidence',
      '3': 14,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.GameInstallEvidence',
      '10': 'installEvidence'
    },
  ],
  '9': [
    {'1': 10, '2': 11},
  ],
};

/// Descriptor for `Game`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List gameDescriptor = $convert.base64Decode(
    'CgRHYW1lEg4KAmlkGAEgASgJUgJpZBISCgRuYW1lGAIgASgJUgRuYW1lEhQKBXJlYWR5GAMgAS'
    'gIUgVyZWFkeRIYCgdzdW1tYXJ5GAQgASgJUgdzdW1tYXJ5EhIKBG5leHQYBSABKAlSBG5leHQS'
    'KQoFc3RlcHMYBiADKAsyEy5yZWxhdW5jaGVyLnYxLlN0ZXBSBXN0ZXBzEi4KE3NlbGVjdGVkX2'
    'FjY291bnRfaWQYByABKAlSEXNlbGVjdGVkQWNjb3VudElkEjAKFHNlbGVjdGVkX2luc3RhbmNl'
    'X2lkGAggASgJUhJzZWxlY3RlZEluc3RhbmNlSWQSNQoJaW5zdGFuY2VzGAkgAygLMhcucmVsYX'
    'VuY2hlci52MS5JbnN0YW5jZVIJaW5zdGFuY2VzEkMKDGNhcGFiaWxpdGllcxgLIAEoCzIfLnJl'
    'bGF1bmNoZXIudjEuR2FtZUNhcGFiaWxpdGllc1IMY2FwYWJpbGl0aWVzEiMKDWluc3RhbGxfc3'
    'RhdGUYDCABKAlSDGluc3RhbGxTdGF0ZRIlCg5pbnN0YWxsX2RldGFpbBgNIAEoCVINaW5zdGFs'
    'bERldGFpbBJNChBpbnN0YWxsX2V2aWRlbmNlGA4gASgLMiIucmVsYXVuY2hlci52MS5HYW1lSW'
    '5zdGFsbEV2aWRlbmNlUg9pbnN0YWxsRXZpZGVuY2VKBAgKEAs=');

@$core.Deprecated('Use gameInstallEvidenceDescriptor instead')
const GameInstallEvidence$json = {
  '1': 'GameInstallEvidence',
  '2': [
    {'1': 'source', '3': 1, '4': 1, '5': 9, '10': 'source'},
    {'1': 'build_id', '3': 2, '4': 1, '5': 9, '10': 'buildId'},
    {'1': 'updated_at', '3': 3, '4': 1, '5': 9, '10': 'updatedAt'},
  ],
};

/// Descriptor for `GameInstallEvidence`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List gameInstallEvidenceDescriptor = $convert.base64Decode(
    'ChNHYW1lSW5zdGFsbEV2aWRlbmNlEhYKBnNvdXJjZRgBIAEoCVIGc291cmNlEhkKCGJ1aWxkX2'
    'lkGAIgASgJUgdidWlsZElkEh0KCnVwZGF0ZWRfYXQYAyABKAlSCXVwZGF0ZWRBdA==');

@$core.Deprecated('Use gameCapabilitiesDescriptor instead')
const GameCapabilities$json = {
  '1': 'GameCapabilities',
  '2': [
    {
      '1': 'contributes_instances',
      '3': 1,
      '4': 1,
      '5': 8,
      '10': 'contributesInstances'
    },
    {'1': 'uses_accounts', '3': 2, '4': 1, '5': 8, '10': 'usesAccounts'},
    {'1': 'has_mods', '3': 3, '4': 1, '5': 8, '10': 'hasMods'},
    {'1': 'manages_install', '3': 4, '4': 1, '5': 8, '10': 'managesInstall'},
    {'1': 'manages_launch', '3': 5, '4': 1, '5': 8, '10': 'managesLaunch'},
    {'1': 'external_store', '3': 6, '4': 1, '5': 9, '10': 'externalStore'},
  ],
};

/// Descriptor for `GameCapabilities`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List gameCapabilitiesDescriptor = $convert.base64Decode(
    'ChBHYW1lQ2FwYWJpbGl0aWVzEjMKFWNvbnRyaWJ1dGVzX2luc3RhbmNlcxgBIAEoCFIUY29udH'
    'JpYnV0ZXNJbnN0YW5jZXMSIwoNdXNlc19hY2NvdW50cxgCIAEoCFIMdXNlc0FjY291bnRzEhkK'
    'CGhhc19tb2RzGAMgASgIUgdoYXNNb2RzEicKD21hbmFnZXNfaW5zdGFsbBgEIAEoCFIObWFuYW'
    'dlc0luc3RhbGwSJQoObWFuYWdlc19sYXVuY2gYBSABKAhSDW1hbmFnZXNMYXVuY2gSJQoOZXh0'
    'ZXJuYWxfc3RvcmUYBiABKAlSDWV4dGVybmFsU3RvcmU=');

@$core.Deprecated('Use stepDescriptor instead')
const Step$json = {
  '1': 'Step',
  '2': [
    {'1': 'label', '3': 1, '4': 1, '5': 9, '10': 'label'},
    {'1': 'done', '3': 2, '4': 1, '5': 8, '10': 'done'},
    {'1': 'command', '3': 3, '4': 1, '5': 9, '10': 'command'},
  ],
};

/// Descriptor for `Step`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List stepDescriptor = $convert.base64Decode(
    'CgRTdGVwEhQKBWxhYmVsGAEgASgJUgVsYWJlbBISCgRkb25lGAIgASgIUgRkb25lEhgKB2NvbW'
    '1hbmQYAyABKAlSB2NvbW1hbmQ=');

@$core.Deprecated('Use instanceDescriptor instead')
const Instance$json = {
  '1': 'Instance',
  '2': [
    {'1': 'id', '3': 1, '4': 1, '5': 9, '10': 'id'},
    {'1': 'name', '3': 2, '4': 1, '5': 9, '10': 'name'},
    {'1': 'game_id', '3': 3, '4': 1, '5': 9, '10': 'gameId'},
    {'1': 'game_version', '3': 4, '4': 1, '5': 9, '10': 'gameVersion'},
    {
      '1': 'loader',
      '3': 5,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.Loader',
      '10': 'loader'
    },
    {'1': 'selected', '3': 6, '4': 1, '5': 8, '10': 'selected'},
    {'1': 'installed', '3': 7, '4': 1, '5': 8, '10': 'installed'},
    {'1': 'pending_install', '3': 8, '4': 1, '5': 8, '10': 'pendingInstall'},
    {'1': 'account_id', '3': 9, '4': 1, '5': 9, '10': 'accountId'},
    {
      '1': 'java',
      '3': 10,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.JavaPolicy',
      '10': 'java'
    },
    {
      '1': 'launch',
      '3': 11,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.LaunchSettings',
      '10': 'launch'
    },
  ],
};

/// Descriptor for `Instance`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List instanceDescriptor = $convert.base64Decode(
    'CghJbnN0YW5jZRIOCgJpZBgBIAEoCVICaWQSEgoEbmFtZRgCIAEoCVIEbmFtZRIXCgdnYW1lX2'
    'lkGAMgASgJUgZnYW1lSWQSIQoMZ2FtZV92ZXJzaW9uGAQgASgJUgtnYW1lVmVyc2lvbhItCgZs'
    'b2FkZXIYBSABKAsyFS5yZWxhdW5jaGVyLnYxLkxvYWRlclIGbG9hZGVyEhoKCHNlbGVjdGVkGA'
    'YgASgIUghzZWxlY3RlZBIcCglpbnN0YWxsZWQYByABKAhSCWluc3RhbGxlZBInCg9wZW5kaW5n'
    'X2luc3RhbGwYCCABKAhSDnBlbmRpbmdJbnN0YWxsEh0KCmFjY291bnRfaWQYCSABKAlSCWFjY2'
    '91bnRJZBItCgRqYXZhGAogASgLMhkucmVsYXVuY2hlci52MS5KYXZhUG9saWN5UgRqYXZhEjUK'
    'BmxhdW5jaBgLIAEoCzIdLnJlbGF1bmNoZXIudjEuTGF1bmNoU2V0dGluZ3NSBmxhdW5jaA==');

@$core.Deprecated('Use javaPolicyDescriptor instead')
const JavaPolicy$json = {
  '1': 'JavaPolicy',
  '2': [
    {'1': 'mode', '3': 1, '4': 1, '5': 9, '10': 'mode'},
    {'1': 'target', '3': 2, '4': 1, '5': 9, '10': 'target'},
    {'1': 'required_major', '3': 3, '4': 1, '5': 5, '10': 'requiredMajor'},
  ],
};

/// Descriptor for `JavaPolicy`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List javaPolicyDescriptor = $convert.base64Decode(
    'CgpKYXZhUG9saWN5EhIKBG1vZGUYASABKAlSBG1vZGUSFgoGdGFyZ2V0GAIgASgJUgZ0YXJnZX'
    'QSJQoOcmVxdWlyZWRfbWFqb3IYAyABKAVSDXJlcXVpcmVkTWFqb3I=');

@$core.Deprecated('Use windowSettingsDescriptor instead')
const WindowSettings$json = {
  '1': 'WindowSettings',
  '2': [
    {'1': 'width', '3': 1, '4': 1, '5': 5, '10': 'width'},
    {'1': 'height', '3': 2, '4': 1, '5': 5, '10': 'height'},
    {'1': 'fullscreen', '3': 3, '4': 1, '5': 8, '10': 'fullscreen'},
  ],
};

/// Descriptor for `WindowSettings`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List windowSettingsDescriptor = $convert.base64Decode(
    'Cg5XaW5kb3dTZXR0aW5ncxIUCgV3aWR0aBgBIAEoBVIFd2lkdGgSFgoGaGVpZ2h0GAIgASgFUg'
    'ZoZWlnaHQSHgoKZnVsbHNjcmVlbhgDIAEoCFIKZnVsbHNjcmVlbg==');

@$core.Deprecated('Use serverSettingsDescriptor instead')
const ServerSettings$json = {
  '1': 'ServerSettings',
  '2': [
    {'1': 'address', '3': 1, '4': 1, '5': 9, '10': 'address'},
    {'1': 'port', '3': 2, '4': 1, '5': 5, '10': 'port'},
  ],
};

/// Descriptor for `ServerSettings`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List serverSettingsDescriptor = $convert.base64Decode(
    'Cg5TZXJ2ZXJTZXR0aW5ncxIYCgdhZGRyZXNzGAEgASgJUgdhZGRyZXNzEhIKBHBvcnQYAiABKA'
    'VSBHBvcnQ=');

@$core.Deprecated('Use launchSettingsDescriptor instead')
const LaunchSettings$json = {
  '1': 'LaunchSettings',
  '2': [
    {
      '1': 'minimum_memory_mib',
      '3': 1,
      '4': 1,
      '5': 5,
      '10': 'minimumMemoryMib'
    },
    {
      '1': 'maximum_memory_mib',
      '3': 2,
      '4': 1,
      '5': 5,
      '10': 'maximumMemoryMib'
    },
    {
      '1': 'window',
      '3': 3,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.WindowSettings',
      '10': 'window'
    },
    {
      '1': 'server',
      '3': 4,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.ServerSettings',
      '10': 'server'
    },
    {
      '1': 'extra_jvm_arguments',
      '3': 5,
      '4': 3,
      '5': 9,
      '10': 'extraJvmArguments'
    },
    {
      '1': 'environment_variables',
      '3': 6,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.LaunchSettings.EnvironmentVariablesEntry',
      '10': 'environmentVariables'
    },
    {
      '1': 'pre_launch_command',
      '3': 7,
      '4': 1,
      '5': 9,
      '10': 'preLaunchCommand'
    },
    {'1': 'post_exit_command', '3': 8, '4': 1, '5': 9, '10': 'postExitCommand'},
  ],
  '3': [LaunchSettings_EnvironmentVariablesEntry$json],
};

@$core.Deprecated('Use launchSettingsDescriptor instead')
const LaunchSettings_EnvironmentVariablesEntry$json = {
  '1': 'EnvironmentVariablesEntry',
  '2': [
    {'1': 'key', '3': 1, '4': 1, '5': 9, '10': 'key'},
    {'1': 'value', '3': 2, '4': 1, '5': 9, '10': 'value'},
  ],
  '7': {'7': true},
};

/// Descriptor for `LaunchSettings`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List launchSettingsDescriptor = $convert.base64Decode(
    'Cg5MYXVuY2hTZXR0aW5ncxIsChJtaW5pbXVtX21lbW9yeV9taWIYASABKAVSEG1pbmltdW1NZW'
    '1vcnlNaWISLAoSbWF4aW11bV9tZW1vcnlfbWliGAIgASgFUhBtYXhpbXVtTWVtb3J5TWliEjUK'
    'BndpbmRvdxgDIAEoCzIdLnJlbGF1bmNoZXIudjEuV2luZG93U2V0dGluZ3NSBndpbmRvdxI1Cg'
    'ZzZXJ2ZXIYBCABKAsyHS5yZWxhdW5jaGVyLnYxLlNlcnZlclNldHRpbmdzUgZzZXJ2ZXISLgoT'
    'ZXh0cmFfanZtX2FyZ3VtZW50cxgFIAMoCVIRZXh0cmFKdm1Bcmd1bWVudHMSbAoVZW52aXJvbm'
    '1lbnRfdmFyaWFibGVzGAYgAygLMjcucmVsYXVuY2hlci52MS5MYXVuY2hTZXR0aW5ncy5FbnZp'
    'cm9ubWVudFZhcmlhYmxlc0VudHJ5UhRlbnZpcm9ubWVudFZhcmlhYmxlcxIsChJwcmVfbGF1bm'
    'NoX2NvbW1hbmQYByABKAlSEHByZUxhdW5jaENvbW1hbmQSKgoRcG9zdF9leGl0X2NvbW1hbmQY'
    'CCABKAlSD3Bvc3RFeGl0Q29tbWFuZBpHChlFbnZpcm9ubWVudFZhcmlhYmxlc0VudHJ5EhAKA2'
    'tleRgBIAEoCVIDa2V5EhQKBXZhbHVlGAIgASgJUgV2YWx1ZToCOAE=');

@$core.Deprecated('Use loaderDescriptor instead')
const Loader$json = {
  '1': 'Loader',
  '2': [
    {'1': 'uid', '3': 1, '4': 1, '5': 9, '10': 'uid'},
    {'1': 'name', '3': 2, '4': 1, '5': 9, '10': 'name'},
    {'1': 'version', '3': 3, '4': 1, '5': 9, '10': 'version'},
  ],
};

/// Descriptor for `Loader`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List loaderDescriptor = $convert.base64Decode(
    'CgZMb2FkZXISEAoDdWlkGAEgASgJUgN1aWQSEgoEbmFtZRgCIAEoCVIEbmFtZRIYCgd2ZXJzaW'
    '9uGAMgASgJUgd2ZXJzaW9u');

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
