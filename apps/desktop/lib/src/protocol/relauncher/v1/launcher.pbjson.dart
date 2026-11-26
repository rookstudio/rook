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

@$core.Deprecated('Use getInstanceRequestDescriptor instead')
const GetInstanceRequest$json = {
  '1': 'GetInstanceRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
  ],
};

/// Descriptor for `GetInstanceRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List getInstanceRequestDescriptor = $convert.base64Decode(
    'ChJHZXRJbnN0YW5jZVJlcXVlc3QSHwoLaW5zdGFuY2VfaWQYASABKAlSCmluc3RhbmNlSWQ=');

@$core.Deprecated('Use createOfflineAccountRequestDescriptor instead')
const CreateOfflineAccountRequest$json = {
  '1': 'CreateOfflineAccountRequest',
  '2': [
    {'1': 'username', '3': 1, '4': 1, '5': 9, '10': 'username'},
  ],
};

/// Descriptor for `CreateOfflineAccountRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List createOfflineAccountRequestDescriptor =
    $convert.base64Decode(
        'ChtDcmVhdGVPZmZsaW5lQWNjb3VudFJlcXVlc3QSGgoIdXNlcm5hbWUYASABKAlSCHVzZXJuYW'
        '1l');

@$core.Deprecated('Use createInstanceRequestDescriptor instead')
const CreateInstanceRequest$json = {
  '1': 'CreateInstanceRequest',
  '2': [
    {'1': 'name', '3': 1, '4': 1, '5': 9, '10': 'name'},
    {'1': 'game_version', '3': 2, '4': 1, '5': 9, '10': 'gameVersion'},
    {'1': 'loader', '3': 3, '4': 1, '5': 9, '10': 'loader'},
    {'1': 'loader_version', '3': 4, '4': 1, '5': 9, '10': 'loaderVersion'},
    {'1': 'account_id', '3': 5, '4': 1, '5': 9, '10': 'accountId'},
  ],
};

/// Descriptor for `CreateInstanceRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List createInstanceRequestDescriptor = $convert.base64Decode(
    'ChVDcmVhdGVJbnN0YW5jZVJlcXVlc3QSEgoEbmFtZRgBIAEoCVIEbmFtZRIhCgxnYW1lX3Zlcn'
    'Npb24YAiABKAlSC2dhbWVWZXJzaW9uEhYKBmxvYWRlchgDIAEoCVIGbG9hZGVyEiUKDmxvYWRl'
    'cl92ZXJzaW9uGAQgASgJUg1sb2FkZXJWZXJzaW9uEh0KCmFjY291bnRfaWQYBSABKAlSCWFjY2'
    '91bnRJZA==');

@$core.Deprecated('Use listLoaderVersionsRequestDescriptor instead')
const ListLoaderVersionsRequest$json = {
  '1': 'ListLoaderVersionsRequest',
  '2': [
    {'1': 'loader', '3': 1, '4': 1, '5': 9, '10': 'loader'},
    {'1': 'minecraft', '3': 2, '4': 1, '5': 9, '10': 'minecraft'},
  ],
};

/// Descriptor for `ListLoaderVersionsRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List listLoaderVersionsRequestDescriptor =
    $convert.base64Decode(
        'ChlMaXN0TG9hZGVyVmVyc2lvbnNSZXF1ZXN0EhYKBmxvYWRlchgBIAEoCVIGbG9hZGVyEhwKCW'
        '1pbmVjcmFmdBgCIAEoCVIJbWluZWNyYWZ0');

@$core.Deprecated('Use loaderVersionListDescriptor instead')
const LoaderVersionList$json = {
  '1': 'LoaderVersionList',
  '2': [
    {'1': 'loader', '3': 1, '4': 1, '5': 9, '10': 'loader'},
    {'1': 'minecraft', '3': 2, '4': 1, '5': 9, '10': 'minecraft'},
    {
      '1': 'versions',
      '3': 3,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.LoaderVersion',
      '10': 'versions'
    },
  ],
};

