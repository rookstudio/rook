// GENERATED CODE - DO NOT EDIT BY HAND.
// Regenerate with scripts/check-gui-payloads.sh --write.
// ignore_for_file: constant_identifier_names, unused_element, avoid_init_to_null

/// Decodes one declared payload by its contract name.
Object? decodeTypedPayload(String type, Map<String, dynamic> json) {
  switch (type) {
    case 'CompletionCacheStatus':
      return CompletionCacheStatus.fromJson(json);
    case 'ContentApplyResult':
      return ContentApplyResult.fromJson(json);
    case 'ContentArchiveInstallPlan':
      return ContentArchiveInstallPlan.fromJson(json);
    case 'ContentCollectionPlan':
      return ContentCollectionPlan.fromJson(json);
    case 'ContentDeploymentIngestResult':
      return ContentDeploymentIngestResult.fromJson(json);
    case 'ContentDeploymentPlan':
      return ContentDeploymentPlan.fromJson(json);
    case 'ContentDeploymentResult':
      return ContentDeploymentResult.fromJson(json);
    case 'ContentDeploymentState':
      return ContentDeploymentState.fromJson(json);
    case 'ContentDownloadItem':
      return ContentDownloadItem.fromJson(json);
    case 'ContentDownloadList':
      return ContentDownloadList.fromJson(json);
    case 'ContentFomodPlan':
      return ContentFomodPlan.fromJson(json);
    case 'ContentProfile':
      return ContentProfile.fromJson(json);
    case 'ContentResolution':
      return ContentResolution.fromJson(json);
    case 'ContentStoreRebalance':
      return ContentStoreRebalance.fromJson(json);
    case 'ContentStoreRelocation':
      return ContentStoreRelocation.fromJson(json);
    case 'ContentStoreUsage':
      return ContentStoreUsage.fromJson(json);
    case 'ContentStoreVerification':
      return ContentStoreVerification.fromJson(json);
    case 'DiagnosticReport':
      return DiagnosticReport.fromJson(json);
    case 'GameStats':
      return GameStats.fromJson(json);
    case 'GameUpdateCheck':
      return GameUpdateCheck.fromJson(json);
    case 'GameUpdateResult':
      return GameUpdateResult.fromJson(json);
    case 'GameVerifyResult':
      return GameVerifyResult.fromJson(json);
    case 'LauncherAccountBindingsView':
      return LauncherAccountBindingsView.fromJson(json);
    case 'LauncherAccountList':
      return LauncherAccountList.fromJson(json);
    case 'LauncherCaptureList':
      return LauncherCaptureList.fromJson(json);
    case 'LauncherCaptureShareView':
      return LauncherCaptureShareView.fromJson(json);
    case 'LauncherCaptureView':
      return LauncherCaptureView.fromJson(json);
    case 'LauncherCommandCatalog':
      return LauncherCommandCatalog.fromJson(json);
    case 'LauncherContentDeploymentVerification':
      return LauncherContentDeploymentVerification.fromJson(json);
    case 'LauncherContentPackageList':
      return LauncherContentPackageList.fromJson(json);
    case 'LauncherContentProfileList':
      return LauncherContentProfileList.fromJson(json);
    case 'LauncherContentUpdateApplyView':
      return LauncherContentUpdateApplyView.fromJson(json);
    case 'LauncherContentUpdateList':
      return LauncherContentUpdateList.fromJson(json);
    case 'LauncherContentUpdateView':
      return LauncherContentUpdateView.fromJson(json);
    case 'LauncherDaemonStatusView':
      return LauncherDaemonStatusView.fromJson(json);
    case 'LauncherDoctorView':
      return LauncherDoctorView.fromJson(json);
    case 'LauncherGameList':
      return LauncherGameList.fromJson(json);
    case 'LauncherGameTargetCheckpointList':
      return LauncherGameTargetCheckpointList.fromJson(json);
    case 'LauncherGameTargetCheckpointView':
      return LauncherGameTargetCheckpointView.fromJson(json);
    case 'LauncherGameTargetList':
      return LauncherGameTargetList.fromJson(json);
    case 'LauncherGameTargetView':
      return LauncherGameTargetView.fromJson(json);
    case 'LauncherGameUpdateList':
      return LauncherGameUpdateList.fromJson(json);
    case 'LauncherGameUpdatePolicyView':
      return LauncherGameUpdatePolicyView.fromJson(json);
    case 'LauncherGameVersionList':
      return LauncherGameVersionList.fromJson(json);
    case 'LauncherOperationListView':
      return LauncherOperationListView.fromJson(json);
    case 'LauncherOverview':
      return LauncherOverview.fromJson(json);
    case 'LauncherSaveSetList':
      return LauncherSaveSetList.fromJson(json);
    case 'LauncherServerBrowserList':
      return LauncherServerBrowserList.fromJson(json);
    case 'LauncherSettingView':
      return LauncherSettingView.fromJson(json);
    case 'LauncherSettingsList':
      return LauncherSettingsList.fromJson(json);
    case 'LauncherShareCheckView':
      return LauncherShareCheckView.fromJson(json);
    case 'LauncherShareCodeView':
      return LauncherShareCodeView.fromJson(json);
    case 'LauncherShareImportView':
      return LauncherShareImportView.fromJson(json);
    case 'LauncherSharePreviewView':
      return LauncherSharePreviewView.fromJson(json);
    case 'LauncherShareProfileList':
      return LauncherShareProfileList.fromJson(json);
    case 'LauncherShareProfileView':
      return LauncherShareProfileView.fromJson(json);
    case 'LauncherSharePublishView':
      return LauncherSharePublishView.fromJson(json);
    case 'LauncherShareRollbackView':
      return LauncherShareRollbackView.fromJson(json);
    case 'LauncherShareSyncView':
      return LauncherShareSyncView.fromJson(json);
    case 'LauncherShareTargetList':
      return LauncherShareTargetList.fromJson(json);
    case 'LauncherUpdateApplyView':
      return LauncherUpdateApplyView.fromJson(json);
    case 'LauncherUpdateRollbackView':
      return LauncherUpdateRollbackView.fromJson(json);
    case 'LauncherUpdateView':
      return LauncherUpdateView.fromJson(json);
    case 'ModuleAuditView':
      return ModuleAuditView.fromJson(json);
    case 'ModuleCheckView':
      return ModuleCheckView.fromJson(json);
    case 'ModuleListView':
      return ModuleListView.fromJson(json);
    case 'ModulePackView':
      return ModulePackView.fromJson(json);
    case 'ModuleRegistryCheckView':
      return ModuleRegistryCheckView.fromJson(json);
    case 'ModuleRegistryInstallView':
      return ModuleRegistryInstallView.fromJson(json);
    case 'ModuleRegistryUpdateView':
      return ModuleRegistryUpdateView.fromJson(json);
    case 'ModuleRegistryView':
      return ModuleRegistryView.fromJson(json);
    case 'ModuleSchemaView':
      return ModuleSchemaView.fromJson(json);
    case 'ModuleShowView':
      return ModuleShowView.fromJson(json);
    case 'PackFeedInstall':
      return PackFeedInstall.fromJson(json);
    case 'PlaySessionList':
      return PlaySessionList.fromJson(json);
    case 'PlayStatsClearView':
      return PlayStatsClearView.fromJson(json);
    case 'PlayStatsExportView':
      return PlayStatsExportView.fromJson(json);
    case 'PlayStatsSummary':
      return PlayStatsSummary.fromJson(json);
    case 'SaveRestore':
      return SaveRestore.fromJson(json);
    case 'SaveSnapshot':
      return SaveSnapshot.fromJson(json);
    default:
      return null;
  }
}

/// The schema version each payload root declares.
const Map<String, int> payloadSchemaVersions = {
  'CompletionCacheStatus': 2,
  'ContentApplyResult': 2,
  'ContentArchiveInstallPlan': 2,
  'ContentCollectionPlan': 2,
  'ContentDeploymentIngestResult': 2,
  'ContentDeploymentPlan': 2,
  'ContentDeploymentResult': 2,
  'ContentDeploymentState': 2,
  'ContentDownloadItem': 2,
  'ContentDownloadList': 2,
  'ContentFomodPlan': 2,
  'ContentProfile': 2,
  'ContentResolution': 2,
  'ContentStoreRebalance': 2,
  'ContentStoreRelocation': 2,
  'ContentStoreUsage': 2,
  'ContentStoreVerification': 2,
  'DiagnosticReport': 2,
  'GameStats': 2,
  'GameUpdateCheck': 2,
  'GameUpdateResult': 2,
  'GameVerifyResult': 2,
  'LauncherAccountBindingsView': 2,
  'LauncherAccountList': 2,
  'LauncherCaptureList': 2,
  'LauncherCaptureShareView': 2,
  'LauncherCaptureView': 2,
  'LauncherCommandCatalog': 2,
  'LauncherContentDeploymentVerification': 2,
  'LauncherContentPackageList': 2,
  'LauncherContentProfileList': 2,
  'LauncherContentUpdateApplyView': 2,
  'LauncherContentUpdateList': 2,
  'LauncherContentUpdateView': 2,
  'LauncherDaemonStatusView': 2,
  'LauncherDoctorView': 2,
  'LauncherGameList': 2,
  'LauncherGameTargetCheckpointList': 2,
  'LauncherGameTargetCheckpointView': 2,
  'LauncherGameTargetList': 2,
  'LauncherGameTargetView': 2,
  'LauncherGameUpdateList': 2,
  'LauncherGameUpdatePolicyView': 2,
  'LauncherGameVersionList': 2,
  'LauncherOperationListView': 2,
  'LauncherOverview': 2,
  'LauncherSaveSetList': 2,
  'LauncherServerBrowserList': 2,
  'LauncherSettingView': 2,
  'LauncherSettingsList': 2,
  'LauncherShareCheckView': 2,
  'LauncherShareCodeView': 2,
  'LauncherShareImportView': 2,
  'LauncherSharePreviewView': 2,
  'LauncherShareProfileList': 2,
  'LauncherShareProfileView': 2,
  'LauncherSharePublishView': 2,
  'LauncherShareRollbackView': 2,
  'LauncherShareSyncView': 2,
  'LauncherShareTargetList': 2,
  'LauncherUpdateApplyView': 2,
  'LauncherUpdateRollbackView': 2,
  'LauncherUpdateView': 2,
  'ModuleAuditView': 2,
  'ModuleCheckView': 2,
  'ModuleListView': 2,
  'ModulePackView': 2,
  'ModuleRegistryCheckView': 2,
  'ModuleRegistryInstallView': 2,
  'ModuleRegistryUpdateView': 2,
  'ModuleRegistryView': 2,
  'ModuleSchemaView': 2,
  'ModuleShowView': 2,
  'PackFeedInstall': 2,
  'PlaySessionList': 2,
  'PlayStatsClearView': 2,
  'PlayStatsExportView': 2,
  'PlayStatsSummary': 2,
  'SaveRestore': 2,
  'SaveSnapshot': 2,
};

class CompletionCacheStatus {
  const CompletionCacheStatus({
    this.snapshotPath = '',
    this.exists = false,
    this.bytes = 0,
    this.modifiedUtc = null,
    this.fresh = false,
    this.revision = null,
    this.frontendOnPath = false,
  });
  final String snapshotPath;
  final bool exists;
  final int bytes;
  final String? modifiedUtc;
  final bool fresh;
  final String? revision;
  final bool frontendOnPath;

  factory CompletionCacheStatus.fromJson(Map<String, dynamic> json) =>
      CompletionCacheStatus(
        snapshotPath: _string(json['snapshotPath']),
        exists: _bool(json['exists']),
        bytes: _int(json['bytes']),
        modifiedUtc: _stringOrNull(json['modifiedUtc']),
        fresh: _bool(json['fresh']),
        revision: _stringOrNull(json['revision']),
        frontendOnPath: _bool(json['frontendOnPath']),
      );

  Map<String, dynamic> toJson() => {
        'snapshotPath': snapshotPath,
        'exists': exists,
        'bytes': bytes,
        'modifiedUtc': modifiedUtc,
        'fresh': fresh,
        'revision': revision,
        'frontendOnPath': frontendOnPath,
      };
}

class ContentApplyResult {
  const ContentApplyResult({
    this.applied = false,
    this.packages = const [],
    this.warnings = const [],
    this.next = null,
    this.nextCommand = null,
  });
  final bool applied;
  final List<ContentPackage> packages;
  final List<String> warnings;
  final String? next;
  final LauncherNextCommand? nextCommand;

  factory ContentApplyResult.fromJson(Map<String, dynamic> json) =>
      ContentApplyResult(
        applied: _bool(json['applied']),
        packages: _list(json['packages'], (item) => ContentPackage.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        next: _stringOrNull(json['next']),
        nextCommand: json['nextCommand'] == null ? null : LauncherNextCommand.fromJson(_object(json['nextCommand'])),
      );

  Map<String, dynamic> toJson() => {
        'applied': applied,
        'packages': [for (final item in packages) item.toJson()],
        'warnings': warnings,
        'next': next,
        'nextCommand': nextCommand?.toJson(),
      };
}

class ContentArchiveFile {
  const ContentArchiveFile({
    this.archivePath = '',
    required this.target,
    this.size = 0,
  });
  final String archivePath;
  final ContentFileTarget target;
  final int size;

  factory ContentArchiveFile.fromJson(Map<String, dynamic> json) =>
      ContentArchiveFile(
        archivePath: _string(json['archivePath']),
        target: ContentFileTarget.fromJson(_object(json['target'])),
        size: _int(json['size']),
      );

  Map<String, dynamic> toJson() => {
        'archivePath': archivePath,
        'target': target.toJson(),
        'size': size,
      };
}

class ContentArchiveInstallPlan {
  const ContentArchiveInstallPlan({
    this.gameId = '',
    this.instanceId = '',
    this.archivePath = '',
    this.archiveSha256 = '',
    this.planHash = '',
    this.canApply = false,
    this.files = const [],
    this.conflicts = const [],
    this.warnings = const [],
    this.choices = const {},
  });
  final String gameId;
  final String instanceId;
  final String archivePath;
  final String archiveSha256;
  final String planHash;
  final bool canApply;
  final List<ContentArchiveFile> files;
  final List<ContentFileConflict> conflicts;
  final List<String> warnings;
  final Map<String, String> choices;