/// Descriptor for `LoaderVersionList`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List loaderVersionListDescriptor = $convert.base64Decode(
    'ChFMb2FkZXJWZXJzaW9uTGlzdBIWCgZsb2FkZXIYASABKAlSBmxvYWRlchIcCgltaW5lY3JhZn'
    'QYAiABKAlSCW1pbmVjcmFmdBI4Cgh2ZXJzaW9ucxgDIAMoCzIcLnJlbGF1bmNoZXIudjEuTG9h'
    'ZGVyVmVyc2lvblIIdmVyc2lvbnM=');

@$core.Deprecated('Use loaderVersionDescriptor instead')
const LoaderVersion$json = {
  '1': 'LoaderVersion',
  '2': [
    {'1': 'loader', '3': 1, '4': 1, '5': 9, '10': 'loader'},
    {'1': 'uid', '3': 2, '4': 1, '5': 9, '10': 'uid'},
    {'1': 'version', '3': 3, '4': 1, '5': 9, '10': 'version'},
    {'1': 'name', '3': 4, '4': 1, '5': 9, '10': 'name'},
    {'1': 'release_type', '3': 5, '4': 1, '5': 9, '10': 'releaseType'},
    {'1': 'release_time', '3': 6, '4': 1, '5': 9, '10': 'releaseTime'},
    {
      '1': 'minecraft_compatibility',
      '3': 7,
      '4': 1,
      '5': 9,
      '10': 'minecraftCompatibility'
    },
    {'1': 'recommended', '3': 8, '4': 1, '5': 8, '10': 'recommended'},
    {'1': 'supported', '3': 9, '4': 1, '5': 8, '10': 'supported'},
  ],
};

/// Descriptor for `LoaderVersion`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List loaderVersionDescriptor = $convert.base64Decode(
    'Cg1Mb2FkZXJWZXJzaW9uEhYKBmxvYWRlchgBIAEoCVIGbG9hZGVyEhAKA3VpZBgCIAEoCVIDdW'
    'lkEhgKB3ZlcnNpb24YAyABKAlSB3ZlcnNpb24SEgoEbmFtZRgEIAEoCVIEbmFtZRIhCgxyZWxl'
    'YXNlX3R5cGUYBSABKAlSC3JlbGVhc2VUeXBlEiEKDHJlbGVhc2VfdGltZRgGIAEoCVILcmVsZW'
    'FzZVRpbWUSNwoXbWluZWNyYWZ0X2NvbXBhdGliaWxpdHkYByABKAlSFm1pbmVjcmFmdENvbXBh'
    'dGliaWxpdHkSIAoLcmVjb21tZW5kZWQYCCABKAhSC3JlY29tbWVuZGVkEhwKCXN1cHBvcnRlZB'
    'gJIAEoCFIJc3VwcG9ydGVk');

@$core.Deprecated('Use selectInstanceRequestDescriptor instead')
const SelectInstanceRequest$json = {
  '1': 'SelectInstanceRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
  ],
};

/// Descriptor for `SelectInstanceRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List selectInstanceRequestDescriptor = $convert.base64Decode(
    'ChVTZWxlY3RJbnN0YW5jZVJlcXVlc3QSHwoLaW5zdGFuY2VfaWQYASABKAlSCmluc3RhbmNlSW'
    'Q=');

@$core.Deprecated('Use deleteInstanceRequestDescriptor instead')
const DeleteInstanceRequest$json = {
  '1': 'DeleteInstanceRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'confirmed', '3': 2, '4': 1, '5': 8, '10': 'confirmed'},
  ],
};

/// Descriptor for `DeleteInstanceRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List deleteInstanceRequestDescriptor = $convert.base64Decode(
    'ChVEZWxldGVJbnN0YW5jZVJlcXVlc3QSHwoLaW5zdGFuY2VfaWQYASABKAlSCmluc3RhbmNlSW'
    'QSHAoJY29uZmlybWVkGAIgASgIUgljb25maXJtZWQ=');

@$core.Deprecated('Use deleteInstanceResponseDescriptor instead')
const DeleteInstanceResponse$json = {
  '1': 'DeleteInstanceResponse',
  '2': [
    {'1': 'deleted', '3': 1, '4': 1, '5': 8, '10': 'deleted'},
  ],
};

/// Descriptor for `DeleteInstanceResponse`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List deleteInstanceResponseDescriptor =
    $convert.base64Decode(
        'ChZEZWxldGVJbnN0YW5jZVJlc3BvbnNlEhgKB2RlbGV0ZWQYASABKAhSB2RlbGV0ZWQ=');

@$core.Deprecated('Use listModsRequestDescriptor instead')
const ListModsRequest$json = {
  '1': 'ListModsRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
  ],
};

/// Descriptor for `ListModsRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List listModsRequestDescriptor = $convert.base64Decode(
    'Cg9MaXN0TW9kc1JlcXVlc3QSHwoLaW5zdGFuY2VfaWQYASABKAlSCmluc3RhbmNlSWQ=');

@$core.Deprecated('Use modListDescriptor instead')
const ModList$json = {
  '1': 'ModList',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
    {
      '1': 'mods',
      '3': 2,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.Mod',
      '10': 'mods'
    },
  ],
};

/// Descriptor for `ModList`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List modListDescriptor = $convert.base64Decode(
    'CgdNb2RMaXN0Eh8KC2luc3RhbmNlX2lkGAEgASgJUgppbnN0YW5jZUlkEiYKBG1vZHMYAiADKA'
    'syEi5yZWxhdW5jaGVyLnYxLk1vZFIEbW9kcw==');

@$core.Deprecated('Use modDescriptor instead')
const Mod$json = {
  '1': 'Mod',
  '2': [
    {'1': 'provider', '3': 1, '4': 1, '5': 9, '10': 'provider'},
    {'1': 'project_id', '3': 2, '4': 1, '5': 9, '10': 'projectId'},
    {'1': 'enabled', '3': 3, '4': 1, '5': 8, '10': 'enabled'},
    {'1': 'version', '3': 4, '4': 1, '5': 9, '10': 'version'},
  ],
};

/// Descriptor for `Mod`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List modDescriptor = $convert.base64Decode(
    'CgNNb2QSGgoIcHJvdmlkZXIYASABKAlSCHByb3ZpZGVyEh0KCnByb2plY3RfaWQYAiABKAlSCX'
    'Byb2plY3RJZBIYCgdlbmFibGVkGAMgASgIUgdlbmFibGVkEhgKB3ZlcnNpb24YBCABKAlSB3Zl'
    'cnNpb24=');

@$core.Deprecated('Use searchModsRequestDescriptor instead')
const SearchModsRequest$json = {
  '1': 'SearchModsRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'query', '3': 2, '4': 1, '5': 9, '10': 'query'},
  ],
};

/// Descriptor for `SearchModsRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List searchModsRequestDescriptor = $convert.base64Decode(
    'ChFTZWFyY2hNb2RzUmVxdWVzdBIfCgtpbnN0YW5jZV9pZBgBIAEoCVIKaW5zdGFuY2VJZBIUCg'
    'VxdWVyeRgCIAEoCVIFcXVlcnk=');

@$core.Deprecated('Use modSearchResultDescriptor instead')
const ModSearchResult$json = {
  '1': 'ModSearchResult',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'query', '3': 2, '4': 1, '5': 9, '10': 'query'},
    {
      '1': 'mods',
      '3': 3,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.ModHit',
      '10': 'mods'
    },
  ],
};

/// Descriptor for `ModSearchResult`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List modSearchResultDescriptor = $convert.base64Decode(
    'Cg9Nb2RTZWFyY2hSZXN1bHQSHwoLaW5zdGFuY2VfaWQYASABKAlSCmluc3RhbmNlSWQSFAoFcX'
    'VlcnkYAiABKAlSBXF1ZXJ5EikKBG1vZHMYAyADKAsyFS5yZWxhdW5jaGVyLnYxLk1vZEhpdFIE'
    'bW9kcw==');