  factory ContentArchiveInstallPlan.fromJson(Map<String, dynamic> json) =>
      ContentArchiveInstallPlan(
        gameId: _string(json['gameId']),
        instanceId: _string(json['instanceId']),
        archivePath: _string(json['archivePath']),
        archiveSha256: _string(json['archiveSha256']),
        planHash: _string(json['planHash']),
        canApply: _bool(json['canApply']),
        files: _list(json['files'], (item) => ContentArchiveFile.fromJson(_object(item))),
        conflicts: _list(json['conflicts'], (item) => ContentFileConflict.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        choices: _map(json['choices'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'archivePath': archivePath,
        'archiveSha256': archiveSha256,
        'planHash': planHash,
        'canApply': canApply,
        'files': [for (final item in files) item.toJson()],
        'conflicts': [for (final item in conflicts) item.toJson()],
        'warnings': warnings,
        'choices': choices,
      };
}

class ContentCollectionPhasePlan {
  const ContentCollectionPhasePlan({
    this.phase = '',
    this.entryIds = const [],
  });
  final String phase;
  final List<String> entryIds;

  factory ContentCollectionPhasePlan.fromJson(Map<String, dynamic> json) =>
      ContentCollectionPhasePlan(
        phase: _string(json['phase']),
        entryIds: _list(json['entryIds'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'phase': phase,
        'entryIds': entryIds,
      };
}

class ContentCollectionPlan {
  const ContentCollectionPlan({
    this.collectionId = '',
    this.gameId = '',
    this.canApply = false,
    this.phases = const [],
    this.conflicts = const [],
    this.warnings = const [],
    this.choices = const {},
  });
  final String collectionId;
  final String gameId;
  final bool canApply;
  final List<ContentCollectionPhasePlan> phases;
  final List<ContentFileConflict> conflicts;
  final List<String> warnings;
  final Map<String, String> choices;

  factory ContentCollectionPlan.fromJson(Map<String, dynamic> json) =>
      ContentCollectionPlan(
        collectionId: _string(json['collectionId']),
        gameId: _string(json['gameId']),
        canApply: _bool(json['canApply']),
        phases: _list(json['phases'], (item) => ContentCollectionPhasePlan.fromJson(_object(item))),
        conflicts: _list(json['conflicts'], (item) => ContentFileConflict.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        choices: _map(json['choices'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'collectionId': collectionId,
        'gameId': gameId,
        'canApply': canApply,
        'phases': [for (final item in phases) item.toJson()],
        'conflicts': [for (final item in conflicts) item.toJson()],
        'warnings': warnings,
        'choices': choices,
      };
}

class ContentConflict {
  const ContentConflict({
    this.packageId = '',
    this.kind = '',
    this.message = '',
  });
  final String packageId;
  final String kind;
  final String message;

  factory ContentConflict.fromJson(Map<String, dynamic> json) =>
      ContentConflict(
        packageId: _string(json['packageId']),
        kind: _string(json['kind']),
        message: _string(json['message']),
      );

  Map<String, dynamic> toJson() => {
        'packageId': packageId,
        'kind': kind,
        'message': message,
      };
}

class ContentDeploymentIngestResult {
  const ContentDeploymentIngestResult({
    this.applied = false,
    this.operationId = '',
    this.revision = null,
    this.adopted = 0,
    this.missing = 0,
    this.warnings = const [],
  });
  final bool applied;
  final String operationId;
  final String? revision;
  final int adopted;
  final int missing;
  final List<String> warnings;

  factory ContentDeploymentIngestResult.fromJson(Map<String, dynamic> json) =>
      ContentDeploymentIngestResult(
        applied: _bool(json['applied']),
        operationId: _string(json['operationId']),
        revision: _stringOrNull(json['revision']),
        adopted: _int(json['adopted']),
        missing: _int(json['missing']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'applied': applied,
        'operationId': operationId,
        'revision': revision,
        'adopted': adopted,
        'missing': missing,
        'warnings': warnings,
      };
}

class ContentDeploymentPlan {
  const ContentDeploymentPlan({
    this.instanceId = '',
    this.operationId = '',
    this.planHash = '',
    this.method = '',
    this.canApply = false,
    this.operations = const [],
    this.conflicts = const [],
    this.warnings = const [],
  });
  final String instanceId;
  final String operationId;
  final String planHash;
  final String method;
  final bool canApply;
  final List<ContentOperation> operations;
  final List<ContentFileConflict> conflicts;
  final List<String> warnings;

  factory ContentDeploymentPlan.fromJson(Map<String, dynamic> json) =>
      ContentDeploymentPlan(
        instanceId: _string(json['instanceId']),
        operationId: _string(json['operationId']),
        planHash: _string(json['planHash']),
        method: _string(json['method']),
        canApply: _bool(json['canApply']),
        operations: _list(json['operations'], (item) => ContentOperation.fromJson(_object(item))),
        conflicts: _list(json['conflicts'], (item) => ContentFileConflict.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'operationId': operationId,
        'planHash': planHash,
        'method': method,
        'canApply': canApply,
        'operations': [for (final item in operations) item.toJson()],
        'conflicts': [for (final item in conflicts) item.toJson()],
        'warnings': warnings,
      };
}

class ContentDeploymentResult {
  const ContentDeploymentResult({
    this.applied = false,
    this.operationId = '',
    this.revision = null,
    this.linked = 0,
    this.backedUp = 0,
    this.removed = 0,
    this.warnings = const [],
  });
  final bool applied;
  final String operationId;
  final String? revision;
  final int linked;
  final int backedUp;
  final int removed;
  final List<String> warnings;

  factory ContentDeploymentResult.fromJson(Map<String, dynamic> json) =>
      ContentDeploymentResult(
        applied: _bool(json['applied']),
        operationId: _string(json['operationId']),
        revision: _stringOrNull(json['revision']),
        linked: _int(json['linked']),
        backedUp: _int(json['backedUp']),
        removed: _int(json['removed']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'applied': applied,
        'operationId': operationId,
        'revision': revision,
        'linked': linked,
        'backedUp': backedUp,
        'removed': removed,
        'warnings': warnings,
      };
}

class ContentDeploymentState {
  const ContentDeploymentState({
    this.instanceId = '',
    this.revision = null,
    this.method = null,
    this.files = const [],
    this.conflicts = const [],
    this.warnings = const [],
  });
  final String instanceId;
  final String? revision;
  final String? method;
  final List<ContentFileState> files;
  final List<ContentFileConflict> conflicts;
  final List<String> warnings;

  factory ContentDeploymentState.fromJson(Map<String, dynamic> json) =>
      ContentDeploymentState(
        instanceId: _string(json['instanceId']),
        revision: _stringOrNull(json['revision']),
        method: _stringOrNull(json['method']),
        files: _list(json['files'], (item) => ContentFileState.fromJson(_object(item))),
        conflicts: _list(json['conflicts'], (item) => ContentFileConflict.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'revision': revision,
        'method': method,
        'files': [for (final item in files) item.toJson()],
        'conflicts': [for (final item in conflicts) item.toJson()],
        'warnings': warnings,
      };
}

class ContentDownloadItem {
  const ContentDownloadItem({
    this.id = '',
    this.url = '',
    this.destination = '',
    this.sha256 = '',
    this.expectedBytes = null,
    this.status = '',
    this.downloaded = 0,
    this.total = null,
    this.error = null,
    this.createdUtc = '',
    this.updatedUtc = '',
    this.aliases = const [],
  });
  final String id;
  final String url;
  final String destination;
  final String sha256;
  final int? expectedBytes;
  final String status;
  final int downloaded;
  final int? total;
  final String? error;
  final String createdUtc;
  final String updatedUtc;
  final List<String> aliases;

  factory ContentDownloadItem.fromJson(Map<String, dynamic> json) =>
      ContentDownloadItem(
        id: _string(json['id']),
        url: _string(json['url']),
        destination: _string(json['destination']),
        sha256: _string(json['sha256']),
        expectedBytes: _intOrNull(json['expectedBytes']),
        status: _string(json['status']),
        downloaded: _int(json['downloaded']),
        total: _intOrNull(json['total']),
        error: _stringOrNull(json['error']),
        createdUtc: _string(json['createdUtc']),
        updatedUtc: _string(json['updatedUtc']),
        aliases: _list(json['aliases'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'url': url,
        'destination': destination,
        'sha256': sha256,
        'expectedBytes': expectedBytes,
        'status': status,
        'downloaded': downloaded,
        'total': total,
        'error': error,
        'createdUtc': createdUtc,
        'updatedUtc': updatedUtc,
        'aliases': aliases,
      };
}

class ContentDownloadList {
  const ContentDownloadList({
    this.items = const [],
  });
  final List<ContentDownloadItem> items;

  factory ContentDownloadList.fromJson(Map<String, dynamic> json) =>
      ContentDownloadList(
        items: _list(json['items'], (item) => ContentDownloadItem.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'items': [for (final item in items) item.toJson()],
      };
}

class ContentEditView {
  const ContentEditView({
    this.enabled = false,
    this.order = false,
    this.sort = false,
  });
  final bool enabled;
  final bool order;
  final bool sort;

  factory ContentEditView.fromJson(Map<String, dynamic> json) =>
      ContentEditView(
        enabled: _bool(json['enabled']),
        order: _bool(json['order']),
        sort: _bool(json['sort']),
      );

  Map<String, dynamic> toJson() => {
        'enabled': enabled,
        'order': order,
        'sort': sort,
      };
}

class ContentEntry {
  const ContentEntry({
    this.id = '',
    this.name = '',
    this.kind = '',
    this.version = null,
    this.source = null,
    this.enabled = false,
    this.pinned = false,
    this.dependencies = const [],
    this.facts = const {},
    this.order = null,
  });
  final String id;
  final String name;
  final String kind;
  final String? version;
  final String? source;
  final bool enabled;
  final bool pinned;
  final List<String> dependencies;
  final Map<String, String> facts;
  final int? order;

  factory ContentEntry.fromJson(Map<String, dynamic> json) =>
      ContentEntry(
        id: _string(json['id']),
        name: _string(json['name']),
        kind: _string(json['kind']),
        version: _stringOrNull(json['version']),
        source: _stringOrNull(json['source']),
        enabled: _bool(json['enabled']),
        pinned: _bool(json['pinned']),
        dependencies: _list(json['dependencies'], (item) => _string(item)),
        facts: _map(json['facts'], (item) => _string(item)),
        order: _intOrNull(json['order']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'kind': kind,
        'version': version,
        'source': source,
        'enabled': enabled,
        'pinned': pinned,
        'dependencies': dependencies,
        'facts': facts,
        'order': order,
      };
}

class ContentFileConflict {
  const ContentFileConflict({
    required this.target,
    this.entryIds = const [],
    this.kind = '',
    this.message = '',
    this.winnerEntryId = null,
    this.blocking = false,
  });
  final ContentFileTarget target;
  final List<String> entryIds;
  final String kind;
  final String message;
  final String? winnerEntryId;
  final bool blocking;

  factory ContentFileConflict.fromJson(Map<String, dynamic> json) =>
      ContentFileConflict(
        target: ContentFileTarget.fromJson(_object(json['target'])),
        entryIds: _list(json['entryIds'], (item) => _string(item)),
        kind: _string(json['kind']),
        message: _string(json['message']),
        winnerEntryId: _stringOrNull(json['winnerEntryId']),
        blocking: _bool(json['blocking']),
      );

  Map<String, dynamic> toJson() => {
        'target': target.toJson(),
        'entryIds': entryIds,
        'kind': kind,
        'message': message,
        'winnerEntryId': winnerEntryId,
        'blocking': blocking,
      };
}

class ContentFileState {
  const ContentFileState({
    required this.target,
    this.entryId = null,
    this.state = '',
    this.sha256 = null,
    this.previousSha256 = null,
    this.detail = null,
  });
  final ContentFileTarget target;
  final String? entryId;
  final String state;
  final String? sha256;
  final String? previousSha256;
  final String? detail;

  factory ContentFileState.fromJson(Map<String, dynamic> json) =>
      ContentFileState(
        target: ContentFileTarget.fromJson(_object(json['target'])),
        entryId: _stringOrNull(json['entryId']),
        state: _string(json['state']),
        sha256: _stringOrNull(json['sha256']),
        previousSha256: _stringOrNull(json['previousSha256']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'target': target.toJson(),
        'entryId': entryId,
        'state': state,
        'sha256': sha256,
        'previousSha256': previousSha256,
        'detail': detail,
      };
}

class ContentFileTarget {
  const ContentFileTarget({
    this.rootId = '',
    this.relativePath = '',
  });
  final String rootId;
  final String relativePath;

  factory ContentFileTarget.fromJson(Map<String, dynamic> json) =>
      ContentFileTarget(
        rootId: _string(json['rootId']),
        relativePath: _string(json['relativePath']),
      );

  Map<String, dynamic> toJson() => {
        'rootId': rootId,
        'relativePath': relativePath,
      };
}

class ContentFomodChoiceGroup {
  const ContentFomodChoiceGroup({
    this.id = '',
    this.label = '',
    this.multiple = false,
    this.options = const [],
  });
  final String id;
  final String label;
  final bool multiple;
  final List<ContentFomodChoiceOption> options;

  factory ContentFomodChoiceGroup.fromJson(Map<String, dynamic> json) =>
      ContentFomodChoiceGroup(
        id: _string(json['id']),
        label: _string(json['label']),
        multiple: _bool(json['multiple']),
        options: _list(json['options'], (item) => ContentFomodChoiceOption.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'label': label,
        'multiple': multiple,
        'options': [for (final item in options) item.toJson()],
      };
}

class ContentFomodChoiceOption {
  const ContentFomodChoiceOption({
    this.id = '',
    this.label = '',
  });
  final String id;
  final String label;

  factory ContentFomodChoiceOption.fromJson(Map<String, dynamic> json) =>
      ContentFomodChoiceOption(
        id: _string(json['id']),
        label: _string(json['label']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'label': label,
      };
}

class ContentFomodFile {
  const ContentFomodFile({
    this.source = '',
    this.destination = '',
  });
  final String source;
  final String destination;

  factory ContentFomodFile.fromJson(Map<String, dynamic> json) =>
      ContentFomodFile(
        source: _string(json['source']),
        destination: _string(json['destination']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'destination': destination,
      };
}

class ContentFomodPlan {
  const ContentFomodPlan({
    this.moduleName = '',
    this.archivePath = '',
    this.archiveSha256 = '',
    this.planHash = '',
    this.canApply = false,
    this.files = const [],
    this.selectedPlugins = const [],
    this.flags = const [],
    this.conflicts = const [],
    this.warnings = const [],
    this.choices = const {},
    this.choiceGroups = const [],
  });
  final String moduleName;
  final String archivePath;
  final String archiveSha256;
  final String planHash;
  final bool canApply;
  final List<ContentFomodFile> files;
  final List<ContentFomodPlugin> selectedPlugins;
  final List<String> flags;
  final List<ContentFileConflict> conflicts;
  final List<String> warnings;
  final Map<String, String> choices;
  final List<ContentFomodChoiceGroup> choiceGroups;

  factory ContentFomodPlan.fromJson(Map<String, dynamic> json) =>
      ContentFomodPlan(
        moduleName: _string(json['moduleName']),
        archivePath: _string(json['archivePath']),
        archiveSha256: _string(json['archiveSha256']),
        planHash: _string(json['planHash']),
        canApply: _bool(json['canApply']),
        files: _list(json['files'], (item) => ContentFomodFile.fromJson(_object(item))),
        selectedPlugins: _list(json['selectedPlugins'], (item) => ContentFomodPlugin.fromJson(_object(item))),
        flags: _list(json['flags'], (item) => _string(item)),
        conflicts: _list(json['conflicts'], (item) => ContentFileConflict.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        choices: _map(json['choices'], (item) => _string(item)),
        choiceGroups: _list(json['choiceGroups'], (item) => ContentFomodChoiceGroup.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'moduleName': moduleName,
        'archivePath': archivePath,
        'archiveSha256': archiveSha256,
        'planHash': planHash,
        'canApply': canApply,
        'files': [for (final item in files) item.toJson()],
        'selectedPlugins': [for (final item in selectedPlugins) item.toJson()],
        'flags': flags,
        'conflicts': [for (final item in conflicts) item.toJson()],
        'warnings': warnings,
        'choices': choices,
        'choiceGroups': [for (final item in choiceGroups) item.toJson()],
      };
}

class ContentFomodPlugin {
  const ContentFomodPlugin({
    this.group = '',
    this.name = '',
    this.files = const [],
    this.flags = const [],
  });
  final String group;
  final String name;
  final List<ContentFomodFile> files;
  final List<String> flags;

  factory ContentFomodPlugin.fromJson(Map<String, dynamic> json) =>
      ContentFomodPlugin(
        group: _string(json['group']),
        name: _string(json['name']),
        files: _list(json['files'], (item) => ContentFomodFile.fromJson(_object(item))),
        flags: _list(json['flags'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'group': group,
        'name': name,
        'files': [for (final item in files) item.toJson()],
        'flags': flags,
      };
}

class ContentOperation {
  const ContentOperation({
    this.kind = '',
    required this.target,
    this.entryId = null,
    this.reason = '',
    this.expectedSha256 = null,
  });
  final String kind;
  final ContentFileTarget target;
  final String? entryId;
  final String reason;
  final String? expectedSha256;

  factory ContentOperation.fromJson(Map<String, dynamic> json) =>
      ContentOperation(
        kind: _string(json['kind']),
        target: ContentFileTarget.fromJson(_object(json['target'])),
        entryId: _stringOrNull(json['entryId']),
        reason: _string(json['reason']),
        expectedSha256: _stringOrNull(json['expectedSha256']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'target': target.toJson(),
        'entryId': entryId,
        'reason': reason,
        'expectedSha256': expectedSha256,
      };
}

class ContentPackage {
  const ContentPackage({
    this.id = '',
    this.name = '',
    this.kind = '',
    this.version = null,
    this.source = null,
    this.summary = null,
    this.dependencies = const [],
    this.facts = const {},
  });
  final String id;
  final String name;
  final String kind;
  final String? version;
  final String? source;
  final String? summary;
  final List<ContentPackageDependency> dependencies;
  final Map<String, String> facts;

  factory ContentPackage.fromJson(Map<String, dynamic> json) =>
      ContentPackage(
        id: _string(json['id']),
        name: _string(json['name']),
        kind: _string(json['kind']),
        version: _stringOrNull(json['version']),
        source: _stringOrNull(json['source']),
        summary: _stringOrNull(json['summary']),
        dependencies: _list(json['dependencies'], (item) => ContentPackageDependency.fromJson(_object(item))),
        facts: _map(json['facts'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'kind': kind,
        'version': version,
        'source': source,
        'summary': summary,
        'dependencies': [for (final item in dependencies) item.toJson()],
        'facts': facts,
      };
}

class ContentPackageDependency {
  const ContentPackageDependency({
    this.id = '',
    this.version = null,
    this.required = false,
    this.kind = null,
    this.versionRange = null,
  });
  final String id;
  final String? version;
  final bool required;
  final String? kind;
  final String? versionRange;

  factory ContentPackageDependency.fromJson(Map<String, dynamic> json) =>
      ContentPackageDependency(
        id: _string(json['id']),
        version: _stringOrNull(json['version']),
        required: _bool(json['required']),
        kind: _stringOrNull(json['kind']),
        versionRange: _stringOrNull(json['versionRange']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'required': required,
        'kind': kind,
        'versionRange': versionRange,
      };
}

class ContentPolicy {
  const ContentPolicy({
    this.install = '',
    this.pack = '',
    this.resolveDependencies = false,
    this.checkUpdates = false,
  });
  final String install;
  final String pack;
  final bool resolveDependencies;
  final bool checkUpdates;

  factory ContentPolicy.fromJson(Map<String, dynamic> json) =>
      ContentPolicy(
        install: _string(json['install']),
        pack: _string(json['pack']),
        resolveDependencies: _bool(json['resolveDependencies']),
        checkUpdates: _bool(json['checkUpdates']),
      );

  Map<String, dynamic> toJson() => {
        'install': install,
        'pack': pack,
        'resolveDependencies': resolveDependencies,
        'checkUpdates': checkUpdates,
      };
}

class ContentProfile {
  const ContentProfile({
    this.gameId = '',
    this.instanceId = '',
    this.displayName = '',
    this.gameVersion = null,
    this.entries = const [],
    required this.policy,
    this.sources = const [],
    this.hasPack = false,
    this.conflicts = const [],
    this.warnings = const [],
    required this.edit,
  });
  final String gameId;
  final String instanceId;
  final String displayName;
  final String? gameVersion;
  final List<ContentEntry> entries;
  final ContentPolicy policy;
  final List<ContentSource> sources;
  final bool hasPack;
  final List<ContentConflict> conflicts;
  final List<String> warnings;
  final ContentEditView edit;

  factory ContentProfile.fromJson(Map<String, dynamic> json) =>
      ContentProfile(
        gameId: _string(json['gameId']),
        instanceId: _string(json['instanceId']),
        displayName: _string(json['displayName']),
        gameVersion: _stringOrNull(json['gameVersion']),
        entries: _list(json['entries'], (item) => ContentEntry.fromJson(_object(item))),
        policy: ContentPolicy.fromJson(_object(json['policy'])),
        sources: _list(json['sources'], (item) => ContentSource.fromJson(_object(item))),
        hasPack: _bool(json['hasPack']),
        conflicts: _list(json['conflicts'], (item) => ContentConflict.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        edit: ContentEditView.fromJson(_object(json['edit'])),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'displayName': displayName,
        'gameVersion': gameVersion,
        'entries': [for (final item in entries) item.toJson()],
        'policy': policy.toJson(),
        'sources': [for (final item in sources) item.toJson()],
        'hasPack': hasPack,
        'conflicts': [for (final item in conflicts) item.toJson()],
        'warnings': warnings,
        'edit': edit.toJson(),
      };
}

class ContentResolution {
  const ContentResolution({
    this.canApply = false,
    this.packages = const [],
    this.next = null,
    this.conflicts = const [],
    this.warnings = const [],
  });
  final bool canApply;
  final List<ContentPackage> packages;
  final String? next;
  final List<ContentConflict> conflicts;
  final List<String> warnings;

  factory ContentResolution.fromJson(Map<String, dynamic> json) =>
      ContentResolution(
        canApply: _bool(json['canApply']),
        packages: _list(json['packages'], (item) => ContentPackage.fromJson(_object(item))),
        next: _stringOrNull(json['next']),
        conflicts: _list(json['conflicts'], (item) => ContentConflict.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'canApply': canApply,
        'packages': [for (final item in packages) item.toJson()],
        'next': next,
        'conflicts': [for (final item in conflicts) item.toJson()],
        'warnings': warnings,
      };
}

class ContentSource {
  const ContentSource({
    this.kind = '',
    this.prefix = '',
    this.purpose = '',
  });
  final String kind;
  final String prefix;
  final String purpose;

  factory ContentSource.fromJson(Map<String, dynamic> json) =>
      ContentSource(
        kind: _string(json['kind']),
        prefix: _string(json['prefix']),
        purpose: _string(json['purpose']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'prefix': prefix,
        'purpose': purpose,
      };
}

class ContentStoreAlgorithmUsage {
  const ContentStoreAlgorithmUsage({
    this.algorithm = '',
    this.blobCount = 0,
    this.totalBytes = 0,
  });
  final String algorithm;
  final int blobCount;
  final int totalBytes;

  factory ContentStoreAlgorithmUsage.fromJson(Map<String, dynamic> json) =>
      ContentStoreAlgorithmUsage(
        algorithm: _string(json['algorithm']),
        blobCount: _int(json['blobCount']),
        totalBytes: _int(json['totalBytes']),
      );

  Map<String, dynamic> toJson() => {
        'algorithm': algorithm,
        'blobCount': blobCount,
        'totalBytes': totalBytes,
      };
}

class ContentStoreCorruption {
  const ContentStoreCorruption({
    this.path = '',
    this.expected = '',
    this.actual = null,
    this.error = null,
  });
  final String path;
  final String expected;
  final String? actual;
  final String? error;

  factory ContentStoreCorruption.fromJson(Map<String, dynamic> json) =>
      ContentStoreCorruption(
        path: _string(json['path']),
        expected: _string(json['expected']),
        actual: _stringOrNull(json['actual']),
        error: _stringOrNull(json['error']),
      );

  Map<String, dynamic> toJson() => {
        'path': path,
        'expected': expected,
        'actual': actual,
        'error': error,
      };
}

class ContentStoreRebalance {
  const ContentStoreRebalance({
    this.roots = const [],
    this.moved = 0,
    this.skipped = 0,
    this.movedBytes = 0,
    this.corrupt = const [],
    this.healthy = false,
    this.withinTargets = false,
  });
  final List<ContentStoreRootBalance> roots;
  final int moved;
  final int skipped;
  final int movedBytes;
  final List<ContentStoreCorruption> corrupt;
  final bool healthy;
  final bool withinTargets;

  factory ContentStoreRebalance.fromJson(Map<String, dynamic> json) =>
      ContentStoreRebalance(
        roots: _list(json['roots'], (item) => ContentStoreRootBalance.fromJson(_object(item))),
        moved: _int(json['moved']),
        skipped: _int(json['skipped']),
        movedBytes: _int(json['movedBytes']),
        corrupt: _list(json['corrupt'], (item) => ContentStoreCorruption.fromJson(_object(item))),
        healthy: _bool(json['healthy']),
        withinTargets: _bool(json['withinTargets']),
      );

  Map<String, dynamic> toJson() => {
        'roots': [for (final item in roots) item.toJson()],
        'moved': moved,
        'skipped': skipped,
        'movedBytes': movedBytes,
        'corrupt': [for (final item in corrupt) item.toJson()],
        'healthy': healthy,
        'withinTargets': withinTargets,
      };
}

class ContentStoreRelocation {
  const ContentStoreRelocation({
    this.source = '',
    this.target = '',
    this.moved = 0,
    this.skipped = 0,
    this.movedBytes = 0,
    this.corrupt = const [],
    this.healthy = false,
  });
  final String source;
  final String target;
  final int moved;
  final int skipped;
  final int movedBytes;
  final List<ContentStoreCorruption> corrupt;
  final bool healthy;

  factory ContentStoreRelocation.fromJson(Map<String, dynamic> json) =>
      ContentStoreRelocation(
        source: _string(json['source']),
        target: _string(json['target']),
        moved: _int(json['moved']),
        skipped: _int(json['skipped']),
        movedBytes: _int(json['movedBytes']),
        corrupt: _list(json['corrupt'], (item) => ContentStoreCorruption.fromJson(_object(item))),
        healthy: _bool(json['healthy']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'target': target,
        'moved': moved,
        'skipped': skipped,
        'movedBytes': movedBytes,
        'corrupt': [for (final item in corrupt) item.toJson()],
        'healthy': healthy,
      };
}

class ContentStoreRootBalance {
  const ContentStoreRootBalance({
    this.root = '',
    this.bytes = 0,
    this.capacityBytes = null,
  });
  final String root;
  final int bytes;
  final int? capacityBytes;

  factory ContentStoreRootBalance.fromJson(Map<String, dynamic> json) =>
      ContentStoreRootBalance(
        root: _string(json['root']),
        bytes: _int(json['bytes']),
        capacityBytes: _intOrNull(json['capacityBytes']),
      );

  Map<String, dynamic> toJson() => {
        'root': root,
        'bytes': bytes,
        'capacityBytes': capacityBytes,
      };
}

class ContentStoreRootUsage {
  const ContentStoreRootUsage({
    this.root = '',
    this.blobCount = 0,
    this.bytes = 0,
    this.capacityBytes = null,
    this.freeBytes = null,
  });
  final String root;
  final int blobCount;
  final int bytes;
  final int? capacityBytes;
  final int? freeBytes;

  factory ContentStoreRootUsage.fromJson(Map<String, dynamic> json) =>
      ContentStoreRootUsage(
        root: _string(json['root']),
        blobCount: _int(json['blobCount']),
        bytes: _int(json['bytes']),
        capacityBytes: _intOrNull(json['capacityBytes']),
        freeBytes: _intOrNull(json['freeBytes']),
      );

  Map<String, dynamic> toJson() => {
        'root': root,
        'blobCount': blobCount,
        'bytes': bytes,
        'capacityBytes': capacityBytes,
        'freeBytes': freeBytes,
      };
}

class ContentStoreUsage {
  const ContentStoreUsage({
    this.blobCount = 0,
    this.totalBytes = 0,
    this.algorithms = const [],
    this.roots = const [],
  });
  final int blobCount;
  final int totalBytes;
  final List<ContentStoreAlgorithmUsage> algorithms;
  final List<ContentStoreRootUsage> roots;

  factory ContentStoreUsage.fromJson(Map<String, dynamic> json) =>
      ContentStoreUsage(
        blobCount: _int(json['blobCount']),
        totalBytes: _int(json['totalBytes']),
        algorithms: _list(json['algorithms'], (item) => ContentStoreAlgorithmUsage.fromJson(_object(item))),
        roots: _list(json['roots'], (item) => ContentStoreRootUsage.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'blobCount': blobCount,
        'totalBytes': totalBytes,
        'algorithms': [for (final item in algorithms) item.toJson()],
        'roots': [for (final item in roots) item.toJson()],
      };
}

class ContentStoreVerification {
  const ContentStoreVerification({
    this.checked = 0,
    this.corrupt = const [],
    this.strays = const [],
    this.healthy = false,
  });
  final int checked;
  final List<ContentStoreCorruption> corrupt;
  final List<String> strays;
  final bool healthy;

  factory ContentStoreVerification.fromJson(Map<String, dynamic> json) =>
      ContentStoreVerification(
        checked: _int(json['checked']),
        corrupt: _list(json['corrupt'], (item) => ContentStoreCorruption.fromJson(_object(item))),
        strays: _list(json['strays'], (item) => _string(item)),
        healthy: _bool(json['healthy']),
      );

  Map<String, dynamic> toJson() => {
        'checked': checked,
        'corrupt': [for (final item in corrupt) item.toJson()],
        'strays': strays,
        'healthy': healthy,
      };
}

class DiagnosticEvidence {
  const DiagnosticEvidence({
    this.sourceId = '',
    this.line = null,
    this.excerpt = '',
  });
  final String sourceId;
  final int? line;
  final String excerpt;

  factory DiagnosticEvidence.fromJson(Map<String, dynamic> json) =>
      DiagnosticEvidence(
        sourceId: _string(json['sourceId']),
        line: _intOrNull(json['line']),
        excerpt: _string(json['excerpt']),
      );

  Map<String, dynamic> toJson() => {
        'sourceId': sourceId,
        'line': line,
        'excerpt': excerpt,
      };
}

class DiagnosticFinding {
  const DiagnosticFinding({
    this.code = '',
    this.severity = '',
    this.title = '',
    this.detail = '',
    this.next = null,
    this.confidence = 0,
    this.evidence = const [],
  });
  final String code;
  final String severity;
  final String title;
  final String detail;
  final String? next;
  final double confidence;
  final List<DiagnosticEvidence> evidence;

  factory DiagnosticFinding.fromJson(Map<String, dynamic> json) =>
      DiagnosticFinding(
        code: _string(json['code']),
        severity: _string(json['severity']),
        title: _string(json['title']),
        detail: _string(json['detail']),
        next: _stringOrNull(json['next']),
        confidence: _double(json['confidence']),
        evidence: _list(json['evidence'], (item) => DiagnosticEvidence.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'code': code,
        'severity': severity,
        'title': title,
        'detail': detail,
        'next': next,
        'confidence': confidence,
        'evidence': [for (final item in evidence) item.toJson()],
      };
}

class DiagnosticReport {
  const DiagnosticReport({
    this.gameId = '',
    this.instanceId = '',
    this.generatedUtc = '',
    this.findings = const [],
    this.warnings = const [],
    this.sources = const [],
  });
  final String gameId;
  final String instanceId;
  final String generatedUtc;
  final List<DiagnosticFinding> findings;
  final List<String> warnings;
  final List<DiagnosticSource> sources;

  factory DiagnosticReport.fromJson(Map<String, dynamic> json) =>
      DiagnosticReport(
        gameId: _string(json['gameId']),
        instanceId: _string(json['instanceId']),
        generatedUtc: _string(json['generatedUtc']),
        findings: _list(json['findings'], (item) => DiagnosticFinding.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        sources: _list(json['sources'], (item) => DiagnosticSource.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'generatedUtc': generatedUtc,
        'findings': [for (final item in findings) item.toJson()],
        'warnings': warnings,
        'sources': [for (final item in sources) item.toJson()],
      };
}

class DiagnosticSource {
  const DiagnosticSource({
    this.id = '',
    this.kind = '',
    this.path = '',
    this.displayName = null,
  });
  final String id;
  final String kind;
  final String path;
  final String? displayName;

  factory DiagnosticSource.fromJson(Map<String, dynamic> json) =>
      DiagnosticSource(
        id: _string(json['id']),
        kind: _string(json['kind']),
        path: _string(json['path']),
        displayName: _stringOrNull(json['displayName']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'kind': kind,
        'path': path,
        'displayName': displayName,
      };
}

class GameCapabilities {
  const GameCapabilities({
    this.contributesInstances = false,
    this.usesAccounts = false,
    this.hasMods = false,
    this.managesInstall = false,
    this.managesLaunch = false,
    this.requiresCurrentVersion = false,
    this.externalStore = null,
  });
  final bool contributesInstances;
  final bool usesAccounts;
  final bool hasMods;
  final bool managesInstall;
  final bool managesLaunch;
  final bool requiresCurrentVersion;
  final String? externalStore;

  factory GameCapabilities.fromJson(Map<String, dynamic> json) =>
      GameCapabilities(
        contributesInstances: _bool(json['contributesInstances']),
        usesAccounts: _bool(json['usesAccounts']),
        hasMods: _bool(json['hasMods']),
        managesInstall: _bool(json['managesInstall']),
        managesLaunch: _bool(json['managesLaunch']),
        requiresCurrentVersion: _bool(json['requiresCurrentVersion']),
        externalStore: _stringOrNull(json['externalStore']),
      );

  Map<String, dynamic> toJson() => {
        'contributesInstances': contributesInstances,
        'usesAccounts': usesAccounts,
        'hasMods': hasMods,
        'managesInstall': managesInstall,
        'managesLaunch': managesLaunch,
        'requiresCurrentVersion': requiresCurrentVersion,
        'externalStore': externalStore,
      };
}

class GameStats {
  const GameStats({
    this.gameId = '',
    this.gameName = '',
    this.totalSeconds = 0,
    this.sessionCount = 0,
    this.firstPlayedAt = null,
    this.lastPlayedAt = null,
    this.lastSessionSeconds = 0,
    this.longestSessionSeconds = 0,
    this.instances = const [],
    this.currentSession = null,
  });
  final String gameId;
  final String gameName;
  final int totalSeconds;
  final int sessionCount;
  final String? firstPlayedAt;
  final String? lastPlayedAt;
  final int lastSessionSeconds;
  final int longestSessionSeconds;
  final List<PlayInstanceStats> instances;
  final PlaySession? currentSession;

  factory GameStats.fromJson(Map<String, dynamic> json) =>
      GameStats(
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        totalSeconds: _int(json['totalSeconds']),
        sessionCount: _int(json['sessionCount']),
        firstPlayedAt: _stringOrNull(json['firstPlayedAt']),
        lastPlayedAt: _stringOrNull(json['lastPlayedAt']),
        lastSessionSeconds: _int(json['lastSessionSeconds']),
        longestSessionSeconds: _int(json['longestSessionSeconds']),
        instances: _list(json['instances'], (item) => PlayInstanceStats.fromJson(_object(item))),
        currentSession: json['currentSession'] == null ? null : PlaySession.fromJson(_object(json['currentSession'])),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'gameName': gameName,
        'totalSeconds': totalSeconds,
        'sessionCount': sessionCount,
        'firstPlayedAt': firstPlayedAt,
        'lastPlayedAt': lastPlayedAt,
        'lastSessionSeconds': lastSessionSeconds,
        'longestSessionSeconds': longestSessionSeconds,
        'instances': [for (final item in instances) item.toJson()],
        'currentSession': currentSession?.toJson(),
      };
}

class GameSubjectRef {
  const GameSubjectRef({
    this.kind = '',
    this.id = '',
    this.displayName = null,
  });
  final String kind;
  final String id;
  final String? displayName;

  factory GameSubjectRef.fromJson(Map<String, dynamic> json) =>
      GameSubjectRef(
        kind: _string(json['kind']),
        id: _string(json['id']),
        displayName: _stringOrNull(json['displayName']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'id': id,
        'displayName': displayName,
      };
}

class GameUpdateCheck {
  const GameUpdateCheck({
    this.gameId = '',
    this.instanceId = null,
    this.installedVersion = null,
    this.availableVersion = null,
    this.available = false,
    this.mandatory = false,
    this.summary = '',
    this.source = null,
    this.detail = null,
    this.downloadBytes = null,
    this.externalCommand = null,
    this.changes = const [],
  });
  final String gameId;
  final String? instanceId;
  final String? installedVersion;
  final String? availableVersion;
  final bool available;
  final bool mandatory;
  final String summary;
  final String? source;
  final String? detail;
  final int? downloadBytes;
  final String? externalCommand;
  final List<String> changes;

  factory GameUpdateCheck.fromJson(Map<String, dynamic> json) =>
      GameUpdateCheck(
        gameId: _string(json['gameId']),
        instanceId: _stringOrNull(json['instanceId']),
        installedVersion: _stringOrNull(json['installedVersion']),
        availableVersion: _stringOrNull(json['availableVersion']),
        available: _bool(json['available']),
        mandatory: _bool(json['mandatory']),
        summary: _string(json['summary']),
        source: _stringOrNull(json['source']),
        detail: _stringOrNull(json['detail']),
        downloadBytes: _intOrNull(json['downloadBytes']),
        externalCommand: _stringOrNull(json['externalCommand']),
        changes: _list(json['changes'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'installedVersion': installedVersion,
        'availableVersion': availableVersion,
        'available': available,
        'mandatory': mandatory,
        'summary': summary,
        'source': source,
        'detail': detail,
        'downloadBytes': downloadBytes,
        'externalCommand': externalCommand,
        'changes': changes,
      };
}

class GameUpdateResult {
  const GameUpdateResult({
    this.gameId = '',
    this.instanceId = null,
    this.updated = false,
    this.fromVersion = null,
    this.toVersion = null,
    this.summary = '',
    this.steps = const [],
    this.warnings = const [],
  });
  final String gameId;
  final String? instanceId;
  final bool updated;
  final String? fromVersion;
  final String? toVersion;
  final String summary;
  final List<String> steps;
  final List<String> warnings;

  factory GameUpdateResult.fromJson(Map<String, dynamic> json) =>
      GameUpdateResult(
        gameId: _string(json['gameId']),
        instanceId: _stringOrNull(json['instanceId']),
        updated: _bool(json['updated']),
        fromVersion: _stringOrNull(json['fromVersion']),
        toVersion: _stringOrNull(json['toVersion']),
        summary: _string(json['summary']),
        steps: _list(json['steps'], (item) => _string(item)),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'updated': updated,
        'fromVersion': fromVersion,
        'toVersion': toVersion,
        'summary': summary,
        'steps': steps,
        'warnings': warnings,
      };
}

class GameVerifyFinding {
  const GameVerifyFinding({
    this.kind = '',
    this.message = '',
    this.path = null,
    this.repaired = false,
  });
  final String kind;
  final String message;
  final String? path;
  final bool repaired;

  factory GameVerifyFinding.fromJson(Map<String, dynamic> json) =>
      GameVerifyFinding(
        kind: _string(json['kind']),
        message: _string(json['message']),
        path: _stringOrNull(json['path']),
        repaired: _bool(json['repaired']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'message': message,
        'path': path,
        'repaired': repaired,
      };
}

class GameVerifyResult {
  const GameVerifyResult({
    this.gameId = '',
    this.instanceId = null,
    this.complete = false,
    this.checked = 0,
    this.missing = 0,
    this.repaired = 0,
    this.summary = '',
    this.findings = const [],
    this.warnings = const [],
    this.checksKind = '',
  });
  final String gameId;
  final String? instanceId;
  final bool complete;
  final int checked;
  final int missing;
  final int repaired;
  final String summary;
  final List<GameVerifyFinding> findings;
  final List<String> warnings;
  final String checksKind;

  factory GameVerifyResult.fromJson(Map<String, dynamic> json) =>
      GameVerifyResult(
        gameId: _string(json['gameId']),
        instanceId: _stringOrNull(json['instanceId']),
        complete: _bool(json['complete']),
        checked: _int(json['checked']),
        missing: _int(json['missing']),
        repaired: _int(json['repaired']),
        summary: _string(json['summary']),
        findings: _list(json['findings'], (item) => GameVerifyFinding.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        checksKind: _string(json['checksKind']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'complete': complete,
        'checked': checked,
        'missing': missing,
        'repaired': repaired,
        'summary': summary,
        'findings': [for (final item in findings) item.toJson()],
        'warnings': warnings,
        'checksKind': checksKind,
      };
}

class GameVersionInfo {
  const GameVersionInfo({
    this.version = '',
    this.channel = null,
    this.label = null,
    this.installed = false,
    this.sizeBytes = null,
    this.source = null,
    this.notes = const [],
  });
  final String version;
  final String? channel;
  final String? label;
  final bool installed;
  final int? sizeBytes;
  final String? source;
  final List<String> notes;

  factory GameVersionInfo.fromJson(Map<String, dynamic> json) =>
      GameVersionInfo(
        version: _string(json['version']),
        channel: _stringOrNull(json['channel']),
        label: _stringOrNull(json['label']),
        installed: _bool(json['installed']),
        sizeBytes: _intOrNull(json['sizeBytes']),
        source: _stringOrNull(json['source']),
        notes: _list(json['notes'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'channel': channel,
        'label': label,
        'installed': installed,
        'sizeBytes': sizeBytes,
        'source': source,
        'notes': notes,
      };
}

class ImageCrop {
  const ImageCrop({
    this.x = 0,
    this.y = 0,
    this.width = 0,
    this.height = 0,
  });
  final int x;
  final int y;
  final int width;
  final int height;

  factory ImageCrop.fromJson(Map<String, dynamic> json) =>
      ImageCrop(
        x: _int(json['x']),
        y: _int(json['y']),
        width: _int(json['width']),
        height: _int(json['height']),
      );

  Map<String, dynamic> toJson() => {
        'x': x,
        'y': y,
        'width': width,
        'height': height,
      };
}

class ImageRef {
  const ImageRef({
    this.role = '',
    this.source = '',
    this.fallbackSeed = null,
    this.caption = null,
    this.crop = null,
  });
  final String role;
  final String source;
  final String? fallbackSeed;
  final String? caption;
  final ImageCrop? crop;

  factory ImageRef.fromJson(Map<String, dynamic> json) =>
      ImageRef(
        role: _string(json['role']),
        source: _string(json['source']),
        fallbackSeed: _stringOrNull(json['fallbackSeed']),
        caption: _stringOrNull(json['caption']),
        crop: json['crop'] == null ? null : ImageCrop.fromJson(_object(json['crop'])),
      );

  Map<String, dynamic> toJson() => {
        'role': role,
        'source': source,
        'fallbackSeed': fallbackSeed,
        'caption': caption,
        'crop': crop?.toJson(),
      };
}

class LauncherAccountBindingView {
  const LauncherAccountBindingView({
    this.consumer = '',
    this.accountId = null,
  });
  final String consumer;
  final String? accountId;

  factory LauncherAccountBindingView.fromJson(Map<String, dynamic> json) =>
      LauncherAccountBindingView(
        consumer: _string(json['consumer']),
        accountId: _stringOrNull(json['accountId']),
      );

  Map<String, dynamic> toJson() => {
        'consumer': consumer,
        'accountId': accountId,
      };
}

class LauncherAccountBindingsView {
  const LauncherAccountBindingsView({
    this.bindings = const [],
  });
  final List<LauncherAccountBindingView> bindings;

  factory LauncherAccountBindingsView.fromJson(Map<String, dynamic> json) =>
      LauncherAccountBindingsView(
        bindings: _list(json['bindings'], (item) => LauncherAccountBindingView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'bindings': [for (final item in bindings) item.toJson()],
      };
}

class LauncherAccountList {
  const LauncherAccountList({
    this.accounts = const [],
    this.selectedAccountId = null,
  });
  final List<LauncherAccountView> accounts;
  final String? selectedAccountId;

  factory LauncherAccountList.fromJson(Map<String, dynamic> json) =>
      LauncherAccountList(
        accounts: _list(json['accounts'], (item) => LauncherAccountView.fromJson(_object(item))),
        selectedAccountId: _stringOrNull(json['selectedAccountId']),
      );

  Map<String, dynamic> toJson() => {
        'accounts': [for (final item in accounts) item.toJson()],
        'selectedAccountId': selectedAccountId,
      };
}

class LauncherAccountView {
  const LauncherAccountView({
    this.id = '',
    this.provider = '',
    this.username = '',
    this.profileId = null,
    this.offline = false,
    this.selected = false,
    this.expiresAt = null,
  });
  final String id;
  final String provider;
  final String username;
  final String? profileId;
  final bool offline;
  final bool selected;
  final String? expiresAt;

  factory LauncherAccountView.fromJson(Map<String, dynamic> json) =>
      LauncherAccountView(
        id: _string(json['id']),
        provider: _string(json['provider']),
        username: _string(json['username']),
        profileId: _stringOrNull(json['profileId']),
        offline: _bool(json['offline']),
        selected: _bool(json['selected']),
        expiresAt: _stringOrNull(json['expiresAt']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'provider': provider,
        'username': username,
        'profileId': profileId,
        'offline': offline,
        'selected': selected,
        'expiresAt': expiresAt,
      };
}

class LauncherCaptureList {
  const LauncherCaptureList({
    this.captures = const [],
    this.truncated = false,
    this.warnings = const [],
  });
  final List<LauncherCaptureView> captures;
  final bool truncated;
  final List<String> warnings;

  factory LauncherCaptureList.fromJson(Map<String, dynamic> json) =>
      LauncherCaptureList(
        captures: _list(json['captures'], (item) => LauncherCaptureView.fromJson(_object(item))),
        truncated: _bool(json['truncated']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'captures': [for (final item in captures) item.toJson()],
        'truncated': truncated,
        'warnings': warnings,
      };
}

class LauncherCaptureShareView {
  const LauncherCaptureShareView({
    this.captureId = '',
    this.source = '',
    this.destination = '',
    this.bytes = 0,
  });
  final String captureId;
  final String source;
  final String destination;
  final int bytes;

  factory LauncherCaptureShareView.fromJson(Map<String, dynamic> json) =>
      LauncherCaptureShareView(
        captureId: _string(json['captureId']),
        source: _string(json['source']),
        destination: _string(json['destination']),
        bytes: _int(json['bytes']),
      );

  Map<String, dynamic> toJson() => {
        'captureId': captureId,
        'source': source,
        'destination': destination,
        'bytes': bytes,
      };
}

class LauncherCaptureView {
  const LauncherCaptureView({
    this.captureId = '',
    this.gameId = '',
    this.instanceId = '',
    this.sourceId = '',
    this.fileName = '',
    this.path = '',
    this.mediaKind = '',
    this.size = 0,
    this.modifiedUtc = '',
  });
  final String captureId;
  final String gameId;
  final String instanceId;
  final String sourceId;
  final String fileName;
  final String path;
  final String mediaKind;
  final int size;
  final String modifiedUtc;

  factory LauncherCaptureView.fromJson(Map<String, dynamic> json) =>
      LauncherCaptureView(
        captureId: _string(json['captureId']),
        gameId: _string(json['gameId']),
        instanceId: _string(json['instanceId']),
        sourceId: _string(json['sourceId']),
        fileName: _string(json['fileName']),
        path: _string(json['path']),
        mediaKind: _string(json['mediaKind']),
        size: _int(json['size']),
        modifiedUtc: _string(json['modifiedUtc']),
      );

  Map<String, dynamic> toJson() => {
        'captureId': captureId,
        'gameId': gameId,
        'instanceId': instanceId,
        'sourceId': sourceId,
        'fileName': fileName,
        'path': path,
        'mediaKind': mediaKind,
        'size': size,
        'modifiedUtc': modifiedUtc,
      };
}

class LauncherCommandCatalog {
  const LauncherCommandCatalog({
    this.commands = const [],
  });
  final List<LauncherCommandView> commands;

  factory LauncherCommandCatalog.fromJson(Map<String, dynamic> json) =>
      LauncherCommandCatalog(
        commands: _list(json['commands'], (item) => LauncherCommandView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'commands': [for (final item in commands) item.toJson()],
      };
}

class LauncherCommandParamView {
  const LauncherCommandParamView({
    this.name = '',
    this.kind = '',
    this.wireType = '',
    this.required = false,
    this.position = null,
    this.longName = null,
    this.shortName = null,
    this.help = null,
    this.enumValues = const [],
    this.effect = null,
    this.dependencies = null,
    this.requires = null,
    this.hasCompleter = false,
    this.control = '',
  });
  final String name;
  final String kind;
  final String wireType;
  final bool required;
  final int? position;
  final String? longName;
  final String? shortName;
  final String? help;
  final List<String> enumValues;
  final String? effect;
  final List<String>? dependencies;
  final List<String>? requires;
  final bool hasCompleter;
  final String control;

  factory LauncherCommandParamView.fromJson(Map<String, dynamic> json) =>
      LauncherCommandParamView(
        name: _string(json['name']),
        kind: _string(json['kind']),
        wireType: _string(json['wireType']),
        required: _bool(json['required']),
        position: _intOrNull(json['position']),
        longName: _stringOrNull(json['longName']),
        shortName: _stringOrNull(json['shortName']),
        help: _stringOrNull(json['help']),
        enumValues: _list(json['enumValues'], (item) => _string(item)),
        effect: _stringOrNull(json['effect']),
        dependencies: json['dependencies'] == null ? null : _list(json['dependencies'], (item) => _string(item)),
        requires: json['requires'] == null ? null : _list(json['requires'], (item) => _string(item)),
        hasCompleter: _bool(json['hasCompleter']),
        control: _string(json['control']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'kind': kind,
        'wireType': wireType,
        'required': required,
        'position': position,
        'longName': longName,
        'shortName': shortName,
        'help': help,
        'enumValues': enumValues,
        'effect': effect,
        'dependencies': dependencies,
        'requires': requires,
        'hasCompleter': hasCompleter,
        'control': control,
      };
}

class LauncherCommandView {
  const LauncherCommandView({
    this.id = '',
    this.path = const [],
    this.summary = null,
    this.description = null,
    this.examples = const [],
    this.params = const [],
    this.execution = '',
    this.preflight = null,
    this.payloadType = null,
  });
  final String id;
  final List<String> path;
  final String? summary;
  final String? description;
  final List<String> examples;
  final List<LauncherCommandParamView> params;
  final String execution;
  final String? preflight;
  final String? payloadType;

  factory LauncherCommandView.fromJson(Map<String, dynamic> json) =>
      LauncherCommandView(
        id: _string(json['id']),
        path: _list(json['path'], (item) => _string(item)),
        summary: _stringOrNull(json['summary']),
        description: _stringOrNull(json['description']),
        examples: _list(json['examples'], (item) => _string(item)),
        params: _list(json['params'], (item) => LauncherCommandParamView.fromJson(_object(item))),
        execution: _string(json['execution']),
        preflight: _stringOrNull(json['preflight']),
        payloadType: _stringOrNull(json['payloadType']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'path': path,
        'summary': summary,
        'description': description,
        'examples': examples,
        'params': [for (final item in params) item.toJson()],
        'execution': execution,
        'preflight': preflight,
        'payloadType': payloadType,
      };
}

class LauncherContentDeploymentVerification {
  const LauncherContentDeploymentVerification({
    this.instanceId = '',
    this.ok = false,
    this.revision = null,
    this.tracked = 0,
    this.deployed = 0,
    this.modified = 0,
    this.missing = 0,
    this.unverified = 0,
    this.findings = const [],
    this.conflicts = const [],
    this.warnings = const [],
  });
  final String instanceId;
  final bool ok;
  final String? revision;
  final int tracked;
  final int deployed;
  final int modified;
  final int missing;
  final int unverified;
  final List<ContentFileState> findings;
  final List<ContentFileConflict> conflicts;
  final List<String> warnings;

  factory LauncherContentDeploymentVerification.fromJson(Map<String, dynamic> json) =>
      LauncherContentDeploymentVerification(
        instanceId: _string(json['instanceId']),
        ok: _bool(json['ok']),
        revision: _stringOrNull(json['revision']),
        tracked: _int(json['tracked']),
        deployed: _int(json['deployed']),
        modified: _int(json['modified']),
        missing: _int(json['missing']),
        unverified: _int(json['unverified']),
        findings: _list(json['findings'], (item) => ContentFileState.fromJson(_object(item))),
        conflicts: _list(json['conflicts'], (item) => ContentFileConflict.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'ok': ok,
        'revision': revision,
        'tracked': tracked,
        'deployed': deployed,
        'modified': modified,
        'missing': missing,
        'unverified': unverified,
        'findings': [for (final item in findings) item.toJson()],
        'conflicts': [for (final item in conflicts) item.toJson()],
        'warnings': warnings,
      };
}

class LauncherContentPackageList {
  const LauncherContentPackageList({
    this.packages = const [],
  });
  final List<ContentPackage> packages;

  factory LauncherContentPackageList.fromJson(Map<String, dynamic> json) =>
      LauncherContentPackageList(
        packages: _list(json['packages'], (item) => ContentPackage.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'packages': [for (final item in packages) item.toJson()],
      };
}

class LauncherContentProfileList {
  const LauncherContentProfileList({
    this.profiles = const [],
  });
  final List<ContentProfile> profiles;

  factory LauncherContentProfileList.fromJson(Map<String, dynamic> json) =>
      LauncherContentProfileList(
        profiles: _list(json['profiles'], (item) => ContentProfile.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'profiles': [for (final item in profiles) item.toJson()],
      };
}

class LauncherContentUpdateApplyView {
  const LauncherContentUpdateApplyView({
    this.gameId = '',
    this.instanceId = null,
    this.updated = false,
    this.fromVersion = null,
    this.toVersion = null,
    this.applied = 0,
    this.summary = '',
  });
  final String gameId;
  final String? instanceId;
  final bool updated;
  final String? fromVersion;
  final String? toVersion;
  final int applied;
  final String summary;

  factory LauncherContentUpdateApplyView.fromJson(Map<String, dynamic> json) =>
      LauncherContentUpdateApplyView(
        gameId: _string(json['gameId']),
        instanceId: _stringOrNull(json['instanceId']),
        updated: _bool(json['updated']),
        fromVersion: _stringOrNull(json['fromVersion']),
        toVersion: _stringOrNull(json['toVersion']),
        applied: _int(json['applied']),
        summary: _string(json['summary']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'updated': updated,
        'fromVersion': fromVersion,
        'toVersion': toVersion,
        'applied': applied,
        'summary': summary,
      };
}

class LauncherContentUpdateList {
  const LauncherContentUpdateList({
    this.updates = const [],
  });
  final List<LauncherContentUpdateView> updates;

  factory LauncherContentUpdateList.fromJson(Map<String, dynamic> json) =>
      LauncherContentUpdateList(
        updates: _list(json['updates'], (item) => LauncherContentUpdateView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'updates': [for (final item in updates) item.toJson()],
      };
}

class LauncherContentUpdateView {
  const LauncherContentUpdateView({
    this.gameId = '',
    this.instanceId = null,
    this.mode = '',
    this.currentVersion = null,
    this.availableVersion = null,
    this.available = false,
    this.due = false,
    this.summary = '',
    this.warning = null,
  });
  final String gameId;
  final String? instanceId;
  final String mode;
  final String? currentVersion;
  final String? availableVersion;
  final bool available;
  final bool due;
  final String summary;
  final String? warning;

  factory LauncherContentUpdateView.fromJson(Map<String, dynamic> json) =>
      LauncherContentUpdateView(
        gameId: _string(json['gameId']),
        instanceId: _stringOrNull(json['instanceId']),
        mode: _string(json['mode']),
        currentVersion: _stringOrNull(json['currentVersion']),
        availableVersion: _stringOrNull(json['availableVersion']),
        available: _bool(json['available']),
        due: _bool(json['due']),
        summary: _string(json['summary']),
        warning: _stringOrNull(json['warning']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'mode': mode,
        'currentVersion': currentVersion,
        'availableVersion': availableVersion,
        'available': available,
        'due': due,
        'summary': summary,
        'warning': warning,
      };
}

class LauncherDaemonStatusView {
  const LauncherDaemonStatusView({
    this.listening = false,
    this.socketPath = '',
    this.pid = null,
    this.pidAlive = false,
    this.running = false,
  });
  final bool listening;
  final String socketPath;
  final int? pid;
  final bool pidAlive;
  final bool running;

  factory LauncherDaemonStatusView.fromJson(Map<String, dynamic> json) =>
      LauncherDaemonStatusView(
        listening: _bool(json['listening']),
        socketPath: _string(json['socketPath']),
        pid: _intOrNull(json['pid']),
        pidAlive: _bool(json['pidAlive']),
        running: _bool(json['running']),
      );

  Map<String, dynamic> toJson() => {
        'listening': listening,
        'socketPath': socketPath,
        'pid': pid,
        'pidAlive': pidAlive,
        'running': running,
      };
}

class LauncherDoctorDiagnosticView {
  const LauncherDoctorDiagnosticView({
    this.area = '',
    this.probe = '',
    this.code = '',
    this.severity = '',
    this.remediation = null,
    this.repairDisposition = '',
    this.message = null,
    this.details = null,
  });
  final String area;
  final String probe;
  final String code;
  final String severity;
  final String? remediation;
  final String repairDisposition;
  final String? message;
  final Map<String, String>? details;

  factory LauncherDoctorDiagnosticView.fromJson(Map<String, dynamic> json) =>
      LauncherDoctorDiagnosticView(
        area: _string(json['area']),
        probe: _string(json['probe']),
        code: _string(json['code']),
        severity: _string(json['severity']),
        remediation: _stringOrNull(json['remediation']),
        repairDisposition: _string(json['repairDisposition']),
        message: _stringOrNull(json['message']),
        details: json['details'] == null ? null : _map(json['details'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'area': area,
        'probe': probe,
        'code': code,
        'severity': severity,
        'remediation': remediation,
        'repairDisposition': repairDisposition,
        'message': message,
        'details': details,
      };
}

class LauncherDoctorView {
  const LauncherDoctorView({
    this.healthy = false,
    this.truncated = false,
    this.diagnostics = const [],
  });
  final bool healthy;
  final bool truncated;
  final List<LauncherDoctorDiagnosticView> diagnostics;

  factory LauncherDoctorView.fromJson(Map<String, dynamic> json) =>
      LauncherDoctorView(
        healthy: _bool(json['healthy']),
        truncated: _bool(json['truncated']),
        diagnostics: _list(json['diagnostics'], (item) => LauncherDoctorDiagnosticView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'healthy': healthy,
        'truncated': truncated,
        'diagnostics': [for (final item in diagnostics) item.toJson()],
      };
}

class LauncherGameInstallEvidence {
  const LauncherGameInstallEvidence({
    this.source = '',
    this.buildId = null,
    this.updatedAt = null,
  });
  final String source;
  final String? buildId;
  final String? updatedAt;

  factory LauncherGameInstallEvidence.fromJson(Map<String, dynamic> json) =>
      LauncherGameInstallEvidence(
        source: _string(json['source']),
        buildId: _stringOrNull(json['buildId']),
        updatedAt: _stringOrNull(json['updatedAt']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'buildId': buildId,
        'updatedAt': updatedAt,
      };
}

class LauncherGameList {
  const LauncherGameList({
    this.games = const [],
  });
  final List<LauncherGameView> games;

  factory LauncherGameList.fromJson(Map<String, dynamic> json) =>
      LauncherGameList(
        games: _list(json['games'], (item) => LauncherGameView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'games': [for (final item in games) item.toJson()],
      };
}

class LauncherGameTargetCheckpointList {
  const LauncherGameTargetCheckpointList({
    this.checkpoints = const [],
  });
  final List<LauncherGameTargetCheckpointView> checkpoints;

  factory LauncherGameTargetCheckpointList.fromJson(Map<String, dynamic> json) =>
      LauncherGameTargetCheckpointList(
        checkpoints: _list(json['checkpoints'], (item) => LauncherGameTargetCheckpointView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'checkpoints': [for (final item in checkpoints) item.toJson()],
      };
}

class LauncherGameTargetCheckpointView {
  const LauncherGameTargetCheckpointView({
    this.id = '',
    this.gameId = '',
    this.gameName = '',
    this.targetId = '',
    this.targetName = '',
    this.createdAt = '',
    this.reason = '',
    this.files = 0,
    this.bytes = 0,
    this.warnings = const [],
  });
  final String id;
  final String gameId;
  final String gameName;
  final String targetId;
  final String targetName;
  final String createdAt;
  final String reason;
  final int files;
  final int bytes;
  final List<String> warnings;

  factory LauncherGameTargetCheckpointView.fromJson(Map<String, dynamic> json) =>
      LauncherGameTargetCheckpointView(
        id: _string(json['id']),
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        targetId: _string(json['targetId']),
        targetName: _string(json['targetName']),
        createdAt: _string(json['createdAt']),
        reason: _string(json['reason']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'gameId': gameId,
        'gameName': gameName,
        'targetId': targetId,
        'targetName': targetName,
        'createdAt': createdAt,
        'reason': reason,
        'files': files,
        'bytes': bytes,
        'warnings': warnings,
      };
}

class LauncherGameTargetList {
  const LauncherGameTargetList({
    this.targets = const [],
  });
  final List<LauncherGameTargetView> targets;

  factory LauncherGameTargetList.fromJson(Map<String, dynamic> json) =>
      LauncherGameTargetList(
        targets: _list(json['targets'], (item) => LauncherGameTargetView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'targets': [for (final item in targets) item.toJson()],
      };
}

class LauncherGameTargetView {
  const LauncherGameTargetView({
    this.gameId = '',
    this.gameName = '',
    this.id = '',
    this.name = '',
    this.kind = '',
    this.isolation = '',
    this.version = null,
    this.contentCount = 0,
    this.active = false,
    this.installed = false,
    this.detail = null,
    this.capabilities = const [],
    this.facts = const {},
    this.canSelect = false,
    this.canCreate = false,
    this.canDelete = false,
    this.allowsAutoApply = false,
    this.requiresClosedGame = false,
  });
  final String gameId;
  final String gameName;
  final String id;
  final String name;
  final String kind;
  final String isolation;
  final String? version;
  final int contentCount;
  final bool active;
  final bool installed;
  final String? detail;
  final List<String> capabilities;
  final Map<String, String> facts;
  final bool canSelect;
  final bool canCreate;
  final bool canDelete;
  final bool allowsAutoApply;
  final bool requiresClosedGame;

  factory LauncherGameTargetView.fromJson(Map<String, dynamic> json) =>
      LauncherGameTargetView(
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        id: _string(json['id']),
        name: _string(json['name']),
        kind: _string(json['kind']),
        isolation: _string(json['isolation']),
        version: _stringOrNull(json['version']),
        contentCount: _int(json['contentCount']),
        active: _bool(json['active']),
        installed: _bool(json['installed']),
        detail: _stringOrNull(json['detail']),
        capabilities: _list(json['capabilities'], (item) => _string(item)),
        facts: _map(json['facts'], (item) => _string(item)),
        canSelect: _bool(json['canSelect']),
        canCreate: _bool(json['canCreate']),
        canDelete: _bool(json['canDelete']),
        allowsAutoApply: _bool(json['allowsAutoApply']),
        requiresClosedGame: _bool(json['requiresClosedGame']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'gameName': gameName,
        'id': id,
        'name': name,
        'kind': kind,
        'isolation': isolation,
        'version': version,
        'contentCount': contentCount,
        'active': active,
        'installed': installed,
        'detail': detail,
        'capabilities': capabilities,
        'facts': facts,
        'canSelect': canSelect,
        'canCreate': canCreate,
        'canDelete': canDelete,
        'allowsAutoApply': allowsAutoApply,
        'requiresClosedGame': requiresClosedGame,
      };
}

class LauncherGameUpdateList {
  const LauncherGameUpdateList({
    this.updates = const [],
  });
  final List<GameUpdateCheck> updates;

  factory LauncherGameUpdateList.fromJson(Map<String, dynamic> json) =>
      LauncherGameUpdateList(
        updates: _list(json['updates'], (item) => GameUpdateCheck.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'updates': [for (final item in updates) item.toJson()],
      };
}

class LauncherGameUpdatePolicyView {
  const LauncherGameUpdatePolicyView({
    this.strict = false,
    this.summary = '',
  });
  final bool strict;
  final String summary;

  factory LauncherGameUpdatePolicyView.fromJson(Map<String, dynamic> json) =>
      LauncherGameUpdatePolicyView(
        strict: _bool(json['strict']),
        summary: _string(json['summary']),
      );

  Map<String, dynamic> toJson() => {
        'strict': strict,
        'summary': summary,
      };
}

class LauncherGameVersionList {
  const LauncherGameVersionList({
    this.versions = const [],
  });
  final List<GameVersionInfo> versions;

  factory LauncherGameVersionList.fromJson(Map<String, dynamic> json) =>
      LauncherGameVersionList(
        versions: _list(json['versions'], (item) => GameVersionInfo.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'versions': [for (final item in versions) item.toJson()],
      };
}

class LauncherGameView {
  const LauncherGameView({
    this.id = '',
    this.displayName = '',
    this.ready = false,
    this.summary = '',
    this.next = null,
    this.steps = const [],
    this.instances = const [],
    this.selectedInstanceId = null,
    this.selectedAccountId = null,
    this.targets = const [],
    required this.capabilities,
    this.installState = '',
    this.installDetail = null,
    this.installEvidence = null,
    this.image = null,
    this.selectedSubject = null,
    this.selectedIdentity = null,
    this.nextCommand = null,
    this.facts = const {},
    this.stats = null,
  });
  final String id;
  final String displayName;
  final bool ready;
  final String summary;
  final String? next;
  final List<LauncherStepView> steps;
  final List<LauncherInstanceView> instances;
  final String? selectedInstanceId;
  final String? selectedAccountId;
  final List<LauncherGameTargetView> targets;
  final GameCapabilities capabilities;
  final String installState;
  final String? installDetail;
  final LauncherGameInstallEvidence? installEvidence;
  final ImageRef? image;
  final GameSubjectRef? selectedSubject;
  final LauncherIdentityView? selectedIdentity;
  final LauncherNextCommand? nextCommand;
  final Map<String, String> facts;
  final LauncherPlayGameStatsView? stats;

  factory LauncherGameView.fromJson(Map<String, dynamic> json) =>
      LauncherGameView(
        id: _string(json['id']),
        displayName: _string(json['displayName']),
        ready: _bool(json['ready']),
        summary: _string(json['summary']),
        next: _stringOrNull(json['next']),
        steps: _list(json['steps'], (item) => LauncherStepView.fromJson(_object(item))),
        instances: _list(json['instances'], (item) => LauncherInstanceView.fromJson(_object(item))),
        selectedInstanceId: _stringOrNull(json['selectedInstanceId']),
        selectedAccountId: _stringOrNull(json['selectedAccountId']),
        targets: _list(json['targets'], (item) => LauncherGameTargetView.fromJson(_object(item))),
        capabilities: GameCapabilities.fromJson(_object(json['capabilities'])),
        installState: _string(json['installState']),
        installDetail: _stringOrNull(json['installDetail']),
        installEvidence: json['installEvidence'] == null ? null : LauncherGameInstallEvidence.fromJson(_object(json['installEvidence'])),
        image: json['image'] == null ? null : ImageRef.fromJson(_object(json['image'])),
        selectedSubject: json['selectedSubject'] == null ? null : GameSubjectRef.fromJson(_object(json['selectedSubject'])),
        selectedIdentity: json['selectedIdentity'] == null ? null : LauncherIdentityView.fromJson(_object(json['selectedIdentity'])),
        nextCommand: json['nextCommand'] == null ? null : LauncherNextCommand.fromJson(_object(json['nextCommand'])),
        facts: _map(json['facts'], (item) => _string(item)),
        stats: json['stats'] == null ? null : LauncherPlayGameStatsView.fromJson(_object(json['stats'])),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'displayName': displayName,
        'ready': ready,
        'summary': summary,
        'next': next,
        'steps': [for (final item in steps) item.toJson()],
        'instances': [for (final item in instances) item.toJson()],
        'selectedInstanceId': selectedInstanceId,
        'selectedAccountId': selectedAccountId,
        'targets': [for (final item in targets) item.toJson()],
        'capabilities': capabilities.toJson(),
        'installState': installState,
        'installDetail': installDetail,
        'installEvidence': installEvidence?.toJson(),
        'image': image?.toJson(),
        'selectedSubject': selectedSubject?.toJson(),
        'selectedIdentity': selectedIdentity?.toJson(),
        'nextCommand': nextCommand?.toJson(),
        'facts': facts,
        'stats': stats?.toJson(),
      };
}

class LauncherIdentityView {
  const LauncherIdentityView({
    this.kind = '',
    this.id = '',
    this.displayName = '',
  });
  final String kind;
  final String id;
  final String displayName;

  factory LauncherIdentityView.fromJson(Map<String, dynamic> json) =>
      LauncherIdentityView(
        kind: _string(json['kind']),
        id: _string(json['id']),
        displayName: _string(json['displayName']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'id': id,
        'displayName': displayName,
      };
}

class LauncherInstanceActivity {
  const LauncherInstanceActivity({
    this.running = false,
    this.sessionId = null,
    this.startedAt = null,
    this.playedSeconds = 0,
    this.lastPlayedAt = null,
  });
  final bool running;
  final String? sessionId;
  final String? startedAt;
  final int playedSeconds;
  final String? lastPlayedAt;

  factory LauncherInstanceActivity.fromJson(Map<String, dynamic> json) =>
      LauncherInstanceActivity(
        running: _bool(json['running']),
        sessionId: _stringOrNull(json['sessionId']),
        startedAt: _stringOrNull(json['startedAt']),
        playedSeconds: _int(json['playedSeconds']),
        lastPlayedAt: _stringOrNull(json['lastPlayedAt']),
      );

  Map<String, dynamic> toJson() => {
        'running': running,
        'sessionId': sessionId,
        'startedAt': startedAt,
        'playedSeconds': playedSeconds,
        'lastPlayedAt': lastPlayedAt,
      };
}

class LauncherInstanceMetadata {
  const LauncherInstanceMetadata({
    this.description = null,
    this.order = 0,
    this.environment = const {},
  });
  final String? description;
  final int order;
  final Map<String, String> environment;

  factory LauncherInstanceMetadata.fromJson(Map<String, dynamic> json) =>
      LauncherInstanceMetadata(
        description: _stringOrNull(json['description']),
        order: _int(json['order']),
        environment: _map(json['environment'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'description': description,
        'order': order,
        'environment': environment,
      };
}

class LauncherInstanceView {
  const LauncherInstanceView({
    this.id = '',
    this.name = '',
    this.gameId = '',
    this.gameVersion = null,
    this.selected = false,
    this.installed = false,
    this.pendingInstall = false,
    this.accountId = null,
    this.facts = const {},
    this.image = null,
    this.activity = null,
    this.metadata = null,
  });
  final String id;
  final String name;
  final String gameId;
  final String? gameVersion;
  final bool selected;
  final bool installed;
  final bool pendingInstall;
  final String? accountId;
  final Map<String, String> facts;
  final ImageRef? image;
  final LauncherInstanceActivity? activity;
  final LauncherInstanceMetadata? metadata;

  factory LauncherInstanceView.fromJson(Map<String, dynamic> json) =>
      LauncherInstanceView(
        id: _string(json['id']),
        name: _string(json['name']),
        gameId: _string(json['gameId']),
        gameVersion: _stringOrNull(json['gameVersion']),
        selected: _bool(json['selected']),
        installed: _bool(json['installed']),
        pendingInstall: _bool(json['pendingInstall']),
        accountId: _stringOrNull(json['accountId']),
        facts: _map(json['facts'], (item) => _string(item)),
        image: json['image'] == null ? null : ImageRef.fromJson(_object(json['image'])),
        activity: json['activity'] == null ? null : LauncherInstanceActivity.fromJson(_object(json['activity'])),
        metadata: json['metadata'] == null ? null : LauncherInstanceMetadata.fromJson(_object(json['metadata'])),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'gameId': gameId,
        'gameVersion': gameVersion,
        'selected': selected,
        'installed': installed,
        'pendingInstall': pendingInstall,
        'accountId': accountId,
        'facts': facts,
        'image': image?.toJson(),
        'activity': activity?.toJson(),
        'metadata': metadata?.toJson(),
      };
}

class LauncherNextCommand {
  const LauncherNextCommand({
    this.route = '',
    this.arguments = const [],
  });
  final String route;
  final List<String> arguments;

  factory LauncherNextCommand.fromJson(Map<String, dynamic> json) =>
      LauncherNextCommand(
        route: _string(json['route']),
        arguments: _list(json['arguments'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'route': route,
        'arguments': arguments,
      };
}

class LauncherOperationListView {
  const LauncherOperationListView({
    this.operations = const [],
  });
  final List<LauncherOperationSummaryView> operations;

  factory LauncherOperationListView.fromJson(Map<String, dynamic> json) =>
      LauncherOperationListView(
        operations: _list(json['operations'], (item) => LauncherOperationSummaryView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'operations': [for (final item in operations) item.toJson()],
      };
}

class LauncherOperationSummaryView {
  const LauncherOperationSummaryView({
    this.operationId = '',
    this.title = '',
    this.status = '',
    this.fraction = 0,
    this.stage = null,
    this.startedAt = '',
    this.completedAt = null,
  });
  final String operationId;
  final String title;
  final String status;
  final double fraction;
  final String? stage;
  final String startedAt;
  final String? completedAt;

  factory LauncherOperationSummaryView.fromJson(Map<String, dynamic> json) =>
      LauncherOperationSummaryView(
        operationId: _string(json['operationId']),
        title: _string(json['title']),
        status: _string(json['status']),
        fraction: _double(json['fraction']),
        stage: _stringOrNull(json['stage']),
        startedAt: _string(json['startedAt']),
        completedAt: _stringOrNull(json['completedAt']),
      );

  Map<String, dynamic> toJson() => {
        'operationId': operationId,
        'title': title,
        'status': status,
        'fraction': fraction,
        'stage': stage,
        'startedAt': startedAt,
        'completedAt': completedAt,
      };
}

class LauncherOverview {
  const LauncherOverview({
    this.accounts = const [],
    this.selectedAccountId = null,
    this.games = const [],
  });
  final List<LauncherAccountView> accounts;
  final String? selectedAccountId;
  final List<LauncherGameView> games;

  factory LauncherOverview.fromJson(Map<String, dynamic> json) =>
      LauncherOverview(
        accounts: _list(json['accounts'], (item) => LauncherAccountView.fromJson(_object(item))),
        selectedAccountId: _stringOrNull(json['selectedAccountId']),
        games: _list(json['games'], (item) => LauncherGameView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'accounts': [for (final item in accounts) item.toJson()],
        'selectedAccountId': selectedAccountId,
        'games': [for (final item in games) item.toJson()],
      };
}

class LauncherPlayGameStatsView {
  const LauncherPlayGameStatsView({
    this.gameId = '',
    this.totalSeconds = 0,
    this.sessionCount = 0,
    this.firstPlayedAt = null,
    this.lastPlayedAt = null,
    this.lastSessionSeconds = 0,
    this.longestSessionSeconds = 0,
    this.instances = const [],
    this.running = false,
    this.currentSeconds = 0,
  });
  final String gameId;
  final int totalSeconds;
  final int sessionCount;
  final String? firstPlayedAt;
  final String? lastPlayedAt;
  final int lastSessionSeconds;
  final int longestSessionSeconds;
  final List<PlayInstanceStats> instances;
  final bool running;
  final int currentSeconds;

  factory LauncherPlayGameStatsView.fromJson(Map<String, dynamic> json) =>
      LauncherPlayGameStatsView(
        gameId: _string(json['gameId']),
        totalSeconds: _int(json['totalSeconds']),
        sessionCount: _int(json['sessionCount']),
        firstPlayedAt: _stringOrNull(json['firstPlayedAt']),
        lastPlayedAt: _stringOrNull(json['lastPlayedAt']),
        lastSessionSeconds: _int(json['lastSessionSeconds']),
        longestSessionSeconds: _int(json['longestSessionSeconds']),
        instances: _list(json['instances'], (item) => PlayInstanceStats.fromJson(_object(item))),
        running: _bool(json['running']),
        currentSeconds: _int(json['currentSeconds']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'totalSeconds': totalSeconds,
        'sessionCount': sessionCount,
        'firstPlayedAt': firstPlayedAt,
        'lastPlayedAt': lastPlayedAt,
        'lastSessionSeconds': lastSessionSeconds,
        'longestSessionSeconds': longestSessionSeconds,
        'instances': [for (final item in instances) item.toJson()],
        'running': running,
        'currentSeconds': currentSeconds,
      };
}

class LauncherSaveSetList {
  const LauncherSaveSetList({
    this.sets = const [],
  });
  final List<LauncherSaveSetView> sets;

  factory LauncherSaveSetList.fromJson(Map<String, dynamic> json) =>
      LauncherSaveSetList(
        sets: _list(json['sets'], (item) => LauncherSaveSetView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'sets': [for (final item in sets) item.toJson()],
      };
}

class LauncherSaveSetView {
  const LauncherSaveSetView({
    this.gameId = '',
    this.instanceId = '',
    this.displayName = '',
    this.gameVersion = null,
    this.roots = 0,
    this.snapshots = 0,
    this.lastSnapshotAt = null,
  });
  final String gameId;
  final String instanceId;
  final String displayName;
  final String? gameVersion;
  final int roots;
  final int snapshots;
  final String? lastSnapshotAt;

  factory LauncherSaveSetView.fromJson(Map<String, dynamic> json) =>
      LauncherSaveSetView(
        gameId: _string(json['gameId']),
        instanceId: _string(json['instanceId']),
        displayName: _string(json['displayName']),
        gameVersion: _stringOrNull(json['gameVersion']),
        roots: _int(json['roots']),
        snapshots: _int(json['snapshots']),
        lastSnapshotAt: _stringOrNull(json['lastSnapshotAt']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'displayName': displayName,
        'gameVersion': gameVersion,
        'roots': roots,
        'snapshots': snapshots,
        'lastSnapshotAt': lastSnapshotAt,
      };
}

class LauncherServerBrowserList {
  const LauncherServerBrowserList({
    this.servers = const [],
    this.next = null,
  });
  final List<LauncherServerBrowserView> servers;
  final String? next;

  factory LauncherServerBrowserList.fromJson(Map<String, dynamic> json) =>
      LauncherServerBrowserList(
        servers: _list(json['servers'], (item) => LauncherServerBrowserView.fromJson(_object(item))),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'servers': [for (final item in servers) item.toJson()],
        'next': next,
      };
}

class LauncherServerBrowserView {
  const LauncherServerBrowserView({
    this.id = '',
    this.name = '',
    this.address = '',
    this.gameId = '',
    this.players = null,
    this.maxPlayers = null,
    this.pingMs = null,
    this.favorite = false,
    this.passwordProtected = false,
    this.status = '',
    this.region = null,
    this.map = null,
    this.facts = const {},
  });
  final String id;
  final String name;
  final String address;
  final String gameId;
  final int? players;
  final int? maxPlayers;
  final int? pingMs;
  final bool favorite;
  final bool passwordProtected;
  final String status;
  final String? region;
  final String? map;
  final Map<String, String> facts;

  factory LauncherServerBrowserView.fromJson(Map<String, dynamic> json) =>
      LauncherServerBrowserView(
        id: _string(json['id']),
        name: _string(json['name']),
        address: _string(json['address']),
        gameId: _string(json['gameId']),
        players: _intOrNull(json['players']),
        maxPlayers: _intOrNull(json['maxPlayers']),
        pingMs: _intOrNull(json['pingMs']),
        favorite: _bool(json['favorite']),
        passwordProtected: _bool(json['passwordProtected']),
        status: _string(json['status']),
        region: _stringOrNull(json['region']),
        map: _stringOrNull(json['map']),
        facts: _map(json['facts'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'address': address,
        'gameId': gameId,
        'players': players,
        'maxPlayers': maxPlayers,
        'pingMs': pingMs,
        'favorite': favorite,
        'passwordProtected': passwordProtected,
        'status': status,
        'region': region,
        'map': map,
        'facts': facts,
      };
}

class LauncherSettingView {
  const LauncherSettingView({
    this.key = '',
    this.value = '',
    this.source = '',
    this.defaultValue = '',
    this.description = null,
    this.allowed = const [],
  });
  final String key;
  final String value;
  final String source;
  final String defaultValue;
  final String? description;
  final List<String> allowed;

  factory LauncherSettingView.fromJson(Map<String, dynamic> json) =>
      LauncherSettingView(
        key: _string(json['key']),
        value: _string(json['value']),
        source: _string(json['source']),
        defaultValue: _string(json['default']),
        description: _stringOrNull(json['description']),
        allowed: _list(json['allowed'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'key': key,
        'value': value,
        'source': source,
        'default': defaultValue,
        'description': description,
        'allowed': allowed,
      };
}

class LauncherSettingsList {
  const LauncherSettingsList({
    this.settings = const [],
  });
  final List<LauncherSettingView> settings;

  factory LauncherSettingsList.fromJson(Map<String, dynamic> json) =>
      LauncherSettingsList(
        settings: _list(json['settings'], (item) => LauncherSettingView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'settings': [for (final item in settings) item.toJson()],
      };
}

class LauncherShareCheckView {
  const LauncherShareCheckView({
    required this.profile,
    this.status = '',
    this.remoteRevision = 0,
    this.detail = null,
  });
  final LauncherShareProfileView profile;
  final String status;
  final int remoteRevision;
  final String? detail;

  factory LauncherShareCheckView.fromJson(Map<String, dynamic> json) =>
      LauncherShareCheckView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        status: _string(json['status']),
        remoteRevision: _int(json['remoteRevision']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'status': status,
        'remoteRevision': remoteRevision,
        'detail': detail,
      };
}

class LauncherShareCodeView {
  const LauncherShareCodeView({
    required this.profile,
    this.code = '',
  });
  final LauncherShareProfileView profile;
  final String code;

  factory LauncherShareCodeView.fromJson(Map<String, dynamic> json) =>
      LauncherShareCodeView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        code: _string(json['code']),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'code': code,
      };
}

class LauncherShareFileView {
  const LauncherShareFileView({
    this.id = '',
    this.change = '',
    this.name = '',
    this.version = null,
    this.size = 0,
    this.required = false,
    this.trusted = false,
    this.reason = null,
  });
  final String id;
  final String change;
  final String name;
  final String? version;
  final int size;
  final bool required;
  final bool trusted;
  final String? reason;

  factory LauncherShareFileView.fromJson(Map<String, dynamic> json) =>
      LauncherShareFileView(
        id: _string(json['id']),
        change: _string(json['change']),
        name: _string(json['name']),
        version: _stringOrNull(json['version']),
        size: _int(json['size']),
        required: _bool(json['required']),
        trusted: _bool(json['trusted']),
        reason: _stringOrNull(json['reason']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'change': change,
        'name': name,
        'version': version,
        'size': size,
        'required': required,
        'trusted': trusted,
        'reason': reason,
      };
}

class LauncherShareImportView {
  const LauncherShareImportView({
    required this.profile,
    this.updated = false,
    this.applied = const [],
    this.warnings = const [],
  });
  final LauncherShareProfileView profile;
  final bool updated;
  final List<String> applied;
  final List<String> warnings;

  factory LauncherShareImportView.fromJson(Map<String, dynamic> json) =>
      LauncherShareImportView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        updated: _bool(json['updated']),
        applied: _list(json['applied'], (item) => _string(item)),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'updated': updated,
        'applied': applied,
        'warnings': warnings,
      };
}

class LauncherSharePreviewView {
  const LauncherSharePreviewView({
    this.name = '',
    this.profileName = '',
    this.gameId = '',
    this.gameName = '',
    this.revision = 0,
    this.revisionId = '',
    this.codeLength = 0,
    this.sourceKind = '',
    this.feed = null,
    this.canApply = false,
    this.summary = '',
    this.steps = const [],
    this.sources = const [],
    this.downloadBytes = 0,
    this.conflicts = const [],
    this.warnings = const [],
    this.planId = '',
    this.files = const [],
  });
  final String name;
  final String profileName;
  final String gameId;
  final String gameName;
  final int revision;
  final String revisionId;
  final int codeLength;
  final String sourceKind;
  final String? feed;
  final bool canApply;
  final String summary;
  final List<String> steps;
  final List<LauncherShareSourceView> sources;
  final int downloadBytes;
  final List<String> conflicts;
  final List<String> warnings;
  final String planId;
  final List<LauncherShareFileView> files;

  factory LauncherSharePreviewView.fromJson(Map<String, dynamic> json) =>
      LauncherSharePreviewView(
        name: _string(json['name']),
        profileName: _string(json['profileName']),
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        revision: _int(json['revision']),
        revisionId: _string(json['revisionId']),
        codeLength: _int(json['codeLength']),
        sourceKind: _string(json['sourceKind']),
        feed: _stringOrNull(json['feed']),
        canApply: _bool(json['canApply']),
        summary: _string(json['summary']),
        steps: _list(json['steps'], (item) => _string(item)),
        sources: _list(json['sources'], (item) => LauncherShareSourceView.fromJson(_object(item))),
        downloadBytes: _int(json['downloadBytes']),
        conflicts: _list(json['conflicts'], (item) => _string(item)),
        warnings: _list(json['warnings'], (item) => _string(item)),
        planId: _string(json['planId']),
        files: _list(json['files'], (item) => LauncherShareFileView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'profileName': profileName,
        'gameId': gameId,
        'gameName': gameName,
        'revision': revision,
        'revisionId': revisionId,
        'codeLength': codeLength,
        'sourceKind': sourceKind,
        'feed': feed,
        'canApply': canApply,
        'summary': summary,
        'steps': steps,
        'sources': [for (final item in sources) item.toJson()],
        'downloadBytes': downloadBytes,
        'conflicts': conflicts,
        'warnings': warnings,
        'planId': planId,
        'files': [for (final item in files) item.toJson()],
      };
}

class LauncherShareProfileList {
  const LauncherShareProfileList({
    this.profiles = const [],
  });
  final List<LauncherShareProfileView> profiles;

  factory LauncherShareProfileList.fromJson(Map<String, dynamic> json) =>
      LauncherShareProfileList(
        profiles: _list(json['profiles'], (item) => LauncherShareProfileView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'profiles': [for (final item in profiles) item.toJson()],
      };
}

class LauncherShareProfileView {
  const LauncherShareProfileView({
    this.profileId = '',
    this.name = '',
    this.profileName = '',
    this.gameId = '',
    this.gameName = '',
    this.revision = 0,
    this.revisionId = '',
    this.role = '',
    this.policy = '',
    this.localTarget = null,
    this.feed = null,
    this.sourceKind = '',
    this.attachments = 0,
    this.approximateBytes = 0,
    this.description = null,
    this.author = null,
    this.createdAt = '',
    this.updatedAt = '',
    this.lastCheckedAt = null,
    this.lastError = null,
    this.publishedPath = null,
    this.publishedRevisionId = null,
    this.autoApply = false,
    this.history = const [],
  });
  final String profileId;
  final String name;
  final String profileName;
  final String gameId;
  final String gameName;
  final int revision;
  final String revisionId;
  final String role;
  final String policy;
  final String? localTarget;
  final String? feed;
  final String sourceKind;
  final int attachments;
  final int approximateBytes;
  final String? description;
  final String? author;
  final String createdAt;
  final String updatedAt;
  final String? lastCheckedAt;
  final String? lastError;
  final String? publishedPath;
  final String? publishedRevisionId;
  final bool autoApply;
  final List<LauncherShareRevisionView> history;

  factory LauncherShareProfileView.fromJson(Map<String, dynamic> json) =>
      LauncherShareProfileView(
        profileId: _string(json['profileId']),
        name: _string(json['name']),
        profileName: _string(json['profileName']),
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        revision: _int(json['revision']),
        revisionId: _string(json['revisionId']),
        role: _string(json['role']),
        policy: _string(json['policy']),
        localTarget: _stringOrNull(json['localTarget']),
        feed: _stringOrNull(json['feed']),
        sourceKind: _string(json['sourceKind']),
        attachments: _int(json['attachments']),
        approximateBytes: _int(json['approximateBytes']),
        description: _stringOrNull(json['description']),
        author: _stringOrNull(json['author']),
        createdAt: _string(json['createdAt']),
        updatedAt: _string(json['updatedAt']),
        lastCheckedAt: _stringOrNull(json['lastCheckedAt']),
        lastError: _stringOrNull(json['lastError']),
        publishedPath: _stringOrNull(json['publishedPath']),
        publishedRevisionId: _stringOrNull(json['publishedRevisionId']),
        autoApply: _bool(json['autoApply']),
        history: _list(json['history'], (item) => LauncherShareRevisionView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'profileId': profileId,
        'name': name,
        'profileName': profileName,
        'gameId': gameId,
        'gameName': gameName,
        'revision': revision,
        'revisionId': revisionId,
        'role': role,
        'policy': policy,
        'localTarget': localTarget,
        'feed': feed,
        'sourceKind': sourceKind,
        'attachments': attachments,
        'approximateBytes': approximateBytes,
        'description': description,
        'author': author,
        'createdAt': createdAt,
        'updatedAt': updatedAt,
        'lastCheckedAt': lastCheckedAt,
        'lastError': lastError,
        'publishedPath': publishedPath,
        'publishedRevisionId': publishedRevisionId,
        'autoApply': autoApply,
        'history': [for (final item in history) item.toJson()],
      };
}

class LauncherSharePublishView {
  const LauncherSharePublishView({
    required this.profile,
    this.path = '',
    this.refreshed = false,
  });
  final LauncherShareProfileView profile;
  final String path;
  final bool refreshed;

  factory LauncherSharePublishView.fromJson(Map<String, dynamic> json) =>
      LauncherSharePublishView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        path: _string(json['path']),
        refreshed: _bool(json['refreshed']),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'path': path,
        'refreshed': refreshed,
      };
}

class LauncherShareRevisionView {
  const LauncherShareRevisionView({
    this.revision = 0,
    this.revisionId = '',
    this.appliedAt = '',
    this.hasSnapshot = false,
  });
  final int revision;
  final String revisionId;
  final String appliedAt;
  final bool hasSnapshot;

  factory LauncherShareRevisionView.fromJson(Map<String, dynamic> json) =>
      LauncherShareRevisionView(
        revision: _int(json['revision']),
        revisionId: _string(json['revisionId']),
        appliedAt: _string(json['appliedAt']),
        hasSnapshot: _bool(json['hasSnapshot']),
      );

  Map<String, dynamic> toJson() => {
        'revision': revision,
        'revisionId': revisionId,
        'appliedAt': appliedAt,
        'hasSnapshot': hasSnapshot,
      };
}

class LauncherShareRollbackView {
  const LauncherShareRollbackView({
    required this.profile,
    this.fromRevision = 0,
    this.toRevision = 0,
    this.applied = const [],
    this.warnings = const [],
  });
  final LauncherShareProfileView profile;
  final int fromRevision;
  final int toRevision;
  final List<String> applied;
  final List<String> warnings;

  factory LauncherShareRollbackView.fromJson(Map<String, dynamic> json) =>
      LauncherShareRollbackView(
        profile: LauncherShareProfileView.fromJson(_object(json['profile'])),
        fromRevision: _int(json['fromRevision']),
        toRevision: _int(json['toRevision']),
        applied: _list(json['applied'], (item) => _string(item)),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'fromRevision': fromRevision,
        'toRevision': toRevision,
        'applied': applied,
        'warnings': warnings,
      };
}

class LauncherShareSourceView {
  const LauncherShareSourceView({
    this.kind = '',
    this.prefix = '',
    this.purpose = '',
  });
  final String kind;
  final String prefix;
  final String purpose;

  factory LauncherShareSourceView.fromJson(Map<String, dynamic> json) =>
      LauncherShareSourceView(
        kind: _string(json['kind']),
        prefix: _string(json['prefix']),
        purpose: _string(json['purpose']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'prefix': prefix,
        'purpose': purpose,
      };
}

class LauncherShareSyncItemView {
  const LauncherShareSyncItemView({
    this.profileId = '',
    this.name = '',
    this.status = '',
    this.revision = 0,
    this.detail = null,
  });
  final String profileId;
  final String name;
  final String status;
  final int revision;
  final String? detail;

  factory LauncherShareSyncItemView.fromJson(Map<String, dynamic> json) =>
      LauncherShareSyncItemView(
        profileId: _string(json['profileId']),
        name: _string(json['name']),
        status: _string(json['status']),
        revision: _int(json['revision']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'profileId': profileId,
        'name': name,
        'status': status,
        'revision': revision,
        'detail': detail,
      };
}

class LauncherShareSyncView {
  const LauncherShareSyncView({
    this.items = const [],
    this.succeeded = false,
  });
  final List<LauncherShareSyncItemView> items;
  final bool succeeded;

  factory LauncherShareSyncView.fromJson(Map<String, dynamic> json) =>
      LauncherShareSyncView(
        items: _list(json['items'], (item) => LauncherShareSyncItemView.fromJson(_object(item))),
        succeeded: _bool(json['succeeded']),
      );

  Map<String, dynamic> toJson() => {
        'items': [for (final item in items) item.toJson()],
        'succeeded': succeeded,
      };
}

class LauncherShareTargetList {
  const LauncherShareTargetList({
    this.targets = const [],
    this.errors = const [],
  });
  final List<LauncherShareTargetView> targets;
  final List<String> errors;

  factory LauncherShareTargetList.fromJson(Map<String, dynamic> json) =>
      LauncherShareTargetList(
        targets: _list(json['targets'], (item) => LauncherShareTargetView.fromJson(_object(item))),
        errors: _list(json['errors'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'targets': [for (final item in targets) item.toJson()],
        'errors': errors,
      };
}

class LauncherShareTargetView {
  const LauncherShareTargetView({
    this.gameId = '',
    this.gameName = '',
    this.id = '',
    this.name = '',
    this.version = null,
    this.detail = '',
    this.contentCount = 0,
    this.kind = '',
    this.isolation = '',
    this.canSelect = false,
    this.allowsAutoApply = false,
  });
  final String gameId;
  final String gameName;
  final String id;
  final String name;
  final String? version;
  final String detail;
  final int contentCount;
  final String kind;
  final String isolation;
  final bool canSelect;
  final bool allowsAutoApply;

  factory LauncherShareTargetView.fromJson(Map<String, dynamic> json) =>
      LauncherShareTargetView(
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        id: _string(json['id']),
        name: _string(json['name']),
        version: _stringOrNull(json['version']),
        detail: _string(json['detail']),
        contentCount: _int(json['contentCount']),
        kind: _string(json['kind']),
        isolation: _string(json['isolation']),
        canSelect: _bool(json['canSelect']),
        allowsAutoApply: _bool(json['allowsAutoApply']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'gameName': gameName,
        'id': id,
        'name': name,
        'version': version,
        'detail': detail,
        'contentCount': contentCount,
        'kind': kind,
        'isolation': isolation,
        'canSelect': canSelect,
        'allowsAutoApply': allowsAutoApply,
      };
}

class LauncherStepView {
  const LauncherStepView({
    this.label = '',
    this.done = false,
    this.command = null,
  });
  final String label;
  final bool done;
  final String? command;

  factory LauncherStepView.fromJson(Map<String, dynamic> json) =>
      LauncherStepView(
        label: _string(json['label']),
        done: _bool(json['done']),
        command: _stringOrNull(json['command']),
      );

  Map<String, dynamic> toJson() => {
        'label': label,
        'done': done,
        'command': command,
      };
}

class LauncherUpdateApplyView {
  const LauncherUpdateApplyView({
    this.version = '',
    this.path = '',
    this.archive = '',
    this.restartRequired = false,
  });
  final String version;
  final String path;
  final String archive;
  final bool restartRequired;

  factory LauncherUpdateApplyView.fromJson(Map<String, dynamic> json) =>
      LauncherUpdateApplyView(
        version: _string(json['version']),
        path: _string(json['path']),
        archive: _string(json['archive']),
        restartRequired: _bool(json['restartRequired']),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'path': path,
        'archive': archive,
        'restartRequired': restartRequired,
      };
}

class LauncherUpdateRollbackView {
  const LauncherUpdateRollbackView({
    this.version = '',
    this.path = '',
    this.restoredFrom = '',
    this.previous = '',
  });
  final String version;
  final String path;
  final String restoredFrom;
  final String previous;

  factory LauncherUpdateRollbackView.fromJson(Map<String, dynamic> json) =>
      LauncherUpdateRollbackView(
        version: _string(json['version']),
        path: _string(json['path']),
        restoredFrom: _string(json['restoredFrom']),
        previous: _string(json['previous']),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'path': path,
        'restoredFrom': restoredFrom,
        'previous': previous,
      };
}

class LauncherUpdateView {
  const LauncherUpdateView({
    this.channel = '',
    this.currentVersion = '',
    this.latestVersion = '',
    this.available = false,
    this.verified = false,
    this.source = '',
    this.notes = null,
  });
  final String channel;
  final String currentVersion;
  final String latestVersion;
  final bool available;
  final bool verified;
  final String source;
  final String? notes;

  factory LauncherUpdateView.fromJson(Map<String, dynamic> json) =>
      LauncherUpdateView(
        channel: _string(json['channel']),
        currentVersion: _string(json['currentVersion']),
        latestVersion: _string(json['latestVersion']),
        available: _bool(json['available']),
        verified: _bool(json['verified']),
        source: _string(json['source']),
        notes: _stringOrNull(json['notes']),
      );

  Map<String, dynamic> toJson() => {
        'channel': channel,
        'currentVersion': currentVersion,
        'latestVersion': latestVersion,
        'available': available,
        'verified': verified,
        'source': source,
        'notes': notes,
      };
}

class ModuleAuditEntry {
  const ModuleAuditEntry({
    this.id = '',
    this.verification = '',
    this.permissions = const [],
    this.capabilities = const [],
    this.kind = '',
    this.origin = '',
    this.distribution = '',
    this.execution = '',
  });
  final String id;
  final String verification;
  final List<String> permissions;
  final List<String> capabilities;
  final String kind;
  final String origin;
  final String distribution;
  final String execution;

  factory ModuleAuditEntry.fromJson(Map<String, dynamic> json) =>
      ModuleAuditEntry(
        id: _string(json['id']),
        verification: _string(json['verification']),
        permissions: _list(json['permissions'], (item) => _string(item)),
        capabilities: _list(json['capabilities'], (item) => _string(item)),
        kind: _string(json['kind']),
        origin: _string(json['origin']),
        distribution: _string(json['distribution']),
        execution: _string(json['execution']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'verification': verification,
        'permissions': permissions,
        'capabilities': capabilities,
        'kind': kind,
        'origin': origin,
        'distribution': distribution,
        'execution': execution,
      };
}

class ModuleAuditView {
  const ModuleAuditView({
    this.trustMode = '',
    this.healthy = false,
    this.modules = const [],
    this.errors = const [],
    this.revocation = '',
    this.trustStore = '',
    this.trustStorePath = '',
    this.trustRecords = 0,
    this.warning = '',
    this.bundledRoots = const [],
  });
  final String trustMode;
  final bool healthy;
  final List<ModuleAuditEntry> modules;
  final List<String> errors;
  final String revocation;
  final String trustStore;
  final String trustStorePath;
  final int trustRecords;
  final String warning;
  final List<String> bundledRoots;

  factory ModuleAuditView.fromJson(Map<String, dynamic> json) =>
      ModuleAuditView(
        trustMode: _string(json['trustMode']),
        healthy: _bool(json['healthy']),
        modules: _list(json['modules'], (item) => ModuleAuditEntry.fromJson(_object(item))),
        errors: _list(json['errors'], (item) => _string(item)),
        revocation: _string(json['revocation']),
        trustStore: _string(json['trustStore']),
        trustStorePath: _string(json['trustStorePath']),
        trustRecords: _int(json['trustRecords']),
        warning: _string(json['warning']),
        bundledRoots: _list(json['bundledRoots'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'trustMode': trustMode,
        'healthy': healthy,
        'modules': [for (final item in modules) item.toJson()],
        'errors': errors,
        'revocation': revocation,
        'trustStore': trustStore,
        'trustStorePath': trustStorePath,
        'trustRecords': trustRecords,
        'warning': warning,
        'bundledRoots': bundledRoots,
      };
}

class ModuleCheckView {
  const ModuleCheckView({
    this.project = '',
    this.module = '',
    this.assembly = '',
    this.abi = '',
    this.tests = false,
    this.loaded = false,
  });
  final String project;
  final String module;
  final String assembly;
  final String abi;
  final bool tests;
  final bool loaded;

  factory ModuleCheckView.fromJson(Map<String, dynamic> json) =>
      ModuleCheckView(
        project: _string(json['project']),
        module: _string(json['module']),
        assembly: _string(json['assembly']),
        abi: _string(json['abi']),
        tests: _bool(json['tests']),
        loaded: _bool(json['loaded']),
      );

  Map<String, dynamic> toJson() => {
        'project': project,
        'module': module,
        'assembly': assembly,
        'abi': abi,
        'tests': tests,
        'loaded': loaded,
      };
}

class ModuleGameContribution {
  const ModuleGameContribution({
    this.id = '',
    this.name = '',
    this.storeIds = null,
    this.executable = null,
    this.roots = null,
    this.tools = null,
  });
  final String id;
  final String name;
  final Map<String, String>? storeIds;
  final String? executable;
  final List<String>? roots;
  final List<String>? tools;

  factory ModuleGameContribution.fromJson(Map<String, dynamic> json) =>
      ModuleGameContribution(
        id: _string(json['id']),
        name: _string(json['name']),
        storeIds: json['storeIds'] == null ? null : _map(json['storeIds'], (item) => _string(item)),
        executable: _stringOrNull(json['executable']),
        roots: json['roots'] == null ? null : _list(json['roots'], (item) => _string(item)),
        tools: json['tools'] == null ? null : _list(json['tools'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'storeIds': storeIds,
        'executable': executable,
        'roots': roots,
        'tools': tools,
      };
}

class ModuleListEntry {
  const ModuleListEntry({
    this.id = '',
    this.version = '',
    this.entry = '',
    this.assembly = '',
    this.directory = '',
    this.permissions = const [],
    this.settings = const [],
    this.capabilities = const [],
    this.signed = false,
    this.verification = '',
    this.kind = '',
    this.root = '',
    this.origin = '',
    this.distribution = '',
    this.execution = '',
  });
  final String id;
  final String version;
  final String entry;
  final String assembly;
  final String directory;
  final List<String> permissions;
  final List<String> settings;
  final List<String> capabilities;
  final bool signed;
  final String verification;
  final String kind;
  final String root;
  final String origin;
  final String distribution;
  final String execution;

  factory ModuleListEntry.fromJson(Map<String, dynamic> json) =>
      ModuleListEntry(
        id: _string(json['id']),
        version: _string(json['version']),
        entry: _string(json['entry']),
        assembly: _string(json['assembly']),
        directory: _string(json['directory']),
        permissions: _list(json['permissions'], (item) => _string(item)),
        settings: _list(json['settings'], (item) => _string(item)),
        capabilities: _list(json['capabilities'], (item) => _string(item)),
        signed: _bool(json['signed']),
        verification: _string(json['verification']),
        kind: _string(json['kind']),
        root: _string(json['root']),
        origin: _string(json['origin']),
        distribution: _string(json['distribution']),
        execution: _string(json['execution']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'entry': entry,
        'assembly': assembly,
        'directory': directory,
        'permissions': permissions,
        'settings': settings,
        'capabilities': capabilities,
        'signed': signed,
        'verification': verification,
        'kind': kind,
        'root': root,
        'origin': origin,
        'distribution': distribution,
        'execution': execution,
      };
}

class ModuleListView {
  const ModuleListView({
    this.modules = const [],
    this.trustMode = '',
    this.root = '',
    this.diagnostics = const [],
    this.warning = '',
    this.bundledRoots = const [],
  });
  final List<ModuleListEntry> modules;
  final String trustMode;
  final String root;
  final List<String> diagnostics;
  final String warning;
  final List<String> bundledRoots;

  factory ModuleListView.fromJson(Map<String, dynamic> json) =>
      ModuleListView(
        modules: _list(json['modules'], (item) => ModuleListEntry.fromJson(_object(item))),
        trustMode: _string(json['trustMode']),
        root: _string(json['root']),
        diagnostics: _list(json['diagnostics'], (item) => _string(item)),
        warning: _string(json['warning']),
        bundledRoots: _list(json['bundledRoots'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'modules': [for (final item in modules) item.toJson()],
        'trustMode': trustMode,
        'root': root,
        'diagnostics': diagnostics,
        'warning': warning,
        'bundledRoots': bundledRoots,
      };
}

class ModulePackView {
  const ModulePackView({
    this.project = '',
    this.module = '',
    this.version = '',
    this.package = '',
    this.sha256 = '',
    this.bytes = 0,
    this.signed = false,
    this.abi = '',
  });
  final String project;
  final String module;
  final String version;
  final String package;
  final String sha256;
  final int bytes;
  final bool signed;
  final String abi;

  factory ModulePackView.fromJson(Map<String, dynamic> json) =>
      ModulePackView(
        project: _string(json['project']),
        module: _string(json['module']),
        version: _string(json['version']),
        package: _string(json['package']),
        sha256: _string(json['sha256']),
        bytes: _int(json['bytes']),
        signed: _bool(json['signed']),
        abi: _string(json['abi']),
      );

  Map<String, dynamic> toJson() => {
        'project': project,
        'module': module,
        'version': version,
        'package': package,
        'sha256': sha256,
        'bytes': bytes,
        'signed': signed,
        'abi': abi,
      };
}

class ModuleRegistryCheckEntryView {
  const ModuleRegistryCheckEntryView({
    this.id = '',
    this.version = '',
    this.kind = '',
    this.package = '',
    this.sha256 = '',
    this.abi = '',
    this.signature = '',
    this.valid = false,
    this.error = null,
  });
  final String id;
  final String version;
  final String kind;
  final String package;
  final String sha256;
  final String abi;
  final String signature;
  final bool valid;
  final String? error;

  factory ModuleRegistryCheckEntryView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryCheckEntryView(
        id: _string(json['id']),
        version: _string(json['version']),
        kind: _string(json['kind']),
        package: _string(json['package']),
        sha256: _string(json['sha256']),
        abi: _string(json['abi']),
        signature: _string(json['signature']),
        valid: _bool(json['valid']),
        error: _stringOrNull(json['error']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'kind': kind,
        'package': package,
        'sha256': sha256,
        'abi': abi,
        'signature': signature,
        'valid': valid,
        'error': error,
      };
}

class ModuleRegistryCheckView {
  const ModuleRegistryCheckView({
    this.directory = '',
    this.entries = 0,
    this.packages = 0,
    this.verified = 0,
    this.valid = false,
    this.modules = const [],
    this.error = null,
  });
  final String directory;
  final int entries;
  final int packages;
  final int verified;
  final bool valid;
  final List<ModuleRegistryCheckEntryView> modules;
  final String? error;

  factory ModuleRegistryCheckView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryCheckView(
        directory: _string(json['directory']),
        entries: _int(json['entries']),
        packages: _int(json['packages']),
        verified: _int(json['verified']),
        valid: _bool(json['valid']),
        modules: _list(json['modules'], (item) => ModuleRegistryCheckEntryView.fromJson(_object(item))),
        error: _stringOrNull(json['error']),
      );

  Map<String, dynamic> toJson() => {
        'directory': directory,
        'entries': entries,
        'packages': packages,
        'verified': verified,
        'valid': valid,
        'modules': [for (final item in modules) item.toJson()],
        'error': error,
      };
}

class ModuleRegistryEntryView {
  const ModuleRegistryEntryView({
    this.id = '',
    this.version = '',
    this.kind = '',
    this.displayName = '',
    this.summary = '',
    this.optional = false,
    this.defaultValue = false,
    this.group = null,
    this.tags = const [],
    this.platforms = const [],
    this.supported = false,
    this.dependencies = const [],
    this.packageUrl = '',
    this.sha256 = '',
    this.license = null,
    this.homepage = null,
    this.source = null,
    this.installed = false,
    this.installedVersion = null,
    this.updateAvailable = false,
  });
  final String id;
  final String version;
  final String kind;
  final String displayName;
  final String summary;
  final bool optional;
  final bool defaultValue;
  final String? group;
  final List<String> tags;
  final List<String> platforms;
  final bool supported;
  final List<String> dependencies;
  final String packageUrl;
  final String sha256;
  final String? license;
  final String? homepage;
  final String? source;
  final bool installed;
  final String? installedVersion;
  final bool updateAvailable;

  factory ModuleRegistryEntryView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryEntryView(
        id: _string(json['id']),
        version: _string(json['version']),
        kind: _string(json['kind']),
        displayName: _string(json['displayName']),
        summary: _string(json['summary']),
        optional: _bool(json['optional']),
        defaultValue: _bool(json['default']),
        group: _stringOrNull(json['group']),
        tags: _list(json['tags'], (item) => _string(item)),
        platforms: _list(json['platforms'], (item) => _string(item)),
        supported: _bool(json['supported']),
        dependencies: _list(json['dependencies'], (item) => _string(item)),
        packageUrl: _string(json['packageUrl']),
        sha256: _string(json['sha256']),
        license: _stringOrNull(json['license']),
        homepage: _stringOrNull(json['homepage']),
        source: _stringOrNull(json['source']),
        installed: _bool(json['installed']),
        installedVersion: _stringOrNull(json['installedVersion']),
        updateAvailable: _bool(json['updateAvailable']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'kind': kind,
        'displayName': displayName,
        'summary': summary,
        'optional': optional,
        'default': defaultValue,
        'group': group,
        'tags': tags,
        'platforms': platforms,
        'supported': supported,
        'dependencies': dependencies,
        'packageUrl': packageUrl,
        'sha256': sha256,
        'license': license,
        'homepage': homepage,
        'source': source,
        'installed': installed,
        'installedVersion': installedVersion,
        'updateAvailable': updateAvailable,
      };
}

class ModuleRegistryInstallView {
  const ModuleRegistryInstallView({
    this.requested = '',
    this.source = '',
    this.stale = false,
    this.packages = const [],
  });
  final String requested;
  final String source;
  final bool stale;
  final List<ModuleRegistryInstalledView> packages;

  factory ModuleRegistryInstallView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryInstallView(
        requested: _string(json['requested']),
        source: _string(json['source']),
        stale: _bool(json['stale']),
        packages: _list(json['packages'], (item) => ModuleRegistryInstalledView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'requested': requested,
        'source': source,
        'stale': stale,
        'packages': [for (final item in packages) item.toJson()],
      };
}

class ModuleRegistryInstalledView {
  const ModuleRegistryInstalledView({
    this.id = '',
    this.version = '',
    this.path = '',
    this.replaced = false,
    this.backup = null,
  });
  final String id;
  final String version;
  final String path;
  final bool replaced;
  final String? backup;

  factory ModuleRegistryInstalledView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryInstalledView(
        id: _string(json['id']),
        version: _string(json['version']),
        path: _string(json['path']),
        replaced: _bool(json['replaced']),
        backup: _stringOrNull(json['backup']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'path': path,
        'replaced': replaced,
        'backup': backup,
      };
}

class ModuleRegistrySourceView {
  const ModuleRegistrySourceView({
    this.name = '',
    this.source = '',
    this.stale = false,
    this.warning = null,
  });
  final String name;
  final String source;
  final bool stale;
  final String? warning;

  factory ModuleRegistrySourceView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistrySourceView(
        name: _string(json['name']),
        source: _string(json['source']),
        stale: _bool(json['stale']),
        warning: _stringOrNull(json['warning']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'source': source,
        'stale': stale,
        'warning': warning,
      };
}

class ModuleRegistryUpdateRow {
  const ModuleRegistryUpdateRow({
    this.id = '',
    this.from = '',
    this.to = null,
    this.status = '',
    this.backup = null,
    this.path = null,
    this.reason = null,
  });
  final String id;
  final String from;
  final String? to;
  final String status;
  final String? backup;
  final String? path;
  final String? reason;

  factory ModuleRegistryUpdateRow.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryUpdateRow(
        id: _string(json['id']),
        from: _string(json['from']),
        to: _stringOrNull(json['to']),
        status: _string(json['status']),
        backup: _stringOrNull(json['backup']),
        path: _stringOrNull(json['path']),
        reason: _stringOrNull(json['reason']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'from': from,
        'to': to,
        'status': status,
        'backup': backup,
        'path': path,
        'reason': reason,
      };
}

class ModuleRegistryUpdateView {
  const ModuleRegistryUpdateView({
    this.requested = null,
    this.all = false,
    this.source = '',
    this.modules = const [],
  });
  final String? requested;
  final bool all;
  final String source;
  final List<ModuleRegistryUpdateRow> modules;

  factory ModuleRegistryUpdateView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryUpdateView(
        requested: _stringOrNull(json['requested']),
        all: _bool(json['all']),
        source: _string(json['source']),
        modules: _list(json['modules'], (item) => ModuleRegistryUpdateRow.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'requested': requested,
        'all': all,
        'source': source,
        'modules': [for (final item in modules) item.toJson()],
      };
}

class ModuleRegistryView {
  const ModuleRegistryView({
    this.source = '',
    this.name = '',
    this.issuedAt = '',
    this.expiresAt = '',
    this.stale = false,
    this.warning = null,
    this.modules = const [],
    this.sources = const [],
  });
  final String source;
  final String name;
  final String issuedAt;
  final String expiresAt;
  final bool stale;
  final String? warning;
  final List<ModuleRegistryEntryView> modules;
  final List<ModuleRegistrySourceView> sources;

  factory ModuleRegistryView.fromJson(Map<String, dynamic> json) =>
      ModuleRegistryView(
        source: _string(json['source']),
        name: _string(json['name']),
        issuedAt: _string(json['issuedAt']),
        expiresAt: _string(json['expiresAt']),
        stale: _bool(json['stale']),
        warning: _stringOrNull(json['warning']),
        modules: _list(json['modules'], (item) => ModuleRegistryEntryView.fromJson(_object(item))),
        sources: _list(json['sources'], (item) => ModuleRegistrySourceView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'name': name,
        'issuedAt': issuedAt,
        'expiresAt': expiresAt,
        'stale': stale,
        'warning': warning,
        'modules': [for (final item in modules) item.toJson()],
        'sources': [for (final item in sources) item.toJson()],
      };
}

class ModuleSchemaView {
  const ModuleSchemaView({
    this.manifestSchemaVersion = 0,
    this.minimumManifestSchemaVersion = 0,
    this.dialect = '',
    this.path = '',
    this.schema = '',
  });
  final int manifestSchemaVersion;
  final int minimumManifestSchemaVersion;
  final String dialect;
  final String path;
  final String schema;

  factory ModuleSchemaView.fromJson(Map<String, dynamic> json) =>
      ModuleSchemaView(
        manifestSchemaVersion: _int(json['manifestSchemaVersion']),
        minimumManifestSchemaVersion: _int(json['minimumManifestSchemaVersion']),
        dialect: _string(json['dialect']),
        path: _string(json['path']),
        schema: _string(json['schema']),
      );

  Map<String, dynamic> toJson() => {
        'manifestSchemaVersion': manifestSchemaVersion,
        'minimumManifestSchemaVersion': minimumManifestSchemaVersion,
        'dialect': dialect,
        'path': path,
        'schema': schema,
      };
}

class ModuleShowView {
  const ModuleShowView({
    required this.module,
    this.games = const [],
  });
  final ModuleListEntry module;
  final List<ModuleGameContribution> games;

  factory ModuleShowView.fromJson(Map<String, dynamic> json) =>
      ModuleShowView(
        module: ModuleListEntry.fromJson(_object(json['module'])),
        games: _list(json['games'], (item) => ModuleGameContribution.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'module': module.toJson(),
        'games': [for (final item in games) item.toJson()],
      };
}

class PackFeedInstall {
  const PackFeedInstall({
    this.source = '',
    this.directory = null,
    this.installed = false,
    this.packs = const [],
    this.bytes = 0,
  });
  final String source;
  final String? directory;
  final bool installed;
  final List<RecipePackFeedEntry> packs;
  final int bytes;

  factory PackFeedInstall.fromJson(Map<String, dynamic> json) =>
      PackFeedInstall(
        source: _string(json['source']),
        directory: _stringOrNull(json['directory']),
        installed: _bool(json['installed']),
        packs: _list(json['packs'], (item) => RecipePackFeedEntry.fromJson(_object(item))),
        bytes: _int(json['bytes']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'directory': directory,
        'installed': installed,
        'packs': [for (final item in packs) item.toJson()],
        'bytes': bytes,
      };
}

class PlayInstanceStats {
  const PlayInstanceStats({
    this.instanceId = '',
    this.instanceName = '',
    this.totalSeconds = 0,
    this.sessionCount = 0,
    this.lastPlayedAt = null,
  });
  final String instanceId;
  final String instanceName;
  final int totalSeconds;
  final int sessionCount;
  final String? lastPlayedAt;

  factory PlayInstanceStats.fromJson(Map<String, dynamic> json) =>
      PlayInstanceStats(
        instanceId: _string(json['instanceId']),
        instanceName: _string(json['instanceName']),
        totalSeconds: _int(json['totalSeconds']),
        sessionCount: _int(json['sessionCount']),
        lastPlayedAt: _stringOrNull(json['lastPlayedAt']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'instanceName': instanceName,
        'totalSeconds': totalSeconds,
        'sessionCount': sessionCount,
        'lastPlayedAt': lastPlayedAt,
      };
}

class PlaySession {
  const PlaySession({
    this.sessionId = '',
    this.gameId = '',
    this.gameName = '',
    this.instanceId = null,
    this.instanceName = null,
    this.accountId = null,
    this.version = null,
    this.loader = null,
    this.source = '',
    this.tracking = '',
    this.state = '',
    this.startedAt = '',
    this.endedAt = null,
    this.durationSeconds = 0,
    this.processId = null,
    this.processStartedAt = null,
    this.lastHeartbeatAt = null,
    this.exitCode = null,
    this.error = null,
    this.nativeRichPresence = false,
    this.running = false,
  });
  final String sessionId;
  final String gameId;
  final String gameName;
  final String? instanceId;
  final String? instanceName;
  final String? accountId;
  final String? version;
  final String? loader;
  final String source;
  final String tracking;
  final String state;
  final String startedAt;
  final String? endedAt;
  final int durationSeconds;
  final int? processId;
  final String? processStartedAt;
  final String? lastHeartbeatAt;
  final int? exitCode;
  final String? error;
  final bool nativeRichPresence;
  final bool running;

  factory PlaySession.fromJson(Map<String, dynamic> json) =>
      PlaySession(
        sessionId: _string(json['sessionId']),
        gameId: _string(json['gameId']),
        gameName: _string(json['gameName']),
        instanceId: _stringOrNull(json['instanceId']),
        instanceName: _stringOrNull(json['instanceName']),
        accountId: _stringOrNull(json['accountId']),
        version: _stringOrNull(json['version']),
        loader: _stringOrNull(json['loader']),
        source: _string(json['source']),
        tracking: _string(json['tracking']),
        state: _string(json['state']),
        startedAt: _string(json['startedAt']),
        endedAt: _stringOrNull(json['endedAt']),
        durationSeconds: _int(json['durationSeconds']),
        processId: _intOrNull(json['processId']),
        processStartedAt: _stringOrNull(json['processStartedAt']),
        lastHeartbeatAt: _stringOrNull(json['lastHeartbeatAt']),
        exitCode: _intOrNull(json['exitCode']),
        error: _stringOrNull(json['error']),
        nativeRichPresence: _bool(json['nativeRichPresence']),
        running: _bool(json['running']),
      );

  Map<String, dynamic> toJson() => {
        'sessionId': sessionId,
        'gameId': gameId,
        'gameName': gameName,
        'instanceId': instanceId,
        'instanceName': instanceName,
        'accountId': accountId,
        'version': version,
        'loader': loader,
        'source': source,
        'tracking': tracking,
        'state': state,
        'startedAt': startedAt,
        'endedAt': endedAt,
        'durationSeconds': durationSeconds,
        'processId': processId,
        'processStartedAt': processStartedAt,
        'lastHeartbeatAt': lastHeartbeatAt,
        'exitCode': exitCode,
        'error': error,
        'nativeRichPresence': nativeRichPresence,
        'running': running,
      };
}

class PlaySessionList {
  const PlaySessionList({
    this.sessions = const [],
  });
  final List<PlaySession> sessions;

  factory PlaySessionList.fromJson(Map<String, dynamic> json) =>
      PlaySessionList(
        sessions: _list(json['sessions'], (item) => PlaySession.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'sessions': [for (final item in sessions) item.toJson()],
      };
}

class PlayStatsClearView {
  const PlayStatsClearView({
    this.sessions = 0,
    this.games = 0,
  });
  final int sessions;
  final int games;

  factory PlayStatsClearView.fromJson(Map<String, dynamic> json) =>
      PlayStatsClearView(
        sessions: _int(json['sessions']),
        games: _int(json['games']),
      );

  Map<String, dynamic> toJson() => {
        'sessions': sessions,
        'games': games,
      };
}

class PlayStatsExportView {
  const PlayStatsExportView({
    this.path = '',
    this.sessions = 0,
    this.games = 0,
  });
  final String path;
  final int sessions;
  final int games;

  factory PlayStatsExportView.fromJson(Map<String, dynamic> json) =>
      PlayStatsExportView(
        path: _string(json['path']),
        sessions: _int(json['sessions']),
        games: _int(json['games']),
      );

  Map<String, dynamic> toJson() => {
        'path': path,
        'sessions': sessions,
        'games': games,
      };
}

class PlayStatsSummary {
  const PlayStatsSummary({
    this.totalSeconds = 0,
    this.todaySeconds = 0,
    this.weekSeconds = 0,
    this.monthSeconds = 0,
    this.gameCount = 0,
    this.sessionCount = 0,
    this.games = const [],
    this.running = const [],
  });
  final int totalSeconds;
  final int todaySeconds;
  final int weekSeconds;
  final int monthSeconds;
  final int gameCount;
  final int sessionCount;
  final List<GameStats> games;
  final List<PlaySession> running;

  factory PlayStatsSummary.fromJson(Map<String, dynamic> json) =>
      PlayStatsSummary(
        totalSeconds: _int(json['totalSeconds']),
        todaySeconds: _int(json['todaySeconds']),
        weekSeconds: _int(json['weekSeconds']),
        monthSeconds: _int(json['monthSeconds']),
        gameCount: _int(json['gameCount']),
        sessionCount: _int(json['sessionCount']),
        games: _list(json['games'], (item) => GameStats.fromJson(_object(item))),
        running: _list(json['running'], (item) => PlaySession.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'totalSeconds': totalSeconds,
        'todaySeconds': todaySeconds,
        'weekSeconds': weekSeconds,
        'monthSeconds': monthSeconds,
        'gameCount': gameCount,
        'sessionCount': sessionCount,
        'games': [for (final item in games) item.toJson()],
        'running': [for (final item in running) item.toJson()],
      };
}

class RecipePackFeedEntry {
  const RecipePackFeedEntry({
    this.id = '',
    this.version = '',
    this.sha256 = '',
    this.file = '',
  });
  final String id;
  final String version;
  final String sha256;
  final String file;

  factory RecipePackFeedEntry.fromJson(Map<String, dynamic> json) =>
      RecipePackFeedEntry(
        id: _string(json['id']),
        version: _string(json['version']),
        sha256: _string(json['sha256']),
        file: _string(json['file']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'version': version,
        'sha256': sha256,
        'file': file,
      };
}

class SaveRestore {
  const SaveRestore({
    this.gameId = '',
    this.instanceId = '',
    this.snapshotId = '',
    this.files = 0,
    this.safetySnapshot = '',
  });
  final String gameId;
  final String instanceId;
  final String snapshotId;
  final int files;
  final String safetySnapshot;

  factory SaveRestore.fromJson(Map<String, dynamic> json) =>
      SaveRestore(
        gameId: _string(json['gameId']),
        instanceId: _string(json['instanceId']),
        snapshotId: _string(json['snapshotId']),
        files: _int(json['files']),
        safetySnapshot: _string(json['safetySnapshot']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'snapshotId': snapshotId,
        'files': files,
        'safetySnapshot': safetySnapshot,
      };
}

class SaveSnapshot {
  const SaveSnapshot({
    this.id = '',
    this.gameId = '',
    this.instanceId = '',
    this.snapshotId = '',
    this.label = null,
    this.createdUtc = '',
    this.gameVersion = null,
    this.entries = const [],
    this.automatic = false,
  });
  final String id;
  final String gameId;
  final String instanceId;
  final String snapshotId;
  final String? label;
  final String createdUtc;
  final String? gameVersion;
  final List<SaveSnapshotEntry> entries;
  final bool automatic;

  factory SaveSnapshot.fromJson(Map<String, dynamic> json) =>
      SaveSnapshot(
        id: _string(json['id']),
        gameId: _string(json['gameId']),
        instanceId: _string(json['instanceId']),
        snapshotId: _string(json['snapshotId']),
        label: _stringOrNull(json['label']),
        createdUtc: _string(json['createdUtc']),
        gameVersion: _stringOrNull(json['gameVersion']),
        entries: _list(json['entries'], (item) => SaveSnapshotEntry.fromJson(_object(item))),
        automatic: _bool(json['automatic']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'gameId': gameId,
        'instanceId': instanceId,
        'snapshotId': snapshotId,
        'label': label,
        'createdUtc': createdUtc,
        'gameVersion': gameVersion,
        'entries': [for (final item in entries) item.toJson()],
        'automatic': automatic,
      };
}

class SaveSnapshotEntry {
  const SaveSnapshotEntry({
    this.target = '',
    this.blob = '',
    this.size = 0,
  });
  final String target;
  final String blob;
  final int size;

  factory SaveSnapshotEntry.fromJson(Map<String, dynamic> json) =>
      SaveSnapshotEntry(
        target: _string(json['target']),
        blob: _string(json['blob']),
        size: _int(json['size']),
      );

  Map<String, dynamic> toJson() => {
        'target': target,
        'blob': blob,
        'size': size,
      };
}

String _string(Object? value) => value is String ? value : value?.toString() ?? '';
String? _stringOrNull(Object? value) => value is String ? value : value?.toString();
int _int(Object? value) => value is int ? value : value is num ? value.toInt() : int.tryParse(value?.toString() ?? '') ?? 0;
int? _intOrNull(Object? value) => value is int ? value : value is num ? value.toInt() : int.tryParse(value?.toString() ?? '');
double _double(Object? value) => value is double ? value : value is num ? value.toDouble() : double.tryParse(value?.toString() ?? '') ?? 0;
double? _doubleOrNull(Object? value) => value is double ? value : value is num ? value.toDouble() : double.tryParse(value?.toString() ?? '');
bool _bool(Object? value) => value is bool ? value : value?.toString().toLowerCase() == 'true';
bool? _boolOrNull(Object? value) => value is bool ? value : value == null ? null : value.toString().toLowerCase() == 'true';
Map<String, dynamic> _object(Object? value) => value is Map<String, dynamic> ? value : value is Map ? Map<String, dynamic>.from(value) : <String, dynamic>{};
List<T> _list<T>(Object? value, T Function(Object?) convert) => value is List ? [for (final item in value) convert(item)] : <T>[];
Map<String, T> _map<T>(Object? value, T Function(Object?) convert) => value is Map ? {for (final entry in value.entries) entry.key.toString(): convert(entry.value)} : <String, T>{};