@$core.Deprecated('Use modHitDescriptor instead')
const ModHit$json = {
  '1': 'ModHit',
  '2': [
    {'1': 'provider', '3': 1, '4': 1, '5': 9, '10': 'provider'},
    {'1': 'project_id', '3': 2, '4': 1, '5': 9, '10': 'projectId'},
    {'1': 'title', '3': 3, '4': 1, '5': 9, '10': 'title'},
    {'1': 'summary', '3': 4, '4': 1, '5': 9, '10': 'summary'},
  ],
};

/// Descriptor for `ModHit`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List modHitDescriptor = $convert.base64Decode(
    'CgZNb2RIaXQSGgoIcHJvdmlkZXIYASABKAlSCHByb3ZpZGVyEh0KCnByb2plY3RfaWQYAiABKA'
    'lSCXByb2plY3RJZBIUCgV0aXRsZRgDIAEoCVIFdGl0bGUSGAoHc3VtbWFyeRgEIAEoCVIHc3Vt'
    'bWFyeQ==');

@$core.Deprecated('Use addModRequestDescriptor instead')
const AddModRequest$json = {
  '1': 'AddModRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'provider', '3': 2, '4': 1, '5': 9, '10': 'provider'},
    {'1': 'project_id', '3': 3, '4': 1, '5': 9, '10': 'projectId'},
    {'1': 'version', '3': 4, '4': 1, '5': 9, '10': 'version'},
  ],
};

/// Descriptor for `AddModRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List addModRequestDescriptor = $convert.base64Decode(
    'Cg1BZGRNb2RSZXF1ZXN0Eh8KC2luc3RhbmNlX2lkGAEgASgJUgppbnN0YW5jZUlkEhoKCHByb3'
    'ZpZGVyGAIgASgJUghwcm92aWRlchIdCgpwcm9qZWN0X2lkGAMgASgJUglwcm9qZWN0SWQSGAoH'
    'dmVyc2lvbhgEIAEoCVIHdmVyc2lvbg==');

@$core.Deprecated('Use removeModRequestDescriptor instead')
const RemoveModRequest$json = {
  '1': 'RemoveModRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'provider', '3': 2, '4': 1, '5': 9, '10': 'provider'},
    {'1': 'project_id', '3': 3, '4': 1, '5': 9, '10': 'projectId'},
  ],
};

/// Descriptor for `RemoveModRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List removeModRequestDescriptor = $convert.base64Decode(
    'ChBSZW1vdmVNb2RSZXF1ZXN0Eh8KC2luc3RhbmNlX2lkGAEgASgJUgppbnN0YW5jZUlkEhoKCH'
    'Byb3ZpZGVyGAIgASgJUghwcm92aWRlchIdCgpwcm9qZWN0X2lkGAMgASgJUglwcm9qZWN0SWQ=');

@$core.Deprecated('Use setModEnabledRequestDescriptor instead')
const SetModEnabledRequest$json = {
  '1': 'SetModEnabledRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'provider', '3': 2, '4': 1, '5': 9, '10': 'provider'},
    {'1': 'project_id', '3': 3, '4': 1, '5': 9, '10': 'projectId'},
    {'1': 'enabled', '3': 4, '4': 1, '5': 8, '10': 'enabled'},
  ],
};

/// Descriptor for `SetModEnabledRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List setModEnabledRequestDescriptor = $convert.base64Decode(
    'ChRTZXRNb2RFbmFibGVkUmVxdWVzdBIfCgtpbnN0YW5jZV9pZBgBIAEoCVIKaW5zdGFuY2VJZB'
    'IaCghwcm92aWRlchgCIAEoCVIIcHJvdmlkZXISHQoKcHJvamVjdF9pZBgDIAEoCVIJcHJvamVj'
    'dElkEhgKB2VuYWJsZWQYBCABKAhSB2VuYWJsZWQ=');

@$core.Deprecated('Use updateModsRequestDescriptor instead')
const UpdateModsRequest$json = {
  '1': 'UpdateModsRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
  ],
};

/// Descriptor for `UpdateModsRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List updateModsRequestDescriptor = $convert.base64Decode(
    'ChFVcGRhdGVNb2RzUmVxdWVzdBIfCgtpbnN0YW5jZV9pZBgBIAEoCVIKaW5zdGFuY2VJZA==');

@$core.Deprecated('Use planInstallRequestDescriptor instead')
const PlanInstallRequest$json = {
  '1': 'PlanInstallRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
  ],
};

/// Descriptor for `PlanInstallRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List planInstallRequestDescriptor = $convert.base64Decode(
    'ChJQbGFuSW5zdGFsbFJlcXVlc3QSHwoLaW5zdGFuY2VfaWQYASABKAlSCmluc3RhbmNlSWQ=');

@$core.Deprecated('Use startInstallRequestDescriptor instead')
const StartInstallRequest$json = {
  '1': 'StartInstallRequest',
  '2': [
    {'1': 'plan_id', '3': 1, '4': 1, '5': 9, '10': 'planId'},
    {'1': 'instance_id', '3': 2, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'allow_sources', '3': 3, '4': 3, '5': 9, '10': 'allowSources'},
    {'1': 'allow_all_sources', '3': 4, '4': 1, '5': 8, '10': 'allowAllSources'},
  ],
};

/// Descriptor for `StartInstallRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List startInstallRequestDescriptor = $convert.base64Decode(
    'ChNTdGFydEluc3RhbGxSZXF1ZXN0EhcKB3BsYW5faWQYASABKAlSBnBsYW5JZBIfCgtpbnN0YW'
    '5jZV9pZBgCIAEoCVIKaW5zdGFuY2VJZBIjCg1hbGxvd19zb3VyY2VzGAMgAygJUgxhbGxvd1Nv'
    'dXJjZXMSKgoRYWxsb3dfYWxsX3NvdXJjZXMYBCABKAhSD2FsbG93QWxsU291cmNlcw==');

@$core.Deprecated('Use startLaunchRequestDescriptor instead')
const StartLaunchRequest$json = {
  '1': 'StartLaunchRequest',
  '2': [
    {'1': 'instance_id', '3': 1, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'allow_launch', '3': 2, '4': 1, '5': 8, '10': 'allowLaunch'},
  ],
};

/// Descriptor for `StartLaunchRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List startLaunchRequestDescriptor = $convert.base64Decode(
    'ChJTdGFydExhdW5jaFJlcXVlc3QSHwoLaW5zdGFuY2VfaWQYASABKAlSCmluc3RhbmNlSWQSIQ'
    'oMYWxsb3dfbGF1bmNoGAIgASgIUgthbGxvd0xhdW5jaA==');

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

@$core.Deprecated('Use respondPromptRequestDescriptor instead')
const RespondPromptRequest$json = {
  '1': 'RespondPromptRequest',
  '2': [
    {'1': 'prompt_id', '3': 1, '4': 1, '5': 9, '10': 'promptId'},
    {'1': 'confirmed', '3': 2, '4': 1, '5': 8, '10': 'confirmed'},
    {'1': 'value', '3': 3, '4': 1, '5': 9, '10': 'value'},
    {'1': 'selected_index', '3': 4, '4': 1, '5': 5, '10': 'selectedIndex'},
  ],
};

/// Descriptor for `RespondPromptRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List respondPromptRequestDescriptor = $convert.base64Decode(
    'ChRSZXNwb25kUHJvbXB0UmVxdWVzdBIbCglwcm9tcHRfaWQYASABKAlSCHByb21wdElkEhwKCW'
    'NvbmZpcm1lZBgCIAEoCFIJY29uZmlybWVkEhQKBXZhbHVlGAMgASgJUgV2YWx1ZRIlCg5zZWxl'
    'Y3RlZF9pbmRleBgEIAEoBVINc2VsZWN0ZWRJbmRleA==');

@$core.Deprecated('Use respondPromptResponseDescriptor instead')
const RespondPromptResponse$json = {
  '1': 'RespondPromptResponse',
  '2': [
    {'1': 'accepted', '3': 1, '4': 1, '5': 8, '10': 'accepted'},
  ],
};

/// Descriptor for `RespondPromptResponse`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List respondPromptResponseDescriptor =
    $convert.base64Decode(
        'ChVSZXNwb25kUHJvbXB0UmVzcG9uc2USGgoIYWNjZXB0ZWQYASABKAhSCGFjY2VwdGVk');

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
  ],
};

/// Descriptor for `Game`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List gameDescriptor = $convert.base64Decode(
    'CgRHYW1lEg4KAmlkGAEgASgJUgJpZBISCgRuYW1lGAIgASgJUgRuYW1lEhQKBXJlYWR5GAMgAS'
    'gIUgVyZWFkeRIYCgdzdW1tYXJ5GAQgASgJUgdzdW1tYXJ5EhIKBG5leHQYBSABKAlSBG5leHQS'
    'KQoFc3RlcHMYBiADKAsyEy5yZWxhdW5jaGVyLnYxLlN0ZXBSBXN0ZXBzEi4KE3NlbGVjdGVkX2'
    'FjY291bnRfaWQYByABKAlSEXNlbGVjdGVkQWNjb3VudElkEjAKFHNlbGVjdGVkX2luc3RhbmNl'
    'X2lkGAggASgJUhJzZWxlY3RlZEluc3RhbmNlSWQSNQoJaW5zdGFuY2VzGAkgAygLMhcucmVsYX'
    'VuY2hlci52MS5JbnN0YW5jZVIJaW5zdGFuY2Vz');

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

@$core.Deprecated('Use installPlanDescriptor instead')
const InstallPlan$json = {
  '1': 'InstallPlan',
  '2': [
    {'1': 'plan_id', '3': 1, '4': 1, '5': 9, '10': 'planId'},
    {'1': 'instance_id', '3': 2, '4': 1, '5': 9, '10': 'instanceId'},
    {'1': 'network_bytes', '3': 3, '4': 1, '5': 3, '10': 'networkBytes'},
    {
      '1': 'sources',
      '3': 4,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.Source',
      '10': 'sources'
    },
    {
      '1': 'stages',
      '3': 5,
      '4': 3,
      '5': 11,
      '6': '.relauncher.v1.Stage',
      '10': 'stages'
    },
  ],
};

/// Descriptor for `InstallPlan`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List installPlanDescriptor = $convert.base64Decode(
    'CgtJbnN0YWxsUGxhbhIXCgdwbGFuX2lkGAEgASgJUgZwbGFuSWQSHwoLaW5zdGFuY2VfaWQYAi'
    'ABKAlSCmluc3RhbmNlSWQSIwoNbmV0d29ya19ieXRlcxgDIAEoA1IMbmV0d29ya0J5dGVzEi8K'
    'B3NvdXJjZXMYBCADKAsyFS5yZWxhdW5jaGVyLnYxLlNvdXJjZVIHc291cmNlcxIsCgZzdGFnZX'
    'MYBSADKAsyFC5yZWxhdW5jaGVyLnYxLlN0YWdlUgZzdGFnZXM=');

@$core.Deprecated('Use sourceDescriptor instead')
const Source$json = {
  '1': 'Source',
  '2': [
    {'1': 'kind', '3': 1, '4': 1, '5': 9, '10': 'kind'},
    {'1': 'prefix', '3': 2, '4': 1, '5': 9, '10': 'prefix'},
    {'1': 'purpose', '3': 3, '4': 1, '5': 9, '10': 'purpose'},
  ],
};

/// Descriptor for `Source`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List sourceDescriptor = $convert.base64Decode(
    'CgZTb3VyY2USEgoEa2luZBgBIAEoCVIEa2luZBIWCgZwcmVmaXgYAiABKAlSBnByZWZpeBIYCg'
    'dwdXJwb3NlGAMgASgJUgdwdXJwb3Nl');

@$core.Deprecated('Use stageDescriptor instead')
const Stage$json = {
  '1': 'Stage',
  '2': [
    {'1': 'stage', '3': 1, '4': 1, '5': 5, '10': 'stage'},
    {'1': 'steps', '3': 2, '4': 1, '5': 5, '10': 'steps'},
    {'1': 'payload_bytes', '3': 3, '4': 1, '5': 3, '10': 'payloadBytes'},
    {'1': 'irreversible', '3': 4, '4': 1, '5': 8, '10': 'irreversible'},
    {'1': 'consent', '3': 5, '4': 1, '5': 9, '10': 'consent'},
    {'1': 'refusal_codes', '3': 6, '4': 3, '5': 9, '10': 'refusalCodes'},
  ],
};

/// Descriptor for `Stage`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List stageDescriptor = $convert.base64Decode(
    'CgVTdGFnZRIUCgVzdGFnZRgBIAEoBVIFc3RhZ2USFAoFc3RlcHMYAiABKAVSBXN0ZXBzEiMKDX'
    'BheWxvYWRfYnl0ZXMYAyABKANSDHBheWxvYWRCeXRlcxIiCgxpcnJldmVyc2libGUYBCABKAhS'
    'DGlycmV2ZXJzaWJsZRIYCgdjb25zZW50GAUgASgJUgdjb25zZW50EiMKDXJlZnVzYWxfY29kZX'
    'MYBiADKAlSDHJlZnVzYWxDb2Rlcw==');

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
      '1': 'prompt',
      '3': 12,
      '4': 1,
      '5': 11,
      '6': '.relauncher.v1.PromptRequest',
      '9': 0,
      '10': 'prompt'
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
  ],
  '8': [
    {'1': 'kind'},
  ],
};

/// Descriptor for `Event`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List eventDescriptor = $convert.base64Decode(
    'CgVFdmVudBIhCgxvcGVyYXRpb25faWQYASABKAlSC29wZXJhdGlvbklkEhoKCHNlcXVlbmNlGA'
    'IgASgDUghzZXF1ZW5jZRIkCg5vY2N1cnJlZF9hdF9tcxgDIAEoA1IMb2NjdXJyZWRBdE1zEjUK'
    'CHByb2dyZXNzGAogASgLMhcucmVsYXVuY2hlci52MS5Qcm9ncmVzc0gAUghwcm9ncmVzcxIqCg'
    'Nsb2cYCyABKAsyFi5yZWxhdW5jaGVyLnYxLkxvZ0xpbmVIAFIDbG9nEjYKBnByb21wdBgMIAEo'
    'CzIcLnJlbGF1bmNoZXIudjEuUHJvbXB0UmVxdWVzdEgAUgZwcm9tcHQSPgoIZmluaXNoZWQYDS'
    'ABKAsyIC5yZWxhdW5jaGVyLnYxLk9wZXJhdGlvbkZpbmlzaGVkSABSCGZpbmlzaGVkEjgKB2Nv'
    'bW1hbmQYDiABKAsyHC5yZWxhdW5jaGVyLnYxLkNvbW1hbmRSZXN1bHRIAFIHY29tbWFuZEIGCg'
    'RraW5k');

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

@$core.Deprecated('Use promptRequestDescriptor instead')
const PromptRequest$json = {
  '1': 'PromptRequest',
  '2': [
    {'1': 'prompt_id', '3': 1, '4': 1, '5': 9, '10': 'promptId'},
    {'1': 'kind', '3': 2, '4': 1, '5': 9, '10': 'kind'},
    {'1': 'question', '3': 3, '4': 1, '5': 9, '10': 'question'},
    {'1': 'options', '3': 4, '4': 3, '5': 9, '10': 'options'},
    {'1': 'default_value', '3': 5, '4': 1, '5': 9, '10': 'defaultValue'},
  ],
};

/// Descriptor for `PromptRequest`. Decode as a `google.protobuf.DescriptorProto`.
final $typed_data.Uint8List promptRequestDescriptor = $convert.base64Decode(
    'Cg1Qcm9tcHRSZXF1ZXN0EhsKCXByb21wdF9pZBgBIAEoCVIIcHJvbXB0SWQSEgoEa2luZBgCIA'
    'EoCVIEa2luZBIaCghxdWVzdGlvbhgDIAEoCVIIcXVlc3Rpb24SGAoHb3B0aW9ucxgEIAMoCVIH'
    'b3B0aW9ucxIjCg1kZWZhdWx0X3ZhbHVlGAUgASgJUgxkZWZhdWx0VmFsdWU=');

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
