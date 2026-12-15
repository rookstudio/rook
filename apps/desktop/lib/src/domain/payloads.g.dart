// GENERATED CODE - DO NOT EDIT BY HAND.
// Regenerate with scripts/check-gui-payloads.sh --write.
// ignore_for_file: constant_identifier_names, unused_element, avoid_init_to_null

/// Decodes one declared payload by its contract name.
Object? decodeTypedPayload(String type, Map<String, dynamic> json) {
  switch (type) {
    case 'CompletionCacheStatus':
      return CompletionCacheStatus.fromJson(json);
    case 'ComponentListResult':
      return ComponentListResult.fromJson(json);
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
    case 'ContentPackCheck':
      return ContentPackCheck.fromJson(json);
    case 'ContentPackResult':
      return ContentPackResult.fromJson(json);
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
    case 'DrgAuditView':
      return DrgAuditView.fromJson(json);
    case 'DrgBackupsView':
      return DrgBackupsView.fromJson(json);
    case 'DrgDoctorView':
      return DrgDoctorView.fromJson(json);
    case 'DrgGcView':
      return DrgGcView.fromJson(json);
    case 'DrgIntegrationView':
      return DrgIntegrationView.fromJson(json);
    case 'DrgModsView':
      return DrgModsView.fromJson(json);
    case 'DrgPlayView':
      return DrgPlayView.fromJson(json);
    case 'DrgProfileView':
      return DrgProfileView.fromJson(json);
    case 'DrgProfilesView':
      return DrgProfilesView.fromJson(json);
    case 'DrgRollbackView':
      return DrgRollbackView.fromJson(json);
    case 'DrgStatusView':
      return DrgStatusView.fromJson(json);
    case 'DrgVerifyView':
      return DrgVerifyView.fromJson(json);
    case 'GameStats':
      return GameStats.fromJson(json);
    case 'GameUpdateCheck':
      return GameUpdateCheck.fromJson(json);
    case 'GameUpdateResult':
      return GameUpdateResult.fromJson(json);
    case 'GameVerifyResult':
      return GameVerifyResult.fromJson(json);
    case 'HoYoOpenView':
      return HoYoOpenView.fromJson(json);
    case 'HoYoPlayView':
      return HoYoPlayView.fromJson(json);
    case 'HoYoSetupView':
      return HoYoSetupView.fromJson(json);
    case 'HoYoStatusView':
      return HoYoStatusView.fromJson(json);
    case 'HytaleDiscoveryView':
      return HytaleDiscoveryView.fromJson(json);
    case 'HytaleDoctorView':
      return HytaleDoctorView.fromJson(json);
    case 'HytaleImportView':
      return HytaleImportView.fromJson(json);
    case 'HytaleInstallResultView':
      return HytaleInstallResultView.fromJson(json);
    case 'HytaleInstanceEditView':
      return HytaleInstanceEditView.fromJson(json);
    case 'HytaleInstanceList':
      return HytaleInstanceList.fromJson(json);
    case 'HytaleInstanceRemoveView':
      return HytaleInstanceRemoveView.fromJson(json);
    case 'HytaleInstanceView':
      return HytaleInstanceView.fromJson(json);
    case 'HytaleJavaView':
      return HytaleJavaView.fromJson(json);
    case 'HytaleLogList':
      return HytaleLogList.fromJson(json);
    case 'HytaleLogTail':
      return HytaleLogTail.fromJson(json);
    case 'HytaleMirrorList':
      return HytaleMirrorList.fromJson(json);
    case 'HytaleMirrorRemoveView':
      return HytaleMirrorRemoveView.fromJson(json);
    case 'HytaleMirrorSpeedList':
      return HytaleMirrorSpeedList.fromJson(json);
    case 'HytaleMirrorView':
      return HytaleMirrorView.fromJson(json);
    case 'HytaleModList':
      return HytaleModList.fromJson(json);
    case 'HytaleModUpdatePlan':
      return HytaleModUpdatePlan.fromJson(json);
    case 'HytalePackageExportView':
      return HytalePackageExportView.fromJson(json);
    case 'HytalePackageImportView':
      return HytalePackageImportView.fromJson(json);
    case 'HytalePlayView':
      return HytalePlayView.fromJson(json);
    case 'HytaleProfileDeleteView':
      return HytaleProfileDeleteView.fromJson(json);
    case 'HytaleProfileList':
      return HytaleProfileList.fromJson(json);
    case 'HytaleProfileView':
      return HytaleProfileView.fromJson(json);
    case 'HytaleRuntimeView':
      return HytaleRuntimeView.fromJson(json);
    case 'HytaleSetupView':
      return HytaleSetupView.fromJson(json);
    case 'HytaleStatusView':
      return HytaleStatusView.fromJson(json);
    case 'HytaleWorldDeleteView':
      return HytaleWorldDeleteView.fromJson(json);
    case 'HytaleWorldList':
      return HytaleWorldList.fromJson(json);
    case 'HytaleWorldView':
      return HytaleWorldView.fromJson(json);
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
    case 'LauncherContentPackGenerationList':
      return LauncherContentPackGenerationList.fromJson(json);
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
    case 'LauncherInstallPlanView':
      return LauncherInstallPlanView.fromJson(json);
    case 'LauncherInstallResult':
      return LauncherInstallResult.fromJson(json);
    case 'LauncherInstanceList':
      return LauncherInstanceList.fromJson(json);
    case 'LauncherInstanceView':
      return LauncherInstanceView.fromJson(json);
    case 'LauncherJavaRuntimeList':
      return LauncherJavaRuntimeList.fromJson(json);
    case 'LauncherLaunchResult':
      return LauncherLaunchResult.fromJson(json);
    case 'LauncherModList':
      return LauncherModList.fromJson(json);
    case 'LauncherModSearchResult':
      return LauncherModSearchResult.fromJson(json);
    case 'LauncherOperationListView':
      return LauncherOperationListView.fromJson(json);
    case 'LauncherOverview':
      return LauncherOverview.fromJson(json);
    case 'LauncherPackExportView':
      return LauncherPackExportView.fromJson(json);
    case 'LauncherPackImportView':
      return LauncherPackImportView.fromJson(json);
    case 'LauncherPackView':
      return LauncherPackView.fromJson(json);
    case 'LauncherPlayView':
      return LauncherPlayView.fromJson(json);
    case 'LauncherSaveSetList':
      return LauncherSaveSetList.fromJson(json);
    case 'LauncherServerBrowserList':
      return LauncherServerBrowserList.fromJson(json);
    case 'LauncherServerJoin':
      return LauncherServerJoin.fromJson(json);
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
    case 'LauncherSnapshotDeleteView':
      return LauncherSnapshotDeleteView.fromJson(json);
    case 'LauncherSnapshotList':
      return LauncherSnapshotList.fromJson(json);
    case 'LauncherSnapshotRestoreView':
      return LauncherSnapshotRestoreView.fromJson(json);
    case 'LauncherStoreCollectionView':
      return LauncherStoreCollectionView.fromJson(json);
    case 'LauncherUpdateApplyView':
      return LauncherUpdateApplyView.fromJson(json);
    case 'LauncherUpdateRollbackView':
      return LauncherUpdateRollbackView.fromJson(json);
    case 'LauncherUpdateView':
      return LauncherUpdateView.fromJson(json);
    case 'LauncherVersionList':
      return LauncherVersionList.fromJson(json);
    case 'LibraryArtworkResult':
      return LibraryArtworkResult.fromJson(json);
    case 'LibraryEntryDetail':
      return LibraryEntryDetail.fromJson(json);
    case 'LibraryEntryList':
      return LibraryEntryList.fromJson(json);
    case 'LibraryExport':
      return LibraryExport.fromJson(json);
    case 'LibraryImportResult':
      return LibraryImportResult.fromJson(json);
    case 'LibraryInstallPlan':
      return LibraryInstallPlan.fromJson(json);
    case 'LibraryInstallResult':
      return LibraryInstallResult.fromJson(json);
    case 'LibraryInstallStatus':
      return LibraryInstallStatus.fromJson(json);
    case 'LibraryInstallUninstallResult':
      return LibraryInstallUninstallResult.fromJson(json);
    case 'LibraryInstallVerification':
      return LibraryInstallVerification.fromJson(json);
    case 'LibraryLaunchResult':
      return LibraryLaunchResult.fromJson(json);
    case 'LibraryMetadataResult':
      return LibraryMetadataResult.fromJson(json);
    case 'LibraryRunnerList':
      return LibraryRunnerList.fromJson(json);
    case 'LibraryScanResult':
      return LibraryScanResult.fromJson(json);
    case 'LibrarySessionActionResult':
      return LibrarySessionActionResult.fromJson(json);
    case 'LibrarySessionList':
      return LibrarySessionList.fromJson(json);
    case 'LocalGameActionResult':
      return LocalGameActionResult.fromJson(json);
    case 'LocalGameStatus':
      return LocalGameStatus.fromJson(json);
    case 'ManagedComponentActionResult':
      return ManagedComponentActionResult.fromJson(json);
    case 'ManagedRunnerActionResult':
      return ManagedRunnerActionResult.fromJson(json);
    case 'MinecraftComponentChangeView':
      return MinecraftComponentChangeView.fromJson(json);
    case 'MinecraftComponentListView':
      return MinecraftComponentListView.fromJson(json);
    case 'MinecraftContentPackListView':
      return MinecraftContentPackListView.fromJson(json);
    case 'MinecraftContentPackView':
      return MinecraftContentPackView.fromJson(json);
    case 'MinecraftCrashListView':
      return MinecraftCrashListView.fromJson(json);
    case 'MinecraftCrashView':
      return MinecraftCrashView.fromJson(json);
    case 'MinecraftDefaultsView':
      return MinecraftDefaultsView.fromJson(json);
    case 'MinecraftInstanceArchiveExportView':
      return MinecraftInstanceArchiveExportView.fromJson(json);
    case 'MinecraftInstanceArchiveImportView':
      return MinecraftInstanceArchiveImportView.fromJson(json);
    case 'MinecraftLogListView':
      return MinecraftLogListView.fromJson(json);
    case 'MinecraftLogTailView':
      return MinecraftLogTailView.fromJson(json);
    case 'MinecraftPackSearchView':
      return MinecraftPackSearchView.fromJson(json);
    case 'MinecraftServerChangeView':
      return MinecraftServerChangeView.fromJson(json);
    case 'MinecraftServerListView':
      return MinecraftServerListView.fromJson(json);
    case 'MinecraftWorldArchiveView':
      return MinecraftWorldArchiveView.fromJson(json);
    case 'MinecraftWorldImportView':
      return MinecraftWorldImportView.fromJson(json);
    case 'MinecraftWorldList':
      return MinecraftWorldList.fromJson(json);
    case 'MinecraftWorldView':
      return MinecraftWorldView.fromJson(json);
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
    case 'NetplayHostView':
      return NetplayHostView.fromJson(json);
    case 'NetplayJoinView':
      return NetplayJoinView.fromJson(json);
    case 'NetplayLeaveView':
      return NetplayLeaveView.fromJson(json);
    case 'NetplayPeerActionView':
      return NetplayPeerActionView.fromJson(json);
    case 'NetplaySessionsView':
      return NetplaySessionsView.fromJson(json);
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
    case 'PrefixComponentStatus':
      return PrefixComponentStatus.fromJson(json);
    case 'PrefixToolResult':
      return PrefixToolResult.fromJson(json);
    case 'ProtonActionResult':
      return ProtonActionResult.fromJson(json);
    case 'ProtonCacheCleanResult':
      return ProtonCacheCleanResult.fromJson(json);
    case 'ProtonCatalogRefreshResult':
      return ProtonCatalogRefreshResult.fromJson(json);
    case 'ProtonCatalogResetResult':
      return ProtonCatalogResetResult.fromJson(json);
    case 'ProtonCatalogView':
      return ProtonCatalogView.fromJson(json);
    case 'ProtonGamesView':
      return ProtonGamesView.fromJson(json);
    case 'ProtonLaunchOptionsBatchView':
      return ProtonLaunchOptionsBatchView.fromJson(json);
    case 'ProtonMappingBatchView':
      return ProtonMappingBatchView.fromJson(json);
    case 'ProtonMappingResult':
      return ProtonMappingResult.fromJson(json);
    case 'ProtonToolsView':
      return ProtonToolsView.fromJson(json);
    case 'ProtonUpdateView':
      return ProtonUpdateView.fromJson(json);
    case 'RimWorldDependencyView':
      return RimWorldDependencyView.fromJson(json);
    case 'RimWorldImportView':
      return RimWorldImportView.fromJson(json);
    case 'RimWorldModsView':
      return RimWorldModsView.fromJson(json);
    case 'RimWorldPlayView':
      return RimWorldPlayView.fromJson(json);
    case 'RimWorldProfileView':
      return RimWorldProfileView.fromJson(json);
    case 'RimWorldProfilesView':
      return RimWorldProfilesView.fromJson(json);
    case 'RimWorldRulesImportView':
      return RimWorldRulesImportView.fromJson(json);
    case 'RimWorldRulesView':
      return RimWorldRulesView.fromJson(json);
    case 'RimWorldSetupView':
      return RimWorldSetupView.fromJson(json);
    case 'RimWorldSortView':
      return RimWorldSortView.fromJson(json);
    case 'RimWorldStatus':
      return RimWorldStatus.fromJson(json);
    case 'RimWorldValidationView':
      return RimWorldValidationView.fromJson(json);
    case 'RimWorldWorkshopIntegrityView':
      return RimWorldWorkshopIntegrityView.fromJson(json);
    case 'RunnerCatalog':
      return RunnerCatalog.fromJson(json);
    case 'RunnerUpdateResult':
      return RunnerUpdateResult.fromJson(json);
    case 'SS14AccountList':
      return SS14AccountList.fromJson(json);
    case 'SS14AccountRemoval':
      return SS14AccountRemoval.fromJson(json);
    case 'SS14AccountRow':
      return SS14AccountRow.fromJson(json);
    case 'SS14BundleView':
      return SS14BundleView.fromJson(json);
    case 'SS14ClientView':
      return SS14ClientView.fromJson(json);
    case 'SS14ContentCleanView':
      return SS14ContentCleanView.fromJson(json);
    case 'SS14ContentList':
      return SS14ContentList.fromJson(json);
    case 'SS14ContentVerifyView':
      return SS14ContentVerifyView.fromJson(json);
    case 'SS14DoctorView':
      return SS14DoctorView.fromJson(json);
    case 'SS14EngineList':
      return SS14EngineList.fromJson(json);
    case 'SS14EngineRemoval':
      return SS14EngineRemoval.fromJson(json);
    case 'SS14EngineRow':
      return SS14EngineRow.fromJson(json);
    case 'SS14FavoriteList':
      return SS14FavoriteList.fromJson(json);
    case 'SS14FavoriteRemoval':
      return SS14FavoriteRemoval.fromJson(json);
    case 'SS14FavoriteRow':
      return SS14FavoriteRow.fromJson(json);
    case 'SS14HistoryCleared':
      return SS14HistoryCleared.fromJson(json);
    case 'SS14HistoryList':
      return SS14HistoryList.fromJson(json);
    case 'SS14HubList':
      return SS14HubList.fromJson(json);
    case 'SS14HubRemoval':
      return SS14HubRemoval.fromJson(json);
    case 'SS14HubRow':
      return SS14HubRow.fromJson(json);
    case 'SS14LogView':
      return SS14LogView.fromJson(json);
    case 'SS14PlayView':
      return SS14PlayView.fromJson(json);
    case 'SS14RedialView':
      return SS14RedialView.fromJson(json);
    case 'SS14RepairView':
      return SS14RepairView.fromJson(json);
    case 'SS14ServerDetail':
      return SS14ServerDetail.fromJson(json);
    case 'SS14ServerList':
      return SS14ServerList.fromJson(json);
    case 'SS14SessionList':
      return SS14SessionList.fromJson(json);
    case 'SS14SettingsView':
      return SS14SettingsView.fromJson(json);
    case 'SS14StatusView':
      return SS14StatusView.fromJson(json);
    case 'SS14StopView':
      return SS14StopView.fromJson(json);
    case 'SS14StorageView':
      return SS14StorageView.fromJson(json);
    case 'SaveRestore':
      return SaveRestore.fromJson(json);
    case 'SaveSnapshot':
      return SaveSnapshot.fromJson(json);
    case 'StatusView':
      return StatusView.fromJson(json);
    case 'SteamAppStatus':
      return SteamAppStatus.fromJson(json);
    case 'SteamAppView':
      return SteamAppView.fromJson(json);
    case 'SteamDoctorView':
      return SteamDoctorView.fromJson(json);
    case 'SteamWorkshopDownloadView':
      return SteamWorkshopDownloadView.fromJson(json);
    case 'SteamWorkshopView':
      return SteamWorkshopView.fromJson(json);
    case 'SunriseAccountView':
      return SunriseAccountView.fromJson(json);
    case 'SunriseImportView':
      return SunriseImportView.fromJson(json);
    case 'SunriseInstanceList':
      return SunriseInstanceList.fromJson(json);
    case 'SunriseInstanceView':
      return SunriseInstanceView.fromJson(json);
    case 'SunriseModList':
      return SunriseModList.fromJson(json);
    case 'SunrisePackList':
      return SunrisePackList.fromJson(json);
    case 'SunriseResultView':
      return SunriseResultView.fromJson(json);
    case 'SunriseStatusView':
      return SunriseStatusView.fromJson(json);
    case 'SunriseVersionList':
      return SunriseVersionList.fromJson(json);
    case 'TerrariaLocalListView':
      return TerrariaLocalListView.fromJson(json);
    case 'TerrariaModSearchView':
      return TerrariaModSearchView.fromJson(json);
    case 'TerrariaModsView':
      return TerrariaModsView.fromJson(json);
    case 'TerrariaStatus':
      return TerrariaStatus.fromJson(json);
    default:
      return null;
  }
}

/// The schema version each payload root declares.
const Map<String, int> payloadSchemaVersions = {
  'CompletionCacheStatus': 2,
  'ComponentListResult': 2,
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
  'ContentPackCheck': 2,
  'ContentPackResult': 2,
  'ContentProfile': 2,
  'ContentResolution': 2,
  'ContentStoreRebalance': 2,
  'ContentStoreRelocation': 2,
  'ContentStoreUsage': 2,
  'ContentStoreVerification': 2,
  'DiagnosticReport': 2,
  'DrgAuditView': 2,
  'DrgBackupsView': 2,
  'DrgDoctorView': 2,
  'DrgGcView': 2,
  'DrgIntegrationView': 2,
  'DrgModsView': 2,
  'DrgPlayView': 2,
  'DrgProfileView': 2,
  'DrgProfilesView': 2,
  'DrgRollbackView': 2,
  'DrgStatusView': 2,
  'DrgVerifyView': 2,
  'GameStats': 2,
  'GameUpdateCheck': 2,
  'GameUpdateResult': 2,
  'GameVerifyResult': 2,
  'HoYoOpenView': 2,
  'HoYoPlayView': 2,
  'HoYoSetupView': 2,
  'HoYoStatusView': 2,
  'HytaleDiscoveryView': 2,
  'HytaleDoctorView': 2,
  'HytaleImportView': 2,
  'HytaleInstallResultView': 2,
  'HytaleInstanceEditView': 2,
  'HytaleInstanceList': 2,
  'HytaleInstanceRemoveView': 2,
  'HytaleInstanceView': 2,
  'HytaleJavaView': 2,
  'HytaleLogList': 2,
  'HytaleLogTail': 2,
  'HytaleMirrorList': 2,
  'HytaleMirrorRemoveView': 2,
  'HytaleMirrorSpeedList': 2,
  'HytaleMirrorView': 2,
  'HytaleModList': 2,
  'HytaleModUpdatePlan': 2,
  'HytalePackageExportView': 2,
  'HytalePackageImportView': 2,
  'HytalePlayView': 2,
  'HytaleProfileDeleteView': 2,
  'HytaleProfileList': 2,
  'HytaleProfileView': 2,
  'HytaleRuntimeView': 2,
  'HytaleSetupView': 2,
  'HytaleStatusView': 2,
  'HytaleWorldDeleteView': 2,
  'HytaleWorldList': 2,
  'HytaleWorldView': 2,
  'LauncherAccountBindingsView': 2,
  'LauncherAccountList': 2,
  'LauncherCaptureList': 2,
  'LauncherCaptureShareView': 2,
  'LauncherCaptureView': 2,
  'LauncherCommandCatalog': 2,
  'LauncherContentDeploymentVerification': 2,
  'LauncherContentPackGenerationList': 2,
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
  'LauncherInstallPlanView': 2,
  'LauncherInstallResult': 2,
  'LauncherInstanceList': 2,
  'LauncherInstanceView': 2,
  'LauncherJavaRuntimeList': 2,
  'LauncherLaunchResult': 2,
  'LauncherModList': 2,
  'LauncherModSearchResult': 2,
  'LauncherOperationListView': 2,
  'LauncherOverview': 2,
  'LauncherPackExportView': 2,
  'LauncherPackImportView': 2,
  'LauncherPackView': 2,
  'LauncherPlayView': 2,
  'LauncherSaveSetList': 2,
  'LauncherServerBrowserList': 2,
  'LauncherServerJoin': 2,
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
  'LauncherSnapshotDeleteView': 2,
  'LauncherSnapshotList': 2,
  'LauncherSnapshotRestoreView': 2,
  'LauncherStoreCollectionView': 2,
  'LauncherUpdateApplyView': 2,
  'LauncherUpdateRollbackView': 2,
  'LauncherUpdateView': 2,
  'LauncherVersionList': 2,
  'LibraryArtworkResult': 2,
  'LibraryEntryDetail': 2,
  'LibraryEntryList': 2,
  'LibraryExport': 2,
  'LibraryImportResult': 2,
  'LibraryInstallPlan': 2,
  'LibraryInstallResult': 2,
  'LibraryInstallStatus': 2,
  'LibraryInstallUninstallResult': 2,
  'LibraryInstallVerification': 2,
  'LibraryLaunchResult': 2,
  'LibraryMetadataResult': 2,
  'LibraryRunnerList': 2,
  'LibraryScanResult': 2,
  'LibrarySessionActionResult': 2,
  'LibrarySessionList': 2,
  'LocalGameActionResult': 2,
  'LocalGameStatus': 2,
  'ManagedComponentActionResult': 2,
  'ManagedRunnerActionResult': 2,
  'MinecraftComponentChangeView': 2,
  'MinecraftComponentListView': 2,
  'MinecraftContentPackListView': 2,
  'MinecraftContentPackView': 2,
  'MinecraftCrashListView': 2,
  'MinecraftCrashView': 2,
  'MinecraftDefaultsView': 2,
  'MinecraftInstanceArchiveExportView': 2,
  'MinecraftInstanceArchiveImportView': 2,
  'MinecraftLogListView': 2,
  'MinecraftLogTailView': 2,
  'MinecraftPackSearchView': 2,
  'MinecraftServerChangeView': 2,
  'MinecraftServerListView': 2,
  'MinecraftWorldArchiveView': 2,
  'MinecraftWorldImportView': 2,
  'MinecraftWorldList': 2,
  'MinecraftWorldView': 2,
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
  'NetplayHostView': 2,
  'NetplayJoinView': 2,
  'NetplayLeaveView': 2,
  'NetplayPeerActionView': 2,
  'NetplaySessionsView': 2,
  'PackFeedInstall': 2,
  'PlaySessionList': 2,
  'PlayStatsClearView': 2,
  'PlayStatsExportView': 2,
  'PlayStatsSummary': 2,
  'PrefixComponentStatus': 2,
  'PrefixToolResult': 2,
  'ProtonActionResult': 2,
  'ProtonCacheCleanResult': 2,
  'ProtonCatalogRefreshResult': 2,
  'ProtonCatalogResetResult': 2,
  'ProtonCatalogView': 2,
  'ProtonGamesView': 2,
  'ProtonLaunchOptionsBatchView': 2,
  'ProtonMappingBatchView': 2,
  'ProtonMappingResult': 2,
  'ProtonToolsView': 2,
  'ProtonUpdateView': 2,
  'RimWorldDependencyView': 2,
  'RimWorldImportView': 2,
  'RimWorldModsView': 2,
  'RimWorldPlayView': 2,
  'RimWorldProfileView': 2,
  'RimWorldProfilesView': 2,
  'RimWorldRulesImportView': 2,
  'RimWorldRulesView': 2,
  'RimWorldSetupView': 2,
  'RimWorldSortView': 2,
  'RimWorldStatus': 2,
  'RimWorldValidationView': 2,
  'RimWorldWorkshopIntegrityView': 2,
  'RunnerCatalog': 2,
  'RunnerUpdateResult': 2,
  'SS14AccountList': 2,
  'SS14AccountRemoval': 2,
  'SS14AccountRow': 2,
  'SS14BundleView': 2,
  'SS14ClientView': 2,
  'SS14ContentCleanView': 2,
  'SS14ContentList': 2,
  'SS14ContentVerifyView': 2,
  'SS14DoctorView': 2,
  'SS14EngineList': 2,
  'SS14EngineRemoval': 2,
  'SS14EngineRow': 2,
  'SS14FavoriteList': 2,
  'SS14FavoriteRemoval': 2,
  'SS14FavoriteRow': 2,
  'SS14HistoryCleared': 2,
  'SS14HistoryList': 2,
  'SS14HubList': 2,
  'SS14HubRemoval': 2,
  'SS14HubRow': 2,
  'SS14LogView': 2,
  'SS14PlayView': 2,
  'SS14RedialView': 2,
  'SS14RepairView': 2,
  'SS14ServerDetail': 2,
  'SS14ServerList': 2,
  'SS14SessionList': 2,
  'SS14SettingsView': 2,
  'SS14StatusView': 2,
  'SS14StopView': 2,
  'SS14StorageView': 2,
  'SaveRestore': 2,
  'SaveSnapshot': 2,
  'StatusView': 2,
  'SteamAppStatus': 2,
  'SteamAppView': 2,
  'SteamDoctorView': 2,
  'SteamWorkshopDownloadView': 2,
  'SteamWorkshopView': 2,
  'SunriseAccountView': 2,
  'SunriseImportView': 2,
  'SunriseInstanceList': 2,
  'SunriseInstanceView': 2,
  'SunriseModList': 2,
  'SunrisePackList': 2,
  'SunriseResultView': 2,
  'SunriseStatusView': 2,
  'SunriseVersionList': 2,
  'TerrariaLocalListView': 2,
  'TerrariaModSearchView': 2,
  'TerrariaModsView': 2,
  'TerrariaStatus': 2,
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

class ComponentListResult {
  const ComponentListResult({
    this.components = const [],
    this.installedCount = 0,
  });
  final List<ComponentView> components;
  final int installedCount;

  factory ComponentListResult.fromJson(Map<String, dynamic> json) =>
      ComponentListResult(
        components: _list(json['components'], (item) => ComponentView.fromJson(_object(item))),
        installedCount: _int(json['installedCount']),
      );

  Map<String, dynamic> toJson() => {
        'components': [for (final item in components) item.toJson()],
        'installedCount': installedCount,
      };
}

class ComponentView {
  const ComponentView({
    this.id = '',
    this.kind = '',
    this.version = '',
    this.installed = false,
    this.files = 0,
    this.bytes = 0,
    this.root = null,
    this.sourceUrl = '',
    this.channel = '',
  });
  final String id;
  final String kind;
  final String version;
  final bool installed;
  final int files;
  final int bytes;
  final String? root;
  final String sourceUrl;
  final String channel;

  factory ComponentView.fromJson(Map<String, dynamic> json) =>
      ComponentView(
        id: _string(json['id']),
        kind: _string(json['kind']),
        version: _string(json['version']),
        installed: _bool(json['installed']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
        root: _stringOrNull(json['root']),
        sourceUrl: _string(json['sourceUrl']),
        channel: _string(json['channel']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'kind': kind,
        'version': version,
        'installed': installed,
        'files': files,
        'bytes': bytes,
        'root': root,
        'sourceUrl': sourceUrl,
        'channel': channel,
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

class ContentPackCheck {
  const ContentPackCheck({
    this.gameId = '',
    this.instanceId = null,
    this.packId = '',
    this.currentVersion = null,
    this.availableVersion = null,
    this.available = false,
    this.pinned = false,
    this.summary = '',
    this.changes = const [],
  });
  final String gameId;
  final String? instanceId;
  final String packId;
  final String? currentVersion;
  final String? availableVersion;
  final bool available;
  final bool pinned;
  final String summary;
  final List<String> changes;

  factory ContentPackCheck.fromJson(Map<String, dynamic> json) =>
      ContentPackCheck(
        gameId: _string(json['gameId']),
        instanceId: _stringOrNull(json['instanceId']),
        packId: _string(json['packId']),
        currentVersion: _stringOrNull(json['currentVersion']),
        availableVersion: _stringOrNull(json['availableVersion']),
        available: _bool(json['available']),
        pinned: _bool(json['pinned']),
        summary: _string(json['summary']),
        changes: _list(json['changes'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'instanceId': instanceId,
        'packId': packId,
        'currentVersion': currentVersion,
        'availableVersion': availableVersion,
        'available': available,
        'pinned': pinned,
        'summary': summary,
        'changes': changes,
      };
}

class ContentPackGeneration {
  const ContentPackGeneration({
    this.packId = '',
    this.generation = '',
    this.version = '',
    this.digest = null,
    this.source = null,
    this.active = false,
    this.previous = false,
    this.pinned = false,
  });
  final String packId;
  final String generation;
  final String version;
  final String? digest;
  final String? source;
  final bool active;
  final bool previous;
  final bool pinned;

  factory ContentPackGeneration.fromJson(Map<String, dynamic> json) =>
      ContentPackGeneration(
        packId: _string(json['packId']),
        generation: _string(json['generation']),
        version: _string(json['version']),
        digest: _stringOrNull(json['digest']),
        source: _stringOrNull(json['source']),
        active: _bool(json['active']),
        previous: _bool(json['previous']),
        pinned: _bool(json['pinned']),
      );

  Map<String, dynamic> toJson() => {
        'packId': packId,
        'generation': generation,
        'version': version,
        'digest': digest,
        'source': source,
        'active': active,
        'previous': previous,
        'pinned': pinned,
      };
}

class ContentPackResult {
  const ContentPackResult({
    this.succeeded = false,
    this.gameId = '',
    this.instanceId = null,
    this.packId = '',
    this.fromVersion = null,
    this.toVersion = null,
    this.summary = '',
    this.changes = const [],
  });
  final bool succeeded;
  final String gameId;
  final String? instanceId;
  final String packId;
  final String? fromVersion;
  final String? toVersion;
  final String summary;
  final List<String> changes;

  factory ContentPackResult.fromJson(Map<String, dynamic> json) =>
      ContentPackResult(
        succeeded: _bool(json['succeeded']),
        gameId: _string(json['gameId']),
        instanceId: _stringOrNull(json['instanceId']),
        packId: _string(json['packId']),
        fromVersion: _stringOrNull(json['fromVersion']),
        toVersion: _stringOrNull(json['toVersion']),
        summary: _string(json['summary']),
        changes: _list(json['changes'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'succeeded': succeeded,
        'gameId': gameId,
        'instanceId': instanceId,
        'packId': packId,
        'fromVersion': fromVersion,
        'toVersion': toVersion,
        'summary': summary,
        'changes': changes,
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
    this.isActive = false,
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
  final bool isActive;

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
        isActive: _bool(json['isActive']),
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
        'isActive': isActive,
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

class DiscoveredRunner {
  const DiscoveredRunner({
    this.id = '',
    this.name = '',
    this.kind = '',
    this.path = '',
    this.source = '',
    this.version = null,
  });
  final String id;
  final String name;
  final String kind;
  final String path;
  final String source;
  final String? version;

  factory DiscoveredRunner.fromJson(Map<String, dynamic> json) =>
      DiscoveredRunner(
        id: _string(json['id']),
        name: _string(json['name']),
        kind: _string(json['kind']),
        path: _string(json['path']),
        source: _string(json['source']),
        version: _stringOrNull(json['version']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'kind': kind,
        'path': path,
        'source': source,
        'version': version,
      };
}

class DrgAppState {
  const DrgAppState({
    this.installed = false,
    this.installDirectory = null,
    this.executable = null,
    this.mainPak = null,
    this.mainPakPresent = false,
    this.runtime = '',
    this.installState = '',
    this.buildId = null,
    this.updatedAt = null,
    this.stateFlags = 0,
    this.dlcAppIds = const [],
    this.sharedDepots = const [],
  });
  final bool installed;
  final String? installDirectory;
  final String? executable;
  final String? mainPak;
  final bool mainPakPresent;
  final String runtime;
  final String installState;
  final String? buildId;
  final String? updatedAt;
  final int stateFlags;
  final List<int> dlcAppIds;
  final List<SteamSharedDepot> sharedDepots;

  factory DrgAppState.fromJson(Map<String, dynamic> json) =>
      DrgAppState(
        installed: _bool(json['installed']),
        installDirectory: _stringOrNull(json['installDirectory']),
        executable: _stringOrNull(json['executable']),
        mainPak: _stringOrNull(json['mainPak']),
        mainPakPresent: _bool(json['mainPakPresent']),
        runtime: _string(json['runtime']),
        installState: _string(json['installState']),
        buildId: _stringOrNull(json['buildId']),
        updatedAt: _stringOrNull(json['updatedAt']),
        stateFlags: _int(json['stateFlags']),
        dlcAppIds: _list(json['dlcAppIds'], (item) => _int(item)),
        sharedDepots: _list(json['sharedDepots'], (item) => SteamSharedDepot.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'installed': installed,
        'installDirectory': installDirectory,
        'executable': executable,
        'mainPak': mainPak,
        'mainPakPresent': mainPakPresent,
        'runtime': runtime,
        'installState': installState,
        'buildId': buildId,
        'updatedAt': updatedAt,
        'stateFlags': stateFlags,
        'dlcAppIds': dlcAppIds,
        'sharedDepots': [for (final item in sharedDepots) item.toJson()],
      };
}

class DrgApplyResult {
  const DrgApplyResult({
    this.installed = false,
    this.profile = '',
    this.mods = 0,
    this.pakPath = '',
    this.size = 0,
    this.sha256 = '',
    this.duration = null,
    this.warnings = const [],
  });
  final bool installed;
  final String profile;
  final int mods;
  final String pakPath;
  final int size;
  final String sha256;
  final Object? duration;
  final List<String> warnings;

  factory DrgApplyResult.fromJson(Map<String, dynamic> json) =>
      DrgApplyResult(
        installed: _bool(json['installed']),
        profile: _string(json['profile']),
        mods: _int(json['mods']),
        pakPath: _string(json['pakPath']),
        size: _int(json['size']),
        sha256: _string(json['sha256']),
        duration: json['duration'],
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'installed': installed,
        'profile': profile,
        'mods': mods,
        'pakPath': pakPath,
        'size': size,
        'sha256': sha256,
        'duration': duration,
        'warnings': warnings,
      };
}

class DrgAuditReport {
  const DrgAuditReport({
    this.profile = '',
    this.mods = const [],
    this.conflicts = const [],
    this.issues = const [],
    this.errorCount = 0,
    this.warningCount = 0,
    this.infoCount = 0,
    this.healthy = false,
    this.clean = false,
    this.worst = null,
  });
  final String profile;
  final List<DrgModAudit> mods;
  final List<DrgConflict> conflicts;
  final List<DrgIssue> issues;
  final int errorCount;
  final int warningCount;
  final int infoCount;
  final bool healthy;
  final bool clean;
  final DrgIssue? worst;

  factory DrgAuditReport.fromJson(Map<String, dynamic> json) =>
      DrgAuditReport(
        profile: _string(json['profile']),
        mods: _list(json['mods'], (item) => DrgModAudit.fromJson(_object(item))),
        conflicts: _list(json['conflicts'], (item) => DrgConflict.fromJson(_object(item))),
        issues: _list(json['issues'], (item) => DrgIssue.fromJson(_object(item))),
        errorCount: _int(json['errorCount']),
        warningCount: _int(json['warningCount']),
        infoCount: _int(json['infoCount']),
        healthy: _bool(json['healthy']),
        clean: _bool(json['clean']),
        worst: json['worst'] == null ? null : DrgIssue.fromJson(_object(json['worst'])),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile,
        'mods': [for (final item in mods) item.toJson()],
        'conflicts': [for (final item in conflicts) item.toJson()],
        'issues': [for (final item in issues) item.toJson()],
        'errorCount': errorCount,
        'warningCount': warningCount,
        'infoCount': infoCount,
        'healthy': healthy,
        'clean': clean,
        'worst': worst?.toJson(),
      };
}

class DrgAuditView {
  const DrgAuditView({
    required this.report,
  });
  final DrgAuditReport report;

  factory DrgAuditView.fromJson(Map<String, dynamic> json) =>
      DrgAuditView(
        report: DrgAuditReport.fromJson(_object(json['report'])),
      );

  Map<String, dynamic> toJson() => {
        'report': report.toJson(),
      };
}

class DrgBackup {
  const DrgBackup({
    this.id = '',
    this.profile = '',
    this.sha256 = '',
    this.size = 0,
    this.createdAt = '',
    this.path = '',
  });
  final String id;
  final String profile;
  final String sha256;
  final int size;
  final String createdAt;
  final String path;

  factory DrgBackup.fromJson(Map<String, dynamic> json) =>
      DrgBackup(
        id: _string(json['id']),
        profile: _string(json['profile']),
        sha256: _string(json['sha256']),
        size: _int(json['size']),
        createdAt: _string(json['createdAt']),
        path: _string(json['path']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'profile': profile,
        'sha256': sha256,
        'size': size,
        'createdAt': createdAt,
        'path': path,
      };
}

class DrgBackupsView {
  const DrgBackupsView({
    this.backups = const [],
  });
  final List<DrgBackup> backups;

  factory DrgBackupsView.fromJson(Map<String, dynamic> json) =>
      DrgBackupsView(
        backups: _list(json['backups'], (item) => DrgBackup.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'backups': [for (final item in backups) item.toJson()],
      };
}

class DrgCheck {
  const DrgCheck({
    this.code = '',
    this.label = '',
    this.status = '',
    this.detail = '',
    this.fix = null,
  });
  final String code;
  final String label;
  final String status;
  final String detail;
  final String? fix;

  factory DrgCheck.fromJson(Map<String, dynamic> json) =>
      DrgCheck(
        code: _string(json['code']),
        label: _string(json['label']),
        status: _string(json['status']),
        detail: _string(json['detail']),
        fix: _stringOrNull(json['fix']),
      );

  Map<String, dynamic> toJson() => {
        'code': code,
        'label': label,
        'status': status,
        'detail': detail,
        'fix': fix,
      };
}

class DrgConflict {
  const DrgConflict({
    this.path = '',
    this.winner = '',
    this.losers = const [],
    this.mods = const [],
  });
  final String path;
  final String winner;
  final List<String> losers;
  final List<String> mods;

  factory DrgConflict.fromJson(Map<String, dynamic> json) =>
      DrgConflict(
        path: _string(json['path']),
        winner: _string(json['winner']),
        losers: _list(json['losers'], (item) => _string(item)),
        mods: _list(json['mods'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'path': path,
        'winner': winner,
        'losers': losers,
        'mods': mods,
      };
}

class DrgDoctorReport {
  const DrgDoctorReport({
    this.healthy = false,
    this.checks = const [],
    required this.status,
    this.audit = null,
    this.launch = null,
    this.failures = 0,
    this.warnings = 0,
    this.firstFailure = null,
  });
  final bool healthy;
  final List<DrgCheck> checks;
  final DrgStatus status;
  final DrgAuditReport? audit;
  final SteamLaunchConfiguration? launch;
  final int failures;
  final int warnings;
  final DrgCheck? firstFailure;

  factory DrgDoctorReport.fromJson(Map<String, dynamic> json) =>
      DrgDoctorReport(
        healthy: _bool(json['healthy']),
        checks: _list(json['checks'], (item) => DrgCheck.fromJson(_object(item))),
        status: DrgStatus.fromJson(_object(json['status'])),
        audit: json['audit'] == null ? null : DrgAuditReport.fromJson(_object(json['audit'])),
        launch: json['launch'] == null ? null : SteamLaunchConfiguration.fromJson(_object(json['launch'])),
        failures: _int(json['failures']),
        warnings: _int(json['warnings']),
        firstFailure: json['firstFailure'] == null ? null : DrgCheck.fromJson(_object(json['firstFailure'])),
      );

  Map<String, dynamic> toJson() => {
        'healthy': healthy,
        'checks': [for (final item in checks) item.toJson()],
        'status': status.toJson(),
        'audit': audit?.toJson(),
        'launch': launch?.toJson(),
        'failures': failures,
        'warnings': warnings,
        'firstFailure': firstFailure?.toJson(),
      };
}

class DrgDoctorView {
  const DrgDoctorView({
    required this.report,
  });
  final DrgDoctorReport report;

  factory DrgDoctorView.fromJson(Map<String, dynamic> json) =>
      DrgDoctorView(
        report: DrgDoctorReport.fromJson(_object(json['report'])),
      );

  Map<String, dynamic> toJson() => {
        'report': report.toJson(),
      };
}

class DrgGcFile {
  const DrgGcFile({
    this.sha256 = '',
    this.size = 0,
    this.profiles = const [],
  });
  final String sha256;
  final int size;
  final List<String> profiles;

  factory DrgGcFile.fromJson(Map<String, dynamic> json) =>
      DrgGcFile(
        sha256: _string(json['sha256']),
        size: _int(json['size']),
        profiles: _list(json['profiles'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'sha256': sha256,
        'size': size,
        'profiles': profiles,
      };
}

class DrgGcReport {
  const DrgGcReport({
    this.files = 0,
    this.referenced = 0,
    this.orphaned = 0,
    this.orphanedBytes = 0,
    this.dryRun = false,
    this.removed = const [],
    this.warnings = const [],
  });
  final int files;
  final int referenced;
  final int orphaned;
  final int orphanedBytes;
  final bool dryRun;
  final List<DrgGcFile> removed;
  final List<String> warnings;

  factory DrgGcReport.fromJson(Map<String, dynamic> json) =>
      DrgGcReport(
        files: _int(json['files']),
        referenced: _int(json['referenced']),
        orphaned: _int(json['orphaned']),
        orphanedBytes: _int(json['orphanedBytes']),
        dryRun: _bool(json['dryRun']),
        removed: _list(json['removed'], (item) => DrgGcFile.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'files': files,
        'referenced': referenced,
        'orphaned': orphaned,
        'orphanedBytes': orphanedBytes,
        'dryRun': dryRun,
        'removed': [for (final item in removed) item.toJson()],
        'warnings': warnings,
      };
}

class DrgGcView {
  const DrgGcView({
    required this.report,
  });
  final DrgGcReport report;

  factory DrgGcView.fromJson(Map<String, dynamic> json) =>
      DrgGcView(
        report: DrgGcReport.fromJson(_object(json['report'])),
      );

  Map<String, dynamic> toJson() => {
        'report': report.toJson(),
      };
}

class DrgInstalledMod {
  const DrgInstalledMod({
    this.name = '',
    this.enabled = false,
    this.order = 0,
    this.size = 0,
    this.sha256 = '',
    this.source = '',
    this.url = null,
    this.pakVersion = '',
    this.entries = 0,
    this.issues = 0,
    this.conflicts = 0,
    this.hasAssetRegistry = false,
    this.modIoModId = null,
    this.modIoFileId = null,
    this.modIoVersion = null,
    this.modIoDependencies = null,
  });
  final String name;
  final bool enabled;
  final int order;
  final int size;
  final String sha256;
  final String source;
  final String? url;
  final String pakVersion;
  final int entries;
  final int issues;
  final int conflicts;
  final bool hasAssetRegistry;
  final int? modIoModId;
  final int? modIoFileId;
  final String? modIoVersion;
  final List<int>? modIoDependencies;

  factory DrgInstalledMod.fromJson(Map<String, dynamic> json) =>
      DrgInstalledMod(
        name: _string(json['name']),
        enabled: _bool(json['enabled']),
        order: _int(json['order']),
        size: _int(json['size']),
        sha256: _string(json['sha256']),
        source: _string(json['source']),
        url: _stringOrNull(json['url']),
        pakVersion: _string(json['pakVersion']),
        entries: _int(json['entries']),
        issues: _int(json['issues']),
        conflicts: _int(json['conflicts']),
        hasAssetRegistry: _bool(json['hasAssetRegistry']),
        modIoModId: _intOrNull(json['modIoModId']),
        modIoFileId: _intOrNull(json['modIoFileId']),
        modIoVersion: _stringOrNull(json['modIoVersion']),
        modIoDependencies: json['modIoDependencies'] == null ? null : _list(json['modIoDependencies'], (item) => _int(item)),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'enabled': enabled,
        'order': order,
        'size': size,
        'sha256': sha256,
        'source': source,
        'url': url,
        'pakVersion': pakVersion,
        'entries': entries,
        'issues': issues,
        'conflicts': conflicts,
        'hasAssetRegistry': hasAssetRegistry,
        'modIoModId': modIoModId,
        'modIoFileId': modIoFileId,
        'modIoVersion': modIoVersion,
        'modIoDependencies': modIoDependencies,
      };
}

class DrgIntegrationState {
  const DrgIntegrationState({
    this.kind = '',
    this.path = null,
    this.size = null,
    this.sha256 = null,
    this.profile = null,
    this.modCount = 0,
    this.mods = const [],
    this.createdAt = null,
    this.detail = null,
    this.installed = false,
    this.isCurrent = false,
  });
  final String kind;
  final String? path;
  final int? size;
  final String? sha256;
  final String? profile;
  final int modCount;
  final List<String> mods;
  final String? createdAt;
  final String? detail;
  final bool installed;
  final bool isCurrent;

  factory DrgIntegrationState.fromJson(Map<String, dynamic> json) =>
      DrgIntegrationState(
        kind: _string(json['kind']),
        path: _stringOrNull(json['path']),
        size: _intOrNull(json['size']),
        sha256: _stringOrNull(json['sha256']),
        profile: _stringOrNull(json['profile']),
        modCount: _int(json['modCount']),
        mods: _list(json['mods'], (item) => _string(item)),
        createdAt: _stringOrNull(json['createdAt']),
        detail: _stringOrNull(json['detail']),
        installed: _bool(json['installed']),
        isCurrent: _bool(json['isCurrent']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'path': path,
        'size': size,
        'sha256': sha256,
        'profile': profile,
        'modCount': modCount,
        'mods': mods,
        'createdAt': createdAt,
        'detail': detail,
        'installed': installed,
        'isCurrent': isCurrent,
      };
}

class DrgIntegrationView {
  const DrgIntegrationView({
    this.apply = null,
    this.uninstall = null,
    required this.state,
  });
  final DrgApplyResult? apply;
  final DrgUninstallResult? uninstall;
  final DrgIntegrationState state;

  factory DrgIntegrationView.fromJson(Map<String, dynamic> json) =>
      DrgIntegrationView(
        apply: json['apply'] == null ? null : DrgApplyResult.fromJson(_object(json['apply'])),
        uninstall: json['uninstall'] == null ? null : DrgUninstallResult.fromJson(_object(json['uninstall'])),
        state: DrgIntegrationState.fromJson(_object(json['state'])),
      );

  Map<String, dynamic> toJson() => {
        'apply': apply?.toJson(),
        'uninstall': uninstall?.toJson(),
        'state': state.toJson(),
      };
}

class DrgIssue {
  const DrgIssue({
    this.code = '',
    this.severity = '',
    this.message = '',
    this.mods = const [],
    this.path = null,
    this.fix = null,
  });
  final String code;
  final String severity;
  final String message;
  final List<String> mods;
  final String? path;
  final String? fix;

  factory DrgIssue.fromJson(Map<String, dynamic> json) =>
      DrgIssue(
        code: _string(json['code']),
        severity: _string(json['severity']),
        message: _string(json['message']),
        mods: _list(json['mods'], (item) => _string(item)),
        path: _stringOrNull(json['path']),
        fix: _stringOrNull(json['fix']),
      );

  Map<String, dynamic> toJson() => {
        'code': code,
        'severity': severity,
        'message': message,
        'mods': mods,
        'path': path,
        'fix': fix,
      };
}

class DrgModAddResult {
  const DrgModAddResult({
    this.added = const [],
    this.warnings = const [],
    this.unchanged = const [],
  });
  final List<DrgProfileMod> added;
  final List<String> warnings;
  final List<String> unchanged;

  factory DrgModAddResult.fromJson(Map<String, dynamic> json) =>
      DrgModAddResult(
        added: _list(json['added'], (item) => DrgProfileMod.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        unchanged: _list(json['unchanged'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'added': [for (final item in added) item.toJson()],
        'warnings': warnings,
        'unchanged': unchanged,
      };
}

class DrgModAudit {
  const DrgModAudit({
    this.name = '',
    this.enabled = false,
    this.order = 0,
    this.size = 0,
    this.sha256 = '',
    this.pakVersion = '',
    this.entries = 0,
    this.assets = 0,
    this.shaderFiles = 0,
    this.nonAssetFiles = 0,
    this.splitPairs = 0,
    this.hasAssetRegistry = false,
    this.baseOverrides = 0,
    this.conflicts = 0,
    this.issues = 0,
    this.hasAssets = false,
  });
  final String name;
  final bool enabled;
  final int order;
  final int size;
  final String sha256;
  final String pakVersion;
  final int entries;
  final int assets;
  final int shaderFiles;
  final int nonAssetFiles;
  final int splitPairs;
  final bool hasAssetRegistry;
  final int baseOverrides;
  final int conflicts;
  final int issues;
  final bool hasAssets;

  factory DrgModAudit.fromJson(Map<String, dynamic> json) =>
      DrgModAudit(
        name: _string(json['name']),
        enabled: _bool(json['enabled']),
        order: _int(json['order']),
        size: _int(json['size']),
        sha256: _string(json['sha256']),
        pakVersion: _string(json['pakVersion']),
        entries: _int(json['entries']),
        assets: _int(json['assets']),
        shaderFiles: _int(json['shaderFiles']),
        nonAssetFiles: _int(json['nonAssetFiles']),
        splitPairs: _int(json['splitPairs']),
        hasAssetRegistry: _bool(json['hasAssetRegistry']),
        baseOverrides: _int(json['baseOverrides']),
        conflicts: _int(json['conflicts']),
        issues: _int(json['issues']),
        hasAssets: _bool(json['hasAssets']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'enabled': enabled,
        'order': order,
        'size': size,
        'sha256': sha256,
        'pakVersion': pakVersion,
        'entries': entries,
        'assets': assets,
        'shaderFiles': shaderFiles,
        'nonAssetFiles': nonAssetFiles,
        'splitPairs': splitPairs,
        'hasAssetRegistry': hasAssetRegistry,
        'baseOverrides': baseOverrides,
        'conflicts': conflicts,
        'issues': issues,
        'hasAssets': hasAssets,
      };
}

class DrgModIoUpdateEntry {
  const DrgModIoUpdateEntry({
    this.name = '',
    this.updateAvailable = false,
    this.installedFileId = null,
    this.latestFileId = 0,
    this.installedVersion = null,
    this.latestVersion = null,
    this.detail = '',
  });
  final String name;
  final bool updateAvailable;
  final int? installedFileId;
  final int latestFileId;
  final String? installedVersion;
  final String? latestVersion;
  final String detail;

  factory DrgModIoUpdateEntry.fromJson(Map<String, dynamic> json) =>
      DrgModIoUpdateEntry(
        name: _string(json['name']),
        updateAvailable: _bool(json['updateAvailable']),
        installedFileId: _intOrNull(json['installedFileId']),
        latestFileId: _int(json['latestFileId']),
        installedVersion: _stringOrNull(json['installedVersion']),
        latestVersion: _stringOrNull(json['latestVersion']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'updateAvailable': updateAvailable,
        'installedFileId': installedFileId,
        'latestFileId': latestFileId,
        'installedVersion': installedVersion,
        'latestVersion': latestVersion,
        'detail': detail,
      };
}

class DrgModIoUpdateReport {
  const DrgModIoUpdateReport({
    this.checked = 0,
    this.updates = 0,
    this.entries = const [],
    this.warnings = const [],
  });
  final int checked;
  final int updates;
  final List<DrgModIoUpdateEntry> entries;
  final List<String> warnings;

  factory DrgModIoUpdateReport.fromJson(Map<String, dynamic> json) =>
      DrgModIoUpdateReport(
        checked: _int(json['checked']),
        updates: _int(json['updates']),
        entries: _list(json['entries'], (item) => DrgModIoUpdateEntry.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'checked': checked,
        'updates': updates,
        'entries': [for (final item in entries) item.toJson()],
        'warnings': warnings,
      };
}

class DrgModsView {
  const DrgModsView({
    this.mods = const [],
    this.profile = '',
    required this.integration,
    this.add = null,
    this.audit = null,
    this.updates = null,
  });
  final List<DrgInstalledMod> mods;
  final String profile;
  final DrgIntegrationState integration;
  final DrgModAddResult? add;
  final DrgAuditReport? audit;
  final DrgModIoUpdateReport? updates;

  factory DrgModsView.fromJson(Map<String, dynamic> json) =>
      DrgModsView(
        mods: _list(json['mods'], (item) => DrgInstalledMod.fromJson(_object(item))),
        profile: _string(json['profile']),
        integration: DrgIntegrationState.fromJson(_object(json['integration'])),
        add: json['add'] == null ? null : DrgModAddResult.fromJson(_object(json['add'])),
        audit: json['audit'] == null ? null : DrgAuditReport.fromJson(_object(json['audit'])),
        updates: json['updates'] == null ? null : DrgModIoUpdateReport.fromJson(_object(json['updates'])),
      );

  Map<String, dynamic> toJson() => {
        'mods': [for (final item in mods) item.toJson()],
        'profile': profile,
        'integration': integration.toJson(),
        'add': add?.toJson(),
        'audit': audit?.toJson(),
        'updates': updates?.toJson(),
      };
}

class DrgPlayView {
  const DrgPlayView({
    this.accepted = false,
    this.preview = false,
    this.action = '',
    this.command = null,
    this.error = null,
    this.next = null,
    this.warning = null,
    this.arguments = const [],
    required this.integration,
  });
  final bool accepted;
  final bool preview;
  final String action;
  final String? command;
  final String? error;
  final String? next;
  final String? warning;
  final List<String> arguments;
  final DrgIntegrationState integration;

  factory DrgPlayView.fromJson(Map<String, dynamic> json) =>
      DrgPlayView(
        accepted: _bool(json['accepted']),
        preview: _bool(json['preview']),
        action: _string(json['action']),
        command: _stringOrNull(json['command']),
        error: _stringOrNull(json['error']),
        next: _stringOrNull(json['next']),
        warning: _stringOrNull(json['warning']),
        arguments: _list(json['arguments'], (item) => _string(item)),
        integration: DrgIntegrationState.fromJson(_object(json['integration'])),
      );

  Map<String, dynamic> toJson() => {
        'accepted': accepted,
        'preview': preview,
        'action': action,
        'command': command,
        'error': error,
        'next': next,
        'warning': warning,
        'arguments': arguments,
        'integration': integration.toJson(),
      };
}

class DrgProfileMod {
  const DrgProfileMod({
    this.name = '',
    this.enabled = false,
    this.sha256 = '',
    this.size = 0,
    this.source = '',
    this.url = null,
    this.pakVersion = '',
    this.mountPoint = '',
    this.initSpacerig = const [],
    this.initCave = const [],
    this.addedAt = '',
    this.modIoModId = null,
    this.modIoFileId = null,
    this.modIoVersion = null,
    this.modIoDependencies = null,
  });
  final String name;
  final bool enabled;
  final String sha256;
  final int size;
  final String source;
  final String? url;
  final String pakVersion;
  final String mountPoint;
  final List<String> initSpacerig;
  final List<String> initCave;
  final String addedAt;
  final int? modIoModId;
  final int? modIoFileId;
  final String? modIoVersion;
  final List<int>? modIoDependencies;

  factory DrgProfileMod.fromJson(Map<String, dynamic> json) =>
      DrgProfileMod(
        name: _string(json['name']),
        enabled: _bool(json['enabled']),
        sha256: _string(json['sha256']),
        size: _int(json['size']),
        source: _string(json['source']),
        url: _stringOrNull(json['url']),
        pakVersion: _string(json['pakVersion']),
        mountPoint: _string(json['mountPoint']),
        initSpacerig: _list(json['initSpacerig'], (item) => _string(item)),
        initCave: _list(json['initCave'], (item) => _string(item)),
        addedAt: _string(json['addedAt']),
        modIoModId: _intOrNull(json['modIoModId']),
        modIoFileId: _intOrNull(json['modIoFileId']),
        modIoVersion: _stringOrNull(json['modIoVersion']),
        modIoDependencies: json['modIoDependencies'] == null ? null : _list(json['modIoDependencies'], (item) => _int(item)),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'enabled': enabled,
        'sha256': sha256,
        'size': size,
        'source': source,
        'url': url,
        'pakVersion': pakVersion,
        'mountPoint': mountPoint,
        'initSpacerig': initSpacerig,
        'initCave': initCave,
        'addedAt': addedAt,
        'modIoModId': modIoModId,
        'modIoFileId': modIoFileId,
        'modIoVersion': modIoVersion,
        'modIoDependencies': modIoDependencies,
      };
}

class DrgProfileSummary {
  const DrgProfileSummary({
    this.name = '',
    this.active = false,
    this.mods = 0,
    this.enabled = 0,
    this.root = '',
    this.readable = false,
  });
  final String name;
  final bool active;
  final int mods;
  final int enabled;
  final String root;
  final bool readable;

  factory DrgProfileSummary.fromJson(Map<String, dynamic> json) =>
      DrgProfileSummary(
        name: _string(json['name']),
        active: _bool(json['active']),
        mods: _int(json['mods']),
        enabled: _int(json['enabled']),
        root: _string(json['root']),
        readable: _bool(json['readable']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'active': active,
        'mods': mods,
        'enabled': enabled,
        'root': root,
        'readable': readable,
      };
}

class DrgProfileView {
  const DrgProfileView({
    required this.profile,
    this.previous = null,
    this.warnings = const [],
  });
  final DrgProfileSummary profile;
  final String? previous;
  final List<String> warnings;

  factory DrgProfileView.fromJson(Map<String, dynamic> json) =>
      DrgProfileView(
        profile: DrgProfileSummary.fromJson(_object(json['profile'])),
        previous: _stringOrNull(json['previous']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'profile': profile.toJson(),
        'previous': previous,
        'warnings': warnings,
      };
}

class DrgProfilesView {
  const DrgProfilesView({
    this.profiles = const [],
    this.active = null,
  });
  final List<DrgProfileSummary> profiles;
  final String? active;

  factory DrgProfilesView.fromJson(Map<String, dynamic> json) =>
      DrgProfilesView(
        profiles: _list(json['profiles'], (item) => DrgProfileSummary.fromJson(_object(item))),
        active: _stringOrNull(json['active']),
      );

  Map<String, dynamic> toJson() => {
        'profiles': [for (final item in profiles) item.toJson()],
        'active': active,
      };
}

class DrgRollbackResult {
  const DrgRollbackResult({
    this.restored = false,
    this.id = '',
    this.profile = '',
    required this.state,
    this.detail = '',
  });
  final bool restored;
  final String id;
  final String profile;
  final DrgIntegrationState state;
  final String detail;

  factory DrgRollbackResult.fromJson(Map<String, dynamic> json) =>
      DrgRollbackResult(
        restored: _bool(json['restored']),
        id: _string(json['id']),
        profile: _string(json['profile']),
        state: DrgIntegrationState.fromJson(_object(json['state'])),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'restored': restored,
        'id': id,
        'profile': profile,
        'state': state.toJson(),
        'detail': detail,
      };
}

class DrgRollbackView {
  const DrgRollbackView({
    required this.result,
  });
  final DrgRollbackResult result;

  factory DrgRollbackView.fromJson(Map<String, dynamic> json) =>
      DrgRollbackView(
        result: DrgRollbackResult.fromJson(_object(json['result'])),
      );

  Map<String, dynamic> toJson() => {
        'result': result.toJson(),
      };
}

class DrgStatus {
  const DrgStatus({
    this.steamFound = false,
    this.steamRoot = null,
    required this.steamClient,
    required this.steamSession,
    required this.steamOwnership,
    this.discovery = null,
    required this.app,
    this.activeProfile = null,
    this.enabledMods = 0,
    this.running = false,
    required this.integration,
    this.runtimeFilePresent = false,
    this.runtimeFileCurrent = false,
    this.next = '',
    this.warnings = const [],
    this.audit = null,
    this.launch = null,
  });
  final bool steamFound;
  final String? steamRoot;
  final SteamClientState steamClient;
  final SteamSessionState steamSession;
  final SteamOwnershipState steamOwnership;
  final SteamDiscoveryReport? discovery;
  final DrgAppState app;
  final DrgProfileSummary? activeProfile;
  final int enabledMods;
  final bool running;
  final DrgIntegrationState integration;
  final bool runtimeFilePresent;
  final bool runtimeFileCurrent;
  final String next;
  final List<String> warnings;
  final DrgAuditReport? audit;
  final SteamLaunchConfiguration? launch;

  factory DrgStatus.fromJson(Map<String, dynamic> json) =>
      DrgStatus(
        steamFound: _bool(json['steamFound']),
        steamRoot: _stringOrNull(json['steamRoot']),
        steamClient: SteamClientState.fromJson(_object(json['steamClient'])),
        steamSession: SteamSessionState.fromJson(_object(json['steamSession'])),
        steamOwnership: SteamOwnershipState.fromJson(_object(json['steamOwnership'])),
        discovery: json['discovery'] == null ? null : SteamDiscoveryReport.fromJson(_object(json['discovery'])),
        app: DrgAppState.fromJson(_object(json['app'])),
        activeProfile: json['activeProfile'] == null ? null : DrgProfileSummary.fromJson(_object(json['activeProfile'])),
        enabledMods: _int(json['enabledMods']),
        running: _bool(json['running']),
        integration: DrgIntegrationState.fromJson(_object(json['integration'])),
        runtimeFilePresent: _bool(json['runtimeFilePresent']),
        runtimeFileCurrent: _bool(json['runtimeFileCurrent']),
        next: _string(json['next']),
        warnings: _list(json['warnings'], (item) => _string(item)),
        audit: json['audit'] == null ? null : DrgAuditReport.fromJson(_object(json['audit'])),
        launch: json['launch'] == null ? null : SteamLaunchConfiguration.fromJson(_object(json['launch'])),
      );

  Map<String, dynamic> toJson() => {
        'steamFound': steamFound,
        'steamRoot': steamRoot,
        'steamClient': steamClient.toJson(),
        'steamSession': steamSession.toJson(),
        'steamOwnership': steamOwnership.toJson(),
        'discovery': discovery?.toJson(),
        'app': app.toJson(),
        'activeProfile': activeProfile?.toJson(),
        'enabledMods': enabledMods,
        'running': running,
        'integration': integration.toJson(),
        'runtimeFilePresent': runtimeFilePresent,
        'runtimeFileCurrent': runtimeFileCurrent,
        'next': next,
        'warnings': warnings,
        'audit': audit?.toJson(),
        'launch': launch?.toJson(),
      };
}

class DrgStatusView {
  const DrgStatusView({
    required this.status,
    this.warnings = const [],
  });
  final DrgStatus status;
  final List<String> warnings;

  factory DrgStatusView.fromJson(Map<String, dynamic> json) =>
      DrgStatusView(
        status: DrgStatus.fromJson(_object(json['status'])),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'status': status.toJson(),
        'warnings': warnings,
      };
}

class DrgUninstallResult {
  const DrgUninstallResult({
    this.removed = false,
    this.pakPath = null,
    this.detail = '',
    this.warnings = const [],
  });
  final bool removed;
  final String? pakPath;
  final String detail;
  final List<String> warnings;

  factory DrgUninstallResult.fromJson(Map<String, dynamic> json) =>
      DrgUninstallResult(
        removed: _bool(json['removed']),
        pakPath: _stringOrNull(json['pakPath']),
        detail: _string(json['detail']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'removed': removed,
        'pakPath': pakPath,
        'detail': detail,
        'warnings': warnings,
      };
}

class DrgVerifyEntry {
  const DrgVerifyEntry({
    this.name = '',
    this.ok = false,
    this.detail = '',
  });
  final String name;
  final bool ok;
  final String detail;

  factory DrgVerifyEntry.fromJson(Map<String, dynamic> json) =>
      DrgVerifyEntry(
        name: _string(json['name']),
        ok: _bool(json['ok']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'ok': ok,
        'detail': detail,
      };
}

class DrgVerifyReport {
  const DrgVerifyReport({
    this.checked = 0,
    this.failed = 0,
    this.entries = const [],
  });
  final int checked;
  final int failed;
  final List<DrgVerifyEntry> entries;

  factory DrgVerifyReport.fromJson(Map<String, dynamic> json) =>
      DrgVerifyReport(
        checked: _int(json['checked']),
        failed: _int(json['failed']),
        entries: _list(json['entries'], (item) => DrgVerifyEntry.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'checked': checked,
        'failed': failed,
        'entries': [for (final item in entries) item.toJson()],
      };
}

class DrgVerifyView {
  const DrgVerifyView({
    required this.report,
  });
  final DrgVerifyReport report;

  factory DrgVerifyView.fromJson(Map<String, dynamic> json) =>
      DrgVerifyView(
        report: DrgVerifyReport.fromJson(_object(json['report'])),
      );

  Map<String, dynamic> toJson() => {
        'report': report.toJson(),
      };
}

class GameCapabilities {
  const GameCapabilities({
    this.contributesInstances = false,
    this.usesAccounts = false,
    this.hasMods = false,
    this.managesInstall = false,
    this.canLaunch = false,
    this.supervisesProcess = false,
    this.externalStores = const [],
    this.requiresCurrentVersion = false,
  });
  final bool contributesInstances;
  final bool usesAccounts;
  final bool hasMods;
  final bool managesInstall;
  final bool canLaunch;
  final bool supervisesProcess;
  final List<String> externalStores;
  final bool requiresCurrentVersion;

  factory GameCapabilities.fromJson(Map<String, dynamic> json) =>
      GameCapabilities(
        contributesInstances: _bool(json['contributesInstances']),
        usesAccounts: _bool(json['usesAccounts']),
        hasMods: _bool(json['hasMods']),
        managesInstall: _bool(json['managesInstall']),
        canLaunch: _bool(json['canLaunch']),
        supervisesProcess: _bool(json['supervisesProcess']),
        externalStores: _list(json['externalStores'], (item) => _string(item)),
        requiresCurrentVersion: _bool(json['requiresCurrentVersion']),
      );

  Map<String, dynamic> toJson() => {
        'contributesInstances': contributesInstances,
        'usesAccounts': usesAccounts,
        'hasMods': hasMods,
        'managesInstall': managesInstall,
        'canLaunch': canLaunch,
        'supervisesProcess': supervisesProcess,
        'externalStores': externalStores,
        'requiresCurrentVersion': requiresCurrentVersion,
      };
}

class GameExternalIdentity {
  const GameExternalIdentity({
    this.kind = '',
    this.value = '',
  });
  final String kind;
  final String value;

  factory GameExternalIdentity.fromJson(Map<String, dynamic> json) =>
      GameExternalIdentity(
        kind: _string(json['kind']),
        value: _string(json['value']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'value': value,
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

class HoYoOpenView {
  const HoYoOpenView({
    this.action = '',
    this.command = '',
    this.started = false,
    this.detail = null,
  });
  final String action;
  final String command;
  final bool started;
  final String? detail;

  factory HoYoOpenView.fromJson(Map<String, dynamic> json) =>
      HoYoOpenView(
        action: _string(json['action']),
        command: _string(json['command']),
        started: _bool(json['started']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'action': action,
        'command': command,
        'started': started,
        'detail': detail,
      };
}

class HoYoPlayView {
  const HoYoPlayView({
    this.action = '',
    this.command = '',
    this.started = false,
    this.version = null,
    this.next = null,
    this.detail = null,
  });
  final String action;
  final String command;
  final bool started;
  final String? version;
  final String? next;
  final String? detail;

  factory HoYoPlayView.fromJson(Map<String, dynamic> json) =>
      HoYoPlayView(
        action: _string(json['action']),
        command: _string(json['command']),
        started: _bool(json['started']),
        version: _stringOrNull(json['version']),
        next: _stringOrNull(json['next']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'action': action,
        'command': command,
        'started': started,
        'version': version,
        'next': next,
        'detail': detail,
      };
}

class HoYoSetupView {
  const HoYoSetupView({
    this.gameDirectory = null,
    this.latestVersionOverride = null,
    this.found = false,
    this.ready = false,
    this.version = null,
    this.next = null,
    this.warnings = const [],
  });
  final String? gameDirectory;
  final String? latestVersionOverride;
  final bool found;
  final bool ready;
  final String? version;
  final String? next;
  final List<String> warnings;

  factory HoYoSetupView.fromJson(Map<String, dynamic> json) =>
      HoYoSetupView(
        gameDirectory: _stringOrNull(json['gameDirectory']),
        latestVersionOverride: _stringOrNull(json['latestVersionOverride']),
        found: _bool(json['found']),
        ready: _bool(json['ready']),
        version: _stringOrNull(json['version']),
        next: _stringOrNull(json['next']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'gameDirectory': gameDirectory,
        'latestVersionOverride': latestVersionOverride,
        'found': found,
        'ready': ready,
        'version': version,
        'next': next,
        'warnings': warnings,
      };
}

class HoYoStatusView {
  const HoYoStatusView({
    this.installation = null,
    this.source = null,
    this.steamInstall = false,
    this.version = null,
    this.channel = null,
    this.subChannel = null,
    this.cps = null,
    this.sdkVersion = null,
    this.branch = null,
    this.explicitRoot = null,
    this.latestVersionOverride = null,
    this.userData = null,
    this.next = null,
    this.problems = const [],
    this.warnings = const [],
  });
  final String? installation;
  final String? source;
  final bool steamInstall;
  final String? version;
  final String? channel;
  final String? subChannel;
  final String? cps;
  final String? sdkVersion;
  final String? branch;
  final String? explicitRoot;
  final String? latestVersionOverride;
  final String? userData;
  final String? next;
  final List<String> problems;
  final List<String> warnings;

  factory HoYoStatusView.fromJson(Map<String, dynamic> json) =>
      HoYoStatusView(
        installation: _stringOrNull(json['installation']),
        source: _stringOrNull(json['source']),
        steamInstall: _bool(json['steamInstall']),
        version: _stringOrNull(json['version']),
        channel: _stringOrNull(json['channel']),
        subChannel: _stringOrNull(json['subChannel']),
        cps: _stringOrNull(json['cps']),
        sdkVersion: _stringOrNull(json['sdkVersion']),
        branch: _stringOrNull(json['branch']),
        explicitRoot: _stringOrNull(json['explicitRoot']),
        latestVersionOverride: _stringOrNull(json['latestVersionOverride']),
        userData: _stringOrNull(json['userData']),
        next: _stringOrNull(json['next']),
        problems: _list(json['problems'], (item) => _string(item)),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'installation': installation,
        'source': source,
        'steamInstall': steamInstall,
        'version': version,
        'channel': channel,
        'subChannel': subChannel,
        'cps': cps,
        'sdkVersion': sdkVersion,
        'branch': branch,
        'explicitRoot': explicitRoot,
        'latestVersionOverride': latestVersionOverride,
        'userData': userData,
        'next': next,
        'problems': problems,
        'warnings': warnings,
      };
}

class HytaleDiscoveryView {
  const HytaleDiscoveryView({
    this.installations = const [],
    this.searched = const [],
  });
  final List<HytaleInstallView> installations;
  final List<String> searched;

  factory HytaleDiscoveryView.fromJson(Map<String, dynamic> json) =>
      HytaleDiscoveryView(
        installations: _list(json['installations'], (item) => HytaleInstallView.fromJson(_object(item))),
        searched: _list(json['searched'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'installations': [for (final item in installations) item.toJson()],
        'searched': searched,
      };
}

class HytaleDoctorView {
  const HytaleDoctorView({
    required this.discovery,
    this.instances = const [],
    this.profiles = const [],
    this.selectedInstanceId = null,
    this.selectedProfileId = null,
    this.clientInstalled = false,
    this.assetsPresent = false,
    this.javaExecutable = null,
    this.javaFound = false,
    this.javaCompatible = false,
    this.javaMajor = null,
    this.running = false,
    this.next = '',
  });
  final HytaleDiscoveryView discovery;
  final List<HytaleInstanceView> instances;
  final List<HytaleProfileView> profiles;
  final String? selectedInstanceId;
  final String? selectedProfileId;
  final bool clientInstalled;
  final bool assetsPresent;
  final String? javaExecutable;
  final bool javaFound;
  final bool javaCompatible;
  final int? javaMajor;
  final bool running;
  final String next;

  factory HytaleDoctorView.fromJson(Map<String, dynamic> json) =>
      HytaleDoctorView(
        discovery: HytaleDiscoveryView.fromJson(_object(json['discovery'])),
        instances: _list(json['instances'], (item) => HytaleInstanceView.fromJson(_object(item))),
        profiles: _list(json['profiles'], (item) => HytaleProfileView.fromJson(_object(item))),
        selectedInstanceId: _stringOrNull(json['selectedInstanceId']),
        selectedProfileId: _stringOrNull(json['selectedProfileId']),
        clientInstalled: _bool(json['clientInstalled']),
        assetsPresent: _bool(json['assetsPresent']),
        javaExecutable: _stringOrNull(json['javaExecutable']),
        javaFound: _bool(json['javaFound']),
        javaCompatible: _bool(json['javaCompatible']),
        javaMajor: _intOrNull(json['javaMajor']),
        running: _bool(json['running']),
        next: _string(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'discovery': discovery.toJson(),
        'instances': [for (final item in instances) item.toJson()],
        'profiles': [for (final item in profiles) item.toJson()],
        'selectedInstanceId': selectedInstanceId,
        'selectedProfileId': selectedProfileId,
        'clientInstalled': clientInstalled,
        'assetsPresent': assetsPresent,
        'javaExecutable': javaExecutable,
        'javaFound': javaFound,
        'javaCompatible': javaCompatible,
        'javaMajor': javaMajor,
        'running': running,
        'next': next,
      };
}

class HytaleImportView {
  const HytaleImportView({
    this.instancesAdded = 0,
    this.instancesSkipped = 0,
    this.profilesAdded = 0,
    this.profilesSkipped = 0,
    this.roots = const [],
  });
  final int instancesAdded;
  final int instancesSkipped;
  final int profilesAdded;
  final int profilesSkipped;
  final List<String> roots;

  factory HytaleImportView.fromJson(Map<String, dynamic> json) =>
      HytaleImportView(
        instancesAdded: _int(json['instancesAdded']),
        instancesSkipped: _int(json['instancesSkipped']),
        profilesAdded: _int(json['profilesAdded']),
        profilesSkipped: _int(json['profilesSkipped']),
        roots: _list(json['roots'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'instancesAdded': instancesAdded,
        'instancesSkipped': instancesSkipped,
        'profilesAdded': profilesAdded,
        'profilesSkipped': profilesSkipped,
        'roots': roots,
      };
}

class HytaleInstallResultView {
  const HytaleInstallResultView({
    this.version = '',
    this.patchline = '',
    this.gameDirectory = '',
    this.clientExecutable = '',
    this.hasAssets = false,
    this.archivePath = '',
    this.archiveBytes = 0,
    this.mirror = null,
    this.skipped = null,
  });
  final String version;
  final String patchline;
  final String gameDirectory;
  final String clientExecutable;
  final bool hasAssets;
  final String archivePath;
  final int archiveBytes;
  final String? mirror;
  final List<String>? skipped;

  factory HytaleInstallResultView.fromJson(Map<String, dynamic> json) =>
      HytaleInstallResultView(
        version: _string(json['version']),
        patchline: _string(json['patchline']),
        gameDirectory: _string(json['gameDirectory']),
        clientExecutable: _string(json['clientExecutable']),
        hasAssets: _bool(json['hasAssets']),
        archivePath: _string(json['archivePath']),
        archiveBytes: _int(json['archiveBytes']),
        mirror: _stringOrNull(json['mirror']),
        skipped: json['skipped'] == null ? null : _list(json['skipped'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'patchline': patchline,
        'gameDirectory': gameDirectory,
        'clientExecutable': clientExecutable,
        'hasAssets': hasAssets,
        'archivePath': archivePath,
        'archiveBytes': archiveBytes,
        'mirror': mirror,
        'skipped': skipped,
      };
}

class HytaleInstallView {
  const HytaleInstallView({
    this.id = '',
    this.kind = '',
    this.displayName = '',
    this.gameDirectory = '',
    this.userDataDirectory = null,
    this.branch = '',
    this.build = null,
    this.versionName = null,
    this.installed = false,
    this.hasAssets = false,
    this.javaExecutable = null,
    this.detail = '',
  });
  final String id;
  final String kind;
  final String displayName;
  final String gameDirectory;
  final String? userDataDirectory;
  final String branch;
  final String? build;
  final String? versionName;
  final bool installed;
  final bool hasAssets;
  final String? javaExecutable;
  final String detail;

  factory HytaleInstallView.fromJson(Map<String, dynamic> json) =>
      HytaleInstallView(
        id: _string(json['id']),
        kind: _string(json['kind']),
        displayName: _string(json['displayName']),
        gameDirectory: _string(json['gameDirectory']),
        userDataDirectory: _stringOrNull(json['userDataDirectory']),
        branch: _string(json['branch']),
        build: _stringOrNull(json['build']),
        versionName: _stringOrNull(json['versionName']),
        installed: _bool(json['installed']),
        hasAssets: _bool(json['hasAssets']),
        javaExecutable: _stringOrNull(json['javaExecutable']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'kind': kind,
        'displayName': displayName,
        'gameDirectory': gameDirectory,
        'userDataDirectory': userDataDirectory,
        'branch': branch,
        'build': build,
        'versionName': versionName,
        'installed': installed,
        'hasAssets': hasAssets,
        'javaExecutable': javaExecutable,
        'detail': detail,
      };
}

class HytaleInstanceEditView {
  const HytaleInstanceEditView({
    this.id = '',
    this.name = '',
    this.notes = null,
    this.description = null,
    this.iconPath = null,
    this.environment = null,
  });
  final String id;
  final String name;
  final String? notes;
  final String? description;
  final String? iconPath;
  final Map<String, String>? environment;

  factory HytaleInstanceEditView.fromJson(Map<String, dynamic> json) =>
      HytaleInstanceEditView(
        id: _string(json['id']),
        name: _string(json['name']),
        notes: _stringOrNull(json['notes']),
        description: _stringOrNull(json['description']),
        iconPath: _stringOrNull(json['iconPath']),
        environment: json['environment'] == null ? null : _map(json['environment'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'notes': notes,
        'description': description,
        'iconPath': iconPath,
        'environment': environment,
      };
}

class HytaleInstanceList {
  const HytaleInstanceList({
    this.instances = const [],
  });
  final List<HytaleInstanceView> instances;

  factory HytaleInstanceList.fromJson(Map<String, dynamic> json) =>
      HytaleInstanceList(
        instances: _list(json['instances'], (item) => HytaleInstanceView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instances': [for (final item in instances) item.toJson()],
      };
}

class HytaleInstanceRemoveView {
  const HytaleInstanceRemoveView({
    this.instanceId = '',
    this.deletedUserData = false,
  });
  final String instanceId;
  final bool deletedUserData;

  factory HytaleInstanceRemoveView.fromJson(Map<String, dynamic> json) =>
      HytaleInstanceRemoveView(
        instanceId: _string(json['instanceId']),
        deletedUserData: _bool(json['deletedUserData']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'deletedUserData': deletedUserData,
      };
}

class HytaleInstanceView {
  const HytaleInstanceView({
    this.id = '',
    this.name = '',
    this.kind = '',
    this.source = '',
    this.gameDirectory = '',
    this.userDataDirectory = '',
    this.ownsUserData = false,
    this.javaExecutable = null,
    this.branch = '',
    this.build = null,
    this.versionName = null,
    this.selected = false,
    this.installed = false,
    this.mods = 0,
    this.worlds = 0,
    this.playedSeconds = 0,
    this.lastPlayed = null,
    this.notes = null,
    this.description = null,
    this.iconPath = null,
    this.environment = null,
    this.running = false,
    this.sessionId = null,
    this.sessionStartedAt = null,
  });
  final String id;
  final String name;
  final String kind;
  final String source;
  final String gameDirectory;
  final String userDataDirectory;
  final bool ownsUserData;
  final String? javaExecutable;
  final String branch;
  final String? build;
  final String? versionName;
  final bool selected;
  final bool installed;
  final int mods;
  final int worlds;
  final int playedSeconds;
  final String? lastPlayed;
  final String? notes;
  final String? description;
  final String? iconPath;
  final Map<String, String>? environment;
  final bool running;
  final String? sessionId;
  final String? sessionStartedAt;

  factory HytaleInstanceView.fromJson(Map<String, dynamic> json) =>
      HytaleInstanceView(
        id: _string(json['id']),
        name: _string(json['name']),
        kind: _string(json['kind']),
        source: _string(json['source']),
        gameDirectory: _string(json['gameDirectory']),
        userDataDirectory: _string(json['userDataDirectory']),
        ownsUserData: _bool(json['ownsUserData']),
        javaExecutable: _stringOrNull(json['javaExecutable']),
        branch: _string(json['branch']),
        build: _stringOrNull(json['build']),
        versionName: _stringOrNull(json['versionName']),
        selected: _bool(json['selected']),
        installed: _bool(json['installed']),
        mods: _int(json['mods']),
        worlds: _int(json['worlds']),
        playedSeconds: _int(json['playedSeconds']),
        lastPlayed: _stringOrNull(json['lastPlayed']),
        notes: _stringOrNull(json['notes']),
        description: _stringOrNull(json['description']),
        iconPath: _stringOrNull(json['iconPath']),
        environment: json['environment'] == null ? null : _map(json['environment'], (item) => _string(item)),
        running: _bool(json['running']),
        sessionId: _stringOrNull(json['sessionId']),
        sessionStartedAt: _stringOrNull(json['sessionStartedAt']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'kind': kind,
        'source': source,
        'gameDirectory': gameDirectory,
        'userDataDirectory': userDataDirectory,
        'ownsUserData': ownsUserData,
        'javaExecutable': javaExecutable,
        'branch': branch,
        'build': build,
        'versionName': versionName,
        'selected': selected,
        'installed': installed,
        'mods': mods,
        'worlds': worlds,
        'playedSeconds': playedSeconds,
        'lastPlayed': lastPlayed,
        'notes': notes,
        'description': description,
        'iconPath': iconPath,
        'environment': environment,
        'running': running,
        'sessionId': sessionId,
        'sessionStartedAt': sessionStartedAt,
      };
}

class HytaleJavaView {
  const HytaleJavaView({
    this.instanceId = '',
    this.javaExecutable = null,
    this.exists = false,
    this.compatible = false,
    this.major = null,
    this.detail = null,
  });
  final String instanceId;
  final String? javaExecutable;
  final bool exists;
  final bool compatible;
  final int? major;
  final String? detail;

  factory HytaleJavaView.fromJson(Map<String, dynamic> json) =>
      HytaleJavaView(
        instanceId: _string(json['instanceId']),
        javaExecutable: _stringOrNull(json['javaExecutable']),
        exists: _bool(json['exists']),
        compatible: _bool(json['compatible']),
        major: _intOrNull(json['major']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'javaExecutable': javaExecutable,
        'exists': exists,
        'compatible': compatible,
        'major': major,
        'detail': detail,
      };
}

class HytaleLogEntry {
  const HytaleLogEntry({
    this.text = '',
    this.level = '',
  });
  final String text;
  final String level;

  factory HytaleLogEntry.fromJson(Map<String, dynamic> json) =>
      HytaleLogEntry(
        text: _string(json['text']),
        level: _string(json['level']),
      );

  Map<String, dynamic> toJson() => {
        'text': text,
        'level': level,
      };
}

class HytaleLogLevelCount {
  const HytaleLogLevelCount({
    this.level = '',
    this.count = 0,
  });
  final String level;
  final int count;

  factory HytaleLogLevelCount.fromJson(Map<String, dynamic> json) =>
      HytaleLogLevelCount(
        level: _string(json['level']),
        count: _int(json['count']),
      );

  Map<String, dynamic> toJson() => {
        'level': level,
        'count': count,
      };
}

class HytaleLogList {
  const HytaleLogList({
    this.instanceId = '',
    this.sources = const [],
  });
  final String instanceId;
  final List<HytaleLogSource> sources;

  factory HytaleLogList.fromJson(Map<String, dynamic> json) =>
      HytaleLogList(
        instanceId: _string(json['instanceId']),
        sources: _list(json['sources'], (item) => HytaleLogSource.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'sources': [for (final item in sources) item.toJson()],
      };
}

class HytaleLogSource {
  const HytaleLogSource({
    this.id = '',
    this.kind = '',
    this.path = '',
    this.bytes = 0,
    this.lastWrite = '',
  });
  final String id;
  final String kind;
  final String path;
  final int bytes;
  final String lastWrite;

  factory HytaleLogSource.fromJson(Map<String, dynamic> json) =>
      HytaleLogSource(
        id: _string(json['id']),
        kind: _string(json['kind']),
        path: _string(json['path']),
        bytes: _int(json['bytes']),
        lastWrite: _string(json['lastWrite']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'kind': kind,
        'path': path,
        'bytes': bytes,
        'lastWrite': lastWrite,
      };
}

class HytaleLogTail {
  const HytaleLogTail({
    this.sourceId = '',
    this.kind = '',
    this.path = '',
    this.entries = const [],
    this.levels = const [],
    this.truncated = false,
    this.warning = null,
    this.totalLines = 0,
    this.startLine = 0,
    this.nextCursor = 0,
    this.reset = false,
  });
  final String sourceId;
  final String kind;
  final String path;
  final List<HytaleLogEntry> entries;
  final List<HytaleLogLevelCount> levels;
  final bool truncated;
  final String? warning;
  final int totalLines;
  final int startLine;
  final int nextCursor;
  final bool reset;

  factory HytaleLogTail.fromJson(Map<String, dynamic> json) =>
      HytaleLogTail(
        sourceId: _string(json['sourceId']),
        kind: _string(json['kind']),
        path: _string(json['path']),
        entries: _list(json['entries'], (item) => HytaleLogEntry.fromJson(_object(item))),
        levels: _list(json['levels'], (item) => HytaleLogLevelCount.fromJson(_object(item))),
        truncated: _bool(json['truncated']),
        warning: _stringOrNull(json['warning']),
        totalLines: _int(json['totalLines']),
        startLine: _int(json['startLine']),
        nextCursor: _int(json['nextCursor']),
        reset: _bool(json['reset']),
      );

  Map<String, dynamic> toJson() => {
        'sourceId': sourceId,
        'kind': kind,
        'path': path,
        'entries': [for (final item in entries) item.toJson()],
        'levels': [for (final item in levels) item.toJson()],
        'truncated': truncated,
        'warning': warning,
        'totalLines': totalLines,
        'startLine': startLine,
        'nextCursor': nextCursor,
        'reset': reset,
      };
}

class HytaleMirrorList {
  const HytaleMirrorList({
    this.mirrors = const [],
  });
  final List<HytaleMirrorView> mirrors;

  factory HytaleMirrorList.fromJson(Map<String, dynamic> json) =>
      HytaleMirrorList(
        mirrors: _list(json['mirrors'], (item) => HytaleMirrorView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'mirrors': [for (final item in mirrors) item.toJson()],
      };
}

class HytaleMirrorRemoveView {
  const HytaleMirrorRemoveView({
    this.mirrorId = '',
    this.removed = false,
  });
  final String mirrorId;
  final bool removed;

  factory HytaleMirrorRemoveView.fromJson(Map<String, dynamic> json) =>
      HytaleMirrorRemoveView(
        mirrorId: _string(json['mirrorId']),
        removed: _bool(json['removed']),
      );

  Map<String, dynamic> toJson() => {
        'mirrorId': mirrorId,
        'removed': removed,
      };
}

class HytaleMirrorSpeedList {
  const HytaleMirrorSpeedList({
    this.mirrors = const [],
  });
  final List<HytaleMirrorSpeedView> mirrors;

  factory HytaleMirrorSpeedList.fromJson(Map<String, dynamic> json) =>
      HytaleMirrorSpeedList(
        mirrors: _list(json['mirrors'], (item) => HytaleMirrorSpeedView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'mirrors': [for (final item in mirrors) item.toJson()],
      };
}

class HytaleMirrorSpeedView {
  const HytaleMirrorSpeedView({
    this.id = '',
    this.name = '',
    this.available = false,
    this.pingMilliseconds = 0,
    this.megabytesPerSecond = null,
    this.error = null,
    this.testedAt = '',
  });
  final String id;
  final String name;
  final bool available;
  final int pingMilliseconds;
  final double? megabytesPerSecond;
  final String? error;
  final String testedAt;

  factory HytaleMirrorSpeedView.fromJson(Map<String, dynamic> json) =>
      HytaleMirrorSpeedView(
        id: _string(json['id']),
        name: _string(json['name']),
        available: _bool(json['available']),
        pingMilliseconds: _int(json['pingMilliseconds']),
        megabytesPerSecond: _doubleOrNull(json['megabytesPerSecond']),
        error: _stringOrNull(json['error']),
        testedAt: _string(json['testedAt']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'available': available,
        'pingMilliseconds': pingMilliseconds,
        'megabytesPerSecond': megabytesPerSecond,
        'error': error,
        'testedAt': testedAt,
      };
}

class HytaleMirrorView {
  const HytaleMirrorView({
    this.id = '',
    this.name = '',
    this.source = '',
    this.addedAt = '',
  });
  final String id;
  final String name;
  final String source;
  final String addedAt;

  factory HytaleMirrorView.fromJson(Map<String, dynamic> json) =>
      HytaleMirrorView(
        id: _string(json['id']),
        name: _string(json['name']),
        source: _string(json['source']),
        addedAt: _string(json['addedAt']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'source': source,
        'addedAt': addedAt,
      };
}

class HytaleModInfo {
  const HytaleModInfo({
    this.file = '',
    this.title = '',
    this.id = '',
    this.version = '',
    this.kind = '',
    this.sizeBytes = null,
    this.modifiedAt = null,
    this.readable = false,
    this.dependencies = const [],
    this.enabled = false,
    this.author = null,
    this.releaseType = null,
  });
  final String file;
  final String title;
  final String id;
  final String version;
  final String kind;
  final int? sizeBytes;
  final String? modifiedAt;
  final bool readable;
  final List<String> dependencies;
  final bool enabled;
  final String? author;
  final String? releaseType;

  factory HytaleModInfo.fromJson(Map<String, dynamic> json) =>
      HytaleModInfo(
        file: _string(json['file']),
        title: _string(json['title']),
        id: _string(json['id']),
        version: _string(json['version']),
        kind: _string(json['kind']),
        sizeBytes: _intOrNull(json['sizeBytes']),
        modifiedAt: _stringOrNull(json['modifiedAt']),
        readable: _bool(json['readable']),
        dependencies: _list(json['dependencies'], (item) => _string(item)),
        enabled: _bool(json['enabled']),
        author: _stringOrNull(json['author']),
        releaseType: _stringOrNull(json['releaseType']),
      );

  Map<String, dynamic> toJson() => {
        'file': file,
        'title': title,
        'id': id,
        'version': version,
        'kind': kind,
        'sizeBytes': sizeBytes,
        'modifiedAt': modifiedAt,
        'readable': readable,
        'dependencies': dependencies,
        'enabled': enabled,
        'author': author,
        'releaseType': releaseType,
      };
}

class HytaleModList {
  const HytaleModList({
    this.instanceId = '',
    this.mods = const [],
  });
  final String instanceId;
  final List<HytaleModInfo> mods;

  factory HytaleModList.fromJson(Map<String, dynamic> json) =>
      HytaleModList(
        instanceId: _string(json['instanceId']),
        mods: _list(json['mods'], (item) => HytaleModInfo.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'mods': [for (final item in mods) item.toJson()],
      };
}

class HytaleModSelection {
  const HytaleModSelection({
    this.source = '',
    this.projectId = '',
    this.fileId = null,
    this.key = '',
  });
  final String source;
  final String projectId;
  final String? fileId;
  final String key;

  factory HytaleModSelection.fromJson(Map<String, dynamic> json) =>
      HytaleModSelection(
        source: _string(json['source']),
        projectId: _string(json['projectId']),
        fileId: _stringOrNull(json['fileId']),
        key: _string(json['key']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'projectId': projectId,
        'fileId': fileId,
        'key': key,
      };
}

class HytaleModUpdateChange {
  const HytaleModUpdateChange({
    this.name = '',
    this.source = '',
    this.projectId = '',
    this.fromFileId = '',
    this.toFileId = '',
    this.fileName = '',
  });
  final String name;
  final String source;
  final String projectId;
  final String fromFileId;
  final String toFileId;
  final String fileName;

  factory HytaleModUpdateChange.fromJson(Map<String, dynamic> json) =>
      HytaleModUpdateChange(
        name: _string(json['name']),
        source: _string(json['source']),
        projectId: _string(json['projectId']),
        fromFileId: _string(json['fromFileId']),
        toFileId: _string(json['toFileId']),
        fileName: _string(json['fileName']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'source': source,
        'projectId': projectId,
        'fromFileId': fromFileId,
        'toFileId': toFileId,
        'fileName': fileName,
      };
}

class HytaleModUpdatePlan {
  const HytaleModUpdatePlan({
    this.instanceId = '',
    this.instanceName = '',
    this.gameVersion = '',
    this.selections = const [],
    this.changes = const [],
    this.warnings = const [],
  });
  final String instanceId;
  final String instanceName;
  final String gameVersion;
  final List<HytaleModSelection> selections;
  final List<HytaleModUpdateChange> changes;
  final List<String> warnings;

  factory HytaleModUpdatePlan.fromJson(Map<String, dynamic> json) =>
      HytaleModUpdatePlan(
        instanceId: _string(json['instanceId']),
        instanceName: _string(json['instanceName']),
        gameVersion: _string(json['gameVersion']),
        selections: _list(json['selections'], (item) => HytaleModSelection.fromJson(_object(item))),
        changes: _list(json['changes'], (item) => HytaleModUpdateChange.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'instanceName': instanceName,
        'gameVersion': gameVersion,
        'selections': [for (final item in selections) item.toJson()],
        'changes': [for (final item in changes) item.toJson()],
        'warnings': warnings,
      };
}

class HytalePackageExportView {
  const HytalePackageExportView({
    this.kind = '',
    this.format = '',
    this.destination = '',
    this.files = 0,
    this.bytes = 0,
  });
  final String kind;
  final String format;
  final String destination;
  final int files;
  final int bytes;

  factory HytalePackageExportView.fromJson(Map<String, dynamic> json) =>
      HytalePackageExportView(
        kind: _string(json['kind']),
        format: _string(json['format']),
        destination: _string(json['destination']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'format': format,
        'destination': destination,
        'files': files,
        'bytes': bytes,
      };
}

class HytalePackageImportView {
  const HytalePackageImportView({
    this.format = '',
    this.kind = '',
    this.registered = false,
    this.instanceId = null,
    this.instanceName = null,
    this.gameDirectory = '',
    this.userDataDirectory = null,
    this.clientInstalled = false,
    this.files = 0,
    this.next = '',
  });
  final String format;
  final String kind;
  final bool registered;
  final String? instanceId;
  final String? instanceName;
  final String gameDirectory;
  final String? userDataDirectory;
  final bool clientInstalled;
  final int files;
  final String next;

  factory HytalePackageImportView.fromJson(Map<String, dynamic> json) =>
      HytalePackageImportView(
        format: _string(json['format']),
        kind: _string(json['kind']),
        registered: _bool(json['registered']),
        instanceId: _stringOrNull(json['instanceId']),
        instanceName: _stringOrNull(json['instanceName']),
        gameDirectory: _string(json['gameDirectory']),
        userDataDirectory: _stringOrNull(json['userDataDirectory']),
        clientInstalled: _bool(json['clientInstalled']),
        files: _int(json['files']),
        next: _string(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'format': format,
        'kind': kind,
        'registered': registered,
        'instanceId': instanceId,
        'instanceName': instanceName,
        'gameDirectory': gameDirectory,
        'userDataDirectory': userDataDirectory,
        'clientInstalled': clientInstalled,
        'files': files,
        'next': next,
      };
}

class HytalePlayView {
  const HytalePlayView({
    this.instanceId = '',
    this.profileId = '',
    this.preview = false,
    this.started = false,
    this.exitCode = null,
    this.launch = '',
    this.online = false,
    this.accountId = null,
    this.sessionId = null,
    this.detached = false,
  });
  final String instanceId;
  final String profileId;
  final bool preview;
  final bool started;
  final int? exitCode;
  final String launch;
  final bool online;
  final String? accountId;
  final String? sessionId;
  final bool detached;

  factory HytalePlayView.fromJson(Map<String, dynamic> json) =>
      HytalePlayView(
        instanceId: _string(json['instanceId']),
        profileId: _string(json['profileId']),
        preview: _bool(json['preview']),
        started: _bool(json['started']),
        exitCode: _intOrNull(json['exitCode']),
        launch: _string(json['launch']),
        online: _bool(json['online']),
        accountId: _stringOrNull(json['accountId']),
        sessionId: _stringOrNull(json['sessionId']),
        detached: _bool(json['detached']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'profileId': profileId,
        'preview': preview,
        'started': started,
        'exitCode': exitCode,
        'launch': launch,
        'online': online,
        'accountId': accountId,
        'sessionId': sessionId,
        'detached': detached,
      };
}

class HytaleProfileDeleteView {
  const HytaleProfileDeleteView({
    this.profileId = '',
  });
  final String profileId;

  factory HytaleProfileDeleteView.fromJson(Map<String, dynamic> json) =>
      HytaleProfileDeleteView(
        profileId: _string(json['profileId']),
      );

  Map<String, dynamic> toJson() => {
        'profileId': profileId,
      };
}

class HytaleProfileList {
  const HytaleProfileList({
    this.profiles = const [],
  });
  final List<HytaleProfileView> profiles;

  factory HytaleProfileList.fromJson(Map<String, dynamic> json) =>
      HytaleProfileList(
        profiles: _list(json['profiles'], (item) => HytaleProfileView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'profiles': [for (final item in profiles) item.toJson()],
      };
}

class HytaleProfileView {
  const HytaleProfileView({
    this.id = '',
    this.name = '',
    this.uuid = '',
    this.selected = false,
    this.createdAt = '',
  });
  final String id;
  final String name;
  final String uuid;
  final bool selected;
  final String createdAt;

  factory HytaleProfileView.fromJson(Map<String, dynamic> json) =>
      HytaleProfileView(
        id: _string(json['id']),
        name: _string(json['name']),
        uuid: _string(json['uuid']),
        selected: _bool(json['selected']),
        createdAt: _string(json['createdAt']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'uuid': uuid,
        'selected': selected,
        'createdAt': createdAt,
      };
}

class HytaleRuntimeView {
  const HytaleRuntimeView({
    this.version = '',
    this.javaExecutable = '',
    this.os = '',
    this.arch = '',
    this.installed = false,
  });
  final String version;
  final String javaExecutable;
  final String os;
  final String arch;
  final bool installed;

  factory HytaleRuntimeView.fromJson(Map<String, dynamic> json) =>
      HytaleRuntimeView(
        version: _string(json['version']),
        javaExecutable: _string(json['javaExecutable']),
        os: _string(json['os']),
        arch: _string(json['arch']),
        installed: _bool(json['installed']),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'javaExecutable': javaExecutable,
        'os': os,
        'arch': arch,
        'installed': installed,
      };
}

class HytaleSetupView {
  const HytaleSetupView({
    this.instanceId = '',
    this.profileId = '',
    this.gameDirectory = '',
    this.userDataDirectory = '',
    this.javaExecutable = null,
    this.next = '',
  });
  final String instanceId;
  final String profileId;
  final String gameDirectory;
  final String userDataDirectory;
  final String? javaExecutable;
  final String next;

  factory HytaleSetupView.fromJson(Map<String, dynamic> json) =>
      HytaleSetupView(
        instanceId: _string(json['instanceId']),
        profileId: _string(json['profileId']),
        gameDirectory: _string(json['gameDirectory']),
        userDataDirectory: _string(json['userDataDirectory']),
        javaExecutable: _stringOrNull(json['javaExecutable']),
        next: _string(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'profileId': profileId,
        'gameDirectory': gameDirectory,
        'userDataDirectory': userDataDirectory,
        'javaExecutable': javaExecutable,
        'next': next,
      };
}

class HytaleStatusView {
  const HytaleStatusView({
    required this.discovery,
    this.instances = const [],
    this.profiles = const [],
    this.selectedInstanceId = null,
    this.selectedProfileId = null,
    this.clientExecutable = null,
    this.clientInstalled = false,
    this.javaExecutable = null,
    this.javaFound = false,
    this.running = false,
    this.next = '',
  });
  final HytaleDiscoveryView discovery;
  final List<HytaleInstanceView> instances;
  final List<HytaleProfileView> profiles;
  final String? selectedInstanceId;
  final String? selectedProfileId;
  final String? clientExecutable;
  final bool clientInstalled;
  final String? javaExecutable;
  final bool javaFound;
  final bool running;
  final String next;

  factory HytaleStatusView.fromJson(Map<String, dynamic> json) =>
      HytaleStatusView(
        discovery: HytaleDiscoveryView.fromJson(_object(json['discovery'])),
        instances: _list(json['instances'], (item) => HytaleInstanceView.fromJson(_object(item))),
        profiles: _list(json['profiles'], (item) => HytaleProfileView.fromJson(_object(item))),
        selectedInstanceId: _stringOrNull(json['selectedInstanceId']),
        selectedProfileId: _stringOrNull(json['selectedProfileId']),
        clientExecutable: _stringOrNull(json['clientExecutable']),
        clientInstalled: _bool(json['clientInstalled']),
        javaExecutable: _stringOrNull(json['javaExecutable']),
        javaFound: _bool(json['javaFound']),
        running: _bool(json['running']),
        next: _string(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'discovery': discovery.toJson(),
        'instances': [for (final item in instances) item.toJson()],
        'profiles': [for (final item in profiles) item.toJson()],
        'selectedInstanceId': selectedInstanceId,
        'selectedProfileId': selectedProfileId,
        'clientExecutable': clientExecutable,
        'clientInstalled': clientInstalled,
        'javaExecutable': javaExecutable,
        'javaFound': javaFound,
        'running': running,
        'next': next,
      };
}

class HytaleWorldDeleteView {
  const HytaleWorldDeleteView({
    this.instanceId = '',
    this.name = '',
    this.path = '',
    this.sizeBytes = null,
    this.deleted = false,
  });
  final String instanceId;
  final String name;
  final String path;
  final int? sizeBytes;
  final bool deleted;

  factory HytaleWorldDeleteView.fromJson(Map<String, dynamic> json) =>
      HytaleWorldDeleteView(
        instanceId: _string(json['instanceId']),
        name: _string(json['name']),
        path: _string(json['path']),
        sizeBytes: _intOrNull(json['sizeBytes']),
        deleted: _bool(json['deleted']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'name': name,
        'path': path,
        'sizeBytes': sizeBytes,
        'deleted': deleted,
      };
}

class HytaleWorldInfo {
  const HytaleWorldInfo({
    this.name = '',
    this.path = '',
    this.lastWrite = null,
    this.previewPath = null,
    this.sizeBytes = null,
  });
  final String name;
  final String path;
  final String? lastWrite;
  final String? previewPath;
  final int? sizeBytes;

  factory HytaleWorldInfo.fromJson(Map<String, dynamic> json) =>
      HytaleWorldInfo(
        name: _string(json['name']),
        path: _string(json['path']),
        lastWrite: _stringOrNull(json['lastWrite']),
        previewPath: _stringOrNull(json['previewPath']),
        sizeBytes: _intOrNull(json['sizeBytes']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'path': path,
        'lastWrite': lastWrite,
        'previewPath': previewPath,
        'sizeBytes': sizeBytes,
      };
}

class HytaleWorldList {
  const HytaleWorldList({
    this.instanceId = '',
    this.worlds = const [],
  });
  final String instanceId;
  final List<HytaleWorldInfo> worlds;

  factory HytaleWorldList.fromJson(Map<String, dynamic> json) =>
      HytaleWorldList(
        instanceId: _string(json['instanceId']),
        worlds: _list(json['worlds'], (item) => HytaleWorldInfo.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'worlds': [for (final item in worlds) item.toJson()],
      };
}

class HytaleWorldView {
  const HytaleWorldView({
    this.instanceId = '',
    this.name = '',
    this.path = '',
    this.lastWrite = null,
    this.sizeBytes = null,
    this.previewPath = null,
  });
  final String instanceId;
  final String name;
  final String path;
  final String? lastWrite;
  final int? sizeBytes;
  final String? previewPath;

  factory HytaleWorldView.fromJson(Map<String, dynamic> json) =>
      HytaleWorldView(
        instanceId: _string(json['instanceId']),
        name: _string(json['name']),
        path: _string(json['path']),
        lastWrite: _stringOrNull(json['lastWrite']),
        sizeBytes: _intOrNull(json['sizeBytes']),
        previewPath: _stringOrNull(json['previewPath']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'name': name,
        'path': path,
        'lastWrite': lastWrite,
        'sizeBytes': sizeBytes,
        'previewPath': previewPath,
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

class InstallPlanStage {
  const InstallPlanStage({
    this.index = 0,
    this.name = '',
    this.steps = 0,
    this.bytes = 0,
    this.irreversible = false,
    this.consent = '',
    this.refusalCodes = const [],
  });
  final int index;
  final String name;
  final int steps;
  final int bytes;
  final bool irreversible;
  final String consent;
  final List<String> refusalCodes;

  factory InstallPlanStage.fromJson(Map<String, dynamic> json) =>
      InstallPlanStage(
        index: _int(json['index']),
        name: _string(json['name']),
        steps: _int(json['steps']),
        bytes: _int(json['bytes']),
        irreversible: _bool(json['irreversible']),
        consent: _string(json['consent']),
        refusalCodes: _list(json['refusalCodes'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'index': index,
        'name': name,
        'steps': steps,
        'bytes': bytes,
        'irreversible': irreversible,
        'consent': consent,
        'refusalCodes': refusalCodes,
      };
}

class InstallSource {
  const InstallSource({
    this.kind = '',
    this.prefix = '',
    this.purpose = '',
  });
  final String kind;
  final String prefix;
  final String purpose;

  factory InstallSource.fromJson(Map<String, dynamic> json) =>
      InstallSource(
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
    this.providers = null,
  });
  final List<LauncherAccountView> accounts;
  final String? selectedAccountId;
  final List<LauncherAccountProvider>? providers;

  factory LauncherAccountList.fromJson(Map<String, dynamic> json) =>
      LauncherAccountList(
        accounts: _list(json['accounts'], (item) => LauncherAccountView.fromJson(_object(item))),
        selectedAccountId: _stringOrNull(json['selectedAccountId']),
        providers: json['providers'] == null ? null : _list(json['providers'], (item) => LauncherAccountProvider.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'accounts': [for (final item in accounts) item.toJson()],
        'selectedAccountId': selectedAccountId,
        'providers': [for (final item in providers ?? const []) item.toJson()],
      };
}

class LauncherAccountProvider {
  const LauncherAccountProvider({
    this.id = '',
    this.displayName = '',
  });
  final String id;
  final String displayName;

  factory LauncherAccountProvider.fromJson(Map<String, dynamic> json) =>
      LauncherAccountProvider(
        id: _string(json['id']),
        displayName: _string(json['displayName']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'displayName': displayName,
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

class LauncherContentPackGenerationList {
  const LauncherContentPackGenerationList({
    this.generations = const [],
  });
  final List<ContentPackGeneration> generations;

  factory LauncherContentPackGenerationList.fromJson(Map<String, dynamic> json) =>
      LauncherContentPackGenerationList(
        generations: _list(json['generations'], (item) => ContentPackGeneration.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'generations': [for (final item in generations) item.toJson()],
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

class LauncherFailureView {
  const LauncherFailureView({
    this.step = '',
    this.code = '',
  });
  final String step;
  final String code;

  factory LauncherFailureView.fromJson(Map<String, dynamic> json) =>
      LauncherFailureView(
        step: _string(json['step']),
        code: _string(json['code']),
      );

  Map<String, dynamic> toJson() => {
        'step': step,
        'code': code,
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
    this.activity = null,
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
  final LauncherInstanceActivity? activity;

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
        activity: json['activity'] == null ? null : LauncherInstanceActivity.fromJson(_object(json['activity'])),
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
        'activity': activity?.toJson(),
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
    this.owningStore = null,
    this.source = null,
    this.kind = null,
    this.externalIdentity = null,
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
  final String? owningStore;
  final String? source;
  final String? kind;
  final GameExternalIdentity? externalIdentity;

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
        owningStore: _stringOrNull(json['owningStore']),
        source: _stringOrNull(json['source']),
        kind: _stringOrNull(json['kind']),
        externalIdentity: json['externalIdentity'] == null ? null : GameExternalIdentity.fromJson(_object(json['externalIdentity'])),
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
        'owningStore': owningStore,
        'source': source,
        'kind': kind,
        'externalIdentity': externalIdentity?.toJson(),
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

class LauncherInstallPlanView {
  const LauncherInstallPlanView({
    this.instanceId = '',
    this.stageCount = 0,
    this.payloadBytes = 0,
    this.networkBytes = 0,
    this.sources = const [],
    this.stages = const [],
  });
  final String instanceId;
  final int stageCount;
  final int payloadBytes;
  final int networkBytes;
  final List<LauncherSourceView> sources;
  final List<LauncherPlanStageView> stages;

  factory LauncherInstallPlanView.fromJson(Map<String, dynamic> json) =>
      LauncherInstallPlanView(
        instanceId: _string(json['instanceId']),
        stageCount: _int(json['stageCount']),
        payloadBytes: _int(json['payloadBytes']),
        networkBytes: _int(json['networkBytes']),
        sources: _list(json['sources'], (item) => LauncherSourceView.fromJson(_object(item))),
        stages: _list(json['stages'], (item) => LauncherPlanStageView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'stageCount': stageCount,
        'payloadBytes': payloadBytes,
        'networkBytes': networkBytes,
        'sources': [for (final item in sources) item.toJson()],
        'stages': [for (final item in stages) item.toJson()],
      };
}

class LauncherInstallResult {
  const LauncherInstallResult({
    this.operationId = '',
    this.status = '',
    this.instanceId = '',
    this.outcome = '',
    this.applied = 0,
    this.skipped = 0,
    this.succeeded = false,
    this.failed = const [],
    this.declinedStages = const [],
    this.recovered = const [],
    this.unconsentedSources = const [],
  });
  final String operationId;
  final String status;
  final String instanceId;
  final String outcome;
  final int applied;
  final int skipped;
  final bool succeeded;
  final List<LauncherFailureView> failed;
  final List<int> declinedStages;
  final List<LauncherRecoveryView> recovered;
  final List<String> unconsentedSources;

  factory LauncherInstallResult.fromJson(Map<String, dynamic> json) =>
      LauncherInstallResult(
        operationId: _string(json['operationId']),
        status: _string(json['status']),
        instanceId: _string(json['instanceId']),
        outcome: _string(json['outcome']),
        applied: _int(json['applied']),
        skipped: _int(json['skipped']),
        succeeded: _bool(json['succeeded']),
        failed: _list(json['failed'], (item) => LauncherFailureView.fromJson(_object(item))),
        declinedStages: _list(json['declinedStages'], (item) => _int(item)),
        recovered: _list(json['recovered'], (item) => LauncherRecoveryView.fromJson(_object(item))),
        unconsentedSources: _list(json['unconsentedSources'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'operationId': operationId,
        'status': status,
        'instanceId': instanceId,
        'outcome': outcome,
        'applied': applied,
        'skipped': skipped,
        'succeeded': succeeded,
        'failed': [for (final item in failed) item.toJson()],
        'declinedStages': declinedStages,
        'recovered': [for (final item in recovered) item.toJson()],
        'unconsentedSources': unconsentedSources,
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

class LauncherInstanceList {
  const LauncherInstanceList({
    this.instances = const [],
    this.selectedInstanceId = null,
  });
  final List<LauncherInstanceView> instances;
  final String? selectedInstanceId;

  factory LauncherInstanceList.fromJson(Map<String, dynamic> json) =>
      LauncherInstanceList(
        instances: _list(json['instances'], (item) => LauncherInstanceView.fromJson(_object(item))),
        selectedInstanceId: _stringOrNull(json['selectedInstanceId']),
      );

  Map<String, dynamic> toJson() => {
        'instances': [for (final item in instances) item.toJson()],
        'selectedInstanceId': selectedInstanceId,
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

class LauncherJavaRuntimeList {
  const LauncherJavaRuntimeList({
    this.runtimes = const [],
  });
  final List<LauncherJavaRuntimeView> runtimes;

  factory LauncherJavaRuntimeList.fromJson(Map<String, dynamic> json) =>
      LauncherJavaRuntimeList(
        runtimes: _list(json['runtimes'], (item) => LauncherJavaRuntimeView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'runtimes': [for (final item in runtimes) item.toJson()],
      };
}

class LauncherJavaRuntimeView {
  const LauncherJavaRuntimeView({
    this.instanceId = '',
    this.mode = '',
    this.executable = null,
    this.requiredMajor = null,
    this.error = null,
  });
  final String instanceId;
  final String mode;
  final String? executable;
  final int? requiredMajor;
  final String? error;

  factory LauncherJavaRuntimeView.fromJson(Map<String, dynamic> json) =>
      LauncherJavaRuntimeView(
        instanceId: _string(json['instanceId']),
        mode: _string(json['mode']),
        executable: _stringOrNull(json['executable']),
        requiredMajor: _intOrNull(json['requiredMajor']),
        error: _stringOrNull(json['error']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'mode': mode,
        'executable': executable,
        'requiredMajor': requiredMajor,
        'error': error,
      };
}

class LauncherLaunchResult {
  const LauncherLaunchResult({
    this.operationId = '',
    this.status = '',
    this.instanceId = '',
    this.accountId = '',
    this.approved = false,
    this.started = false,
    this.successful = false,
    this.consent = '',
    this.refusal = null,
    this.exitCode = null,
    this.error = null,
    this.diagnostics = null,
    this.caveat = null,
    this.recovered = const [],
  });
  final String operationId;
  final String status;
  final String instanceId;
  final String accountId;
  final bool approved;
  final bool started;
  final bool successful;
  final String consent;
  final String? refusal;
  final int? exitCode;
  final String? error;
  final String? diagnostics;
  final String? caveat;
  final List<String> recovered;

  factory LauncherLaunchResult.fromJson(Map<String, dynamic> json) =>
      LauncherLaunchResult(
        operationId: _string(json['operationId']),
        status: _string(json['status']),
        instanceId: _string(json['instanceId']),
        accountId: _string(json['accountId']),
        approved: _bool(json['approved']),
        started: _bool(json['started']),
        successful: _bool(json['successful']),
        consent: _string(json['consent']),
        refusal: _stringOrNull(json['refusal']),
        exitCode: _intOrNull(json['exitCode']),
        error: _stringOrNull(json['error']),
        diagnostics: _stringOrNull(json['diagnostics']),
        caveat: _stringOrNull(json['caveat']),
        recovered: _list(json['recovered'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'operationId': operationId,
        'status': status,
        'instanceId': instanceId,
        'accountId': accountId,
        'approved': approved,
        'started': started,
        'successful': successful,
        'consent': consent,
        'refusal': refusal,
        'exitCode': exitCode,
        'error': error,
        'diagnostics': diagnostics,
        'caveat': caveat,
        'recovered': recovered,
      };
}

class LauncherLoaderView {
  const LauncherLoaderView({
    this.uid = '',
    this.name = '',
    this.version = '',
  });
  final String uid;
  final String name;
  final String version;

  factory LauncherLoaderView.fromJson(Map<String, dynamic> json) =>
      LauncherLoaderView(
        uid: _string(json['uid']),
        name: _string(json['name']),
        version: _string(json['version']),
      );

  Map<String, dynamic> toJson() => {
        'uid': uid,
        'name': name,
        'version': version,
      };
}

class LauncherModHit {
  const LauncherModHit({
    this.provider = '',
    this.projectId = '',
    this.title = '',
    this.summary = null,
  });
  final String provider;
  final String projectId;
  final String title;
  final String? summary;

  factory LauncherModHit.fromJson(Map<String, dynamic> json) =>
      LauncherModHit(
        provider: _string(json['provider']),
        projectId: _string(json['projectId']),
        title: _string(json['title']),
        summary: _stringOrNull(json['summary']),
      );

  Map<String, dynamic> toJson() => {
        'provider': provider,
        'projectId': projectId,
        'title': title,
        'summary': summary,
      };
}

class LauncherModList {
  const LauncherModList({
    this.instanceId = '',
    this.mods = const [],
  });
  final String instanceId;
  final List<LauncherModView> mods;

  factory LauncherModList.fromJson(Map<String, dynamic> json) =>
      LauncherModList(
        instanceId: _string(json['instanceId']),
        mods: _list(json['mods'], (item) => LauncherModView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'mods': [for (final item in mods) item.toJson()],
      };
}

class LauncherModSearchResult {
  const LauncherModSearchResult({
    this.instanceId = '',
    this.query = '',
    this.mods = const [],
  });
  final String instanceId;
  final String query;
  final List<LauncherModHit> mods;

  factory LauncherModSearchResult.fromJson(Map<String, dynamic> json) =>
      LauncherModSearchResult(
        instanceId: _string(json['instanceId']),
        query: _string(json['query']),
        mods: _list(json['mods'], (item) => LauncherModHit.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'query': query,
        'mods': [for (final item in mods) item.toJson()],
      };
}

class LauncherModView {
  const LauncherModView({
    this.provider = '',
    this.projectId = '',
    this.enabled = false,
    this.version = null,
  });
  final String provider;
  final String projectId;
  final bool enabled;
  final String? version;

  factory LauncherModView.fromJson(Map<String, dynamic> json) =>
      LauncherModView(
        provider: _string(json['provider']),
        projectId: _string(json['projectId']),
        enabled: _bool(json['enabled']),
        version: _stringOrNull(json['version']),
      );

  Map<String, dynamic> toJson() => {
        'provider': provider,
        'projectId': projectId,
        'enabled': enabled,
        'version': version,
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

class LauncherPackExportView {
  const LauncherPackExportView({
    this.instanceId = '',
    this.file = '',
    this.format = '',
    this.generation = '',
    this.downloads = 0,
    this.overrides = 0,
  });
  final String instanceId;
  final String file;
  final String format;
  final String generation;
  final int downloads;
  final int overrides;

  factory LauncherPackExportView.fromJson(Map<String, dynamic> json) =>
      LauncherPackExportView(
        instanceId: _string(json['instanceId']),
        file: _string(json['file']),
        format: _string(json['format']),
        generation: _string(json['generation']),
        downloads: _int(json['downloads']),
        overrides: _int(json['overrides']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'file': file,
        'format': format,
        'generation': generation,
        'downloads': downloads,
        'overrides': overrides,
      };
}

class LauncherPackImportView {
  const LauncherPackImportView({
    this.instanceId = '',
    this.operationId = '',
    this.status = '',
    this.outcome = '',
    this.applied = 0,
    this.skipped = 0,
    this.succeeded = false,
    this.failed = const [],
  });
  final String instanceId;
  final String operationId;
  final String status;
  final String outcome;
  final int applied;
  final int skipped;
  final bool succeeded;
  final List<LauncherFailureView> failed;

  factory LauncherPackImportView.fromJson(Map<String, dynamic> json) =>
      LauncherPackImportView(
        instanceId: _string(json['instanceId']),
        operationId: _string(json['operationId']),
        status: _string(json['status']),
        outcome: _string(json['outcome']),
        applied: _int(json['applied']),
        skipped: _int(json['skipped']),
        succeeded: _bool(json['succeeded']),
        failed: _list(json['failed'], (item) => LauncherFailureView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'operationId': operationId,
        'status': status,
        'outcome': outcome,
        'applied': applied,
        'skipped': skipped,
        'succeeded': succeeded,
        'failed': [for (final item in failed) item.toJson()],
      };
}

class LauncherPackView {
  const LauncherPackView({
    this.format = '',
    this.name = '',
    this.version = '',
    this.components = const [],
    this.downloads = 0,
    this.overrides = 0,
    this.conflicts = const [],
  });
  final String format;
  final String name;
  final String version;
  final List<String> components;
  final int downloads;
  final int overrides;
  final List<String> conflicts;

  factory LauncherPackView.fromJson(Map<String, dynamic> json) =>
      LauncherPackView(
        format: _string(json['format']),
        name: _string(json['name']),
        version: _string(json['version']),
        components: _list(json['components'], (item) => _string(item)),
        downloads: _int(json['downloads']),
        overrides: _int(json['overrides']),
        conflicts: _list(json['conflicts'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'format': format,
        'name': name,
        'version': version,
        'components': components,
        'downloads': downloads,
        'overrides': overrides,
        'conflicts': conflicts,
      };
}

class LauncherPlanStageView {
  const LauncherPlanStageView({
    this.stage = 0,
    this.steps = 0,
    this.payloadBytes = 0,
    this.irreversible = false,
    this.consent = '',
    this.refusalCodes = const [],
  });
  final int stage;
  final int steps;
  final int payloadBytes;
  final bool irreversible;
  final String consent;
  final List<String> refusalCodes;

  factory LauncherPlanStageView.fromJson(Map<String, dynamic> json) =>
      LauncherPlanStageView(
        stage: _int(json['stage']),
        steps: _int(json['steps']),
        payloadBytes: _int(json['payloadBytes']),
        irreversible: _bool(json['irreversible']),
        consent: _string(json['consent']),
        refusalCodes: _list(json['refusalCodes'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'stage': stage,
        'steps': steps,
        'payloadBytes': payloadBytes,
        'irreversible': irreversible,
        'consent': consent,
        'refusalCodes': refusalCodes,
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

class LauncherPlayView {
  const LauncherPlayView({
    this.accountId = '',
    this.username = '',
    this.provider = '',
    this.instanceId = '',
    this.gameVersion = '',
    this.loader = null,
    this.install = '',
    this.launch = '',
    this.launchResult = null,
    this.next = null,
  });
  final String accountId;
  final String username;
  final String provider;
  final String instanceId;
  final String gameVersion;
  final LauncherLoaderView? loader;
  final String install;
  final String launch;
  final LauncherLaunchResult? launchResult;
  final String? next;

  factory LauncherPlayView.fromJson(Map<String, dynamic> json) =>
      LauncherPlayView(
        accountId: _string(json['accountId']),
        username: _string(json['username']),
        provider: _string(json['provider']),
        instanceId: _string(json['instanceId']),
        gameVersion: _string(json['gameVersion']),
        loader: json['loader'] == null ? null : LauncherLoaderView.fromJson(_object(json['loader'])),
        install: _string(json['install']),
        launch: _string(json['launch']),
        launchResult: json['launchResult'] == null ? null : LauncherLaunchResult.fromJson(_object(json['launchResult'])),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'accountId': accountId,
        'username': username,
        'provider': provider,
        'instanceId': instanceId,
        'gameVersion': gameVersion,
        'loader': loader?.toJson(),
        'install': install,
        'launch': launch,
        'launchResult': launchResult?.toJson(),
        'next': next,
      };
}

class LauncherRecoveryView {
  const LauncherRecoveryView({
    this.step = '',
    this.caseValue = '',
    this.targets = const [],
  });
  final String step;
  final String caseValue;
  final List<String> targets;

  factory LauncherRecoveryView.fromJson(Map<String, dynamic> json) =>
      LauncherRecoveryView(
        step: _string(json['step']),
        caseValue: _string(json['case']),
        targets: _list(json['targets'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'step': step,
        'case': caseValue,
        'targets': targets,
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
    this.canJoin = false,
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
  final bool canJoin;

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
        canJoin: _bool(json['canJoin']),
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
        'canJoin': canJoin,
      };
}

class LauncherServerJoin {
  const LauncherServerJoin({
    this.gameId = '',
    this.serverId = '',
    this.subjectKind = '',
    this.subjectId = '',
    required this.command,
    this.summary = null,
  });
  final String gameId;
  final String serverId;
  final String subjectKind;
  final String subjectId;
  final LauncherNextCommand command;
  final String? summary;

  factory LauncherServerJoin.fromJson(Map<String, dynamic> json) =>
      LauncherServerJoin(
        gameId: _string(json['gameId']),
        serverId: _string(json['serverId']),
        subjectKind: _string(json['subjectKind']),
        subjectId: _string(json['subjectId']),
        command: LauncherNextCommand.fromJson(_object(json['command'])),
        summary: _stringOrNull(json['summary']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'serverId': serverId,
        'subjectKind': subjectKind,
        'subjectId': subjectId,
        'command': command.toJson(),
        'summary': summary,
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

class LauncherSnapshotDeleteView {
  const LauncherSnapshotDeleteView({
    this.instanceId = '',
    this.snapshotId = '',
    this.deleted = false,
  });
  final String instanceId;
  final String snapshotId;
  final bool deleted;

  factory LauncherSnapshotDeleteView.fromJson(Map<String, dynamic> json) =>
      LauncherSnapshotDeleteView(
        instanceId: _string(json['instanceId']),
        snapshotId: _string(json['snapshotId']),
        deleted: _bool(json['deleted']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'snapshotId': snapshotId,
        'deleted': deleted,
      };
}

class LauncherSnapshotList {
  const LauncherSnapshotList({
    this.instanceId = '',
    this.snapshots = const [],
  });
  final String instanceId;
  final List<LauncherSnapshotView> snapshots;

  factory LauncherSnapshotList.fromJson(Map<String, dynamic> json) =>
      LauncherSnapshotList(
        instanceId: _string(json['instanceId']),
        snapshots: _list(json['snapshots'], (item) => LauncherSnapshotView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'snapshots': [for (final item in snapshots) item.toJson()],
      };
}

class LauncherSnapshotRestoreView {
  const LauncherSnapshotRestoreView({
    this.instanceId = '',
    this.snapshotId = '',
    this.files = 0,
    this.safetySnapshot = '',
  });
  final String instanceId;
  final String snapshotId;
  final int files;
  final String safetySnapshot;

  factory LauncherSnapshotRestoreView.fromJson(Map<String, dynamic> json) =>
      LauncherSnapshotRestoreView(
        instanceId: _string(json['instanceId']),
        snapshotId: _string(json['snapshotId']),
        files: _int(json['files']),
        safetySnapshot: _string(json['safetySnapshot']),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'snapshotId': snapshotId,
        'files': files,
        'safetySnapshot': safetySnapshot,
      };
}

class LauncherSnapshotView {
  const LauncherSnapshotView({
    this.snapshotId = '',
    this.instanceId = '',
    this.createdUtc = '',
    this.files = 0,
    this.bytes = 0,
    this.label = null,
    this.automatic = false,
  });
  final String snapshotId;
  final String instanceId;
  final String createdUtc;
  final int files;
  final int bytes;
  final String? label;
  final bool automatic;

  factory LauncherSnapshotView.fromJson(Map<String, dynamic> json) =>
      LauncherSnapshotView(
        snapshotId: _string(json['snapshotId']),
        instanceId: _string(json['instanceId']),
        createdUtc: _string(json['createdUtc']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
        label: _stringOrNull(json['label']),
        automatic: _bool(json['automatic']),
      );

  Map<String, dynamic> toJson() => {
        'snapshotId': snapshotId,
        'instanceId': instanceId,
        'createdUtc': createdUtc,
        'files': files,
        'bytes': bytes,
        'label': label,
        'automatic': automatic,
      };
}

class LauncherSourceView {
  const LauncherSourceView({
    this.kind = '',
    this.prefix = '',
    this.purpose = '',
  });
  final String kind;
  final String prefix;
  final String purpose;

  factory LauncherSourceView.fromJson(Map<String, dynamic> json) =>
      LauncherSourceView(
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

class LauncherStoreCollectionView {
  const LauncherStoreCollectionView({
    this.confirmed = false,
    this.reachable = 0,
    this.collectable = 0,
    this.reclaimableBytes = 0,
    this.collected = 0,
    this.reclaimedBytes = 0,
    this.nothingToCollect = false,
  });
  final bool confirmed;
  final int reachable;
  final int collectable;
  final int reclaimableBytes;
  final int collected;
  final int reclaimedBytes;
  final bool nothingToCollect;

  factory LauncherStoreCollectionView.fromJson(Map<String, dynamic> json) =>
      LauncherStoreCollectionView(
        confirmed: _bool(json['confirmed']),
        reachable: _int(json['reachable']),
        collectable: _int(json['collectable']),
        reclaimableBytes: _int(json['reclaimableBytes']),
        collected: _int(json['collected']),
        reclaimedBytes: _int(json['reclaimedBytes']),
        nothingToCollect: _bool(json['nothingToCollect']),
      );

  Map<String, dynamic> toJson() => {
        'confirmed': confirmed,
        'reachable': reachable,
        'collectable': collectable,
        'reclaimableBytes': reclaimableBytes,
        'collected': collected,
        'reclaimedBytes': reclaimedBytes,
        'nothingToCollect': nothingToCollect,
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

class LauncherVersionList {
  const LauncherVersionList({
    this.versions = const [],
  });
  final List<LauncherVersionView> versions;

  factory LauncherVersionList.fromJson(Map<String, dynamic> json) =>
      LauncherVersionList(
        versions: _list(json['versions'], (item) => LauncherVersionView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'versions': [for (final item in versions) item.toJson()],
      };
}

class LauncherVersionView {
  const LauncherVersionView({
    this.version = '',
    this.name = null,
    this.releaseType = null,
    this.releaseTime = null,
    this.recommended = false,
    this.supported = false,
  });
  final String version;
  final String? name;
  final String? releaseType;
  final String? releaseTime;
  final bool recommended;
  final bool supported;

  factory LauncherVersionView.fromJson(Map<String, dynamic> json) =>
      LauncherVersionView(
        version: _string(json['version']),
        name: _stringOrNull(json['name']),
        releaseType: _stringOrNull(json['releaseType']),
        releaseTime: _stringOrNull(json['releaseTime']),
        recommended: _bool(json['recommended']),
        supported: _bool(json['supported']),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'name': name,
        'releaseType': releaseType,
        'releaseTime': releaseTime,
        'recommended': recommended,
        'supported': supported,
      };
}

class LibraryArtworkEntry {
  const LibraryArtworkEntry({
    this.id = '',
    this.role = '',
    this.source = null,
    this.cachedPath = null,
    this.status = '',
    this.detail = null,
  });
  final String id;
  final String role;
  final String? source;
  final String? cachedPath;
  final String status;
  final String? detail;

  factory LibraryArtworkEntry.fromJson(Map<String, dynamic> json) =>
      LibraryArtworkEntry(
        id: _string(json['id']),
        role: _string(json['role']),
        source: _stringOrNull(json['source']),
        cachedPath: _stringOrNull(json['cachedPath']),
        status: _string(json['status']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'role': role,
        'source': source,
        'cachedPath': cachedPath,
        'status': status,
        'detail': detail,
      };
}

class LibraryArtworkResult {
  const LibraryArtworkResult({
    this.action = '',
    this.preview = false,
    this.total = 0,
    this.cached = 0,
    this.skipped = 0,
    this.entries = const [],
    this.detail = null,
  });
  final String action;
  final bool preview;
  final int total;
  final int cached;
  final int skipped;
  final List<LibraryArtworkEntry> entries;
  final String? detail;

  factory LibraryArtworkResult.fromJson(Map<String, dynamic> json) =>
      LibraryArtworkResult(
        action: _string(json['action']),
        preview: _bool(json['preview']),
        total: _int(json['total']),
        cached: _int(json['cached']),
        skipped: _int(json['skipped']),
        entries: _list(json['entries'], (item) => LibraryArtworkEntry.fromJson(_object(item))),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'action': action,
        'preview': preview,
        'total': total,
        'cached': cached,
        'skipped': skipped,
        'entries': [for (final item in entries) item.toJson()],
        'detail': detail,
      };
}

class LibraryEntryDetail {
  const LibraryEntryDetail({
    required this.entry,
  });
  final LibraryEntryView entry;

  factory LibraryEntryDetail.fromJson(Map<String, dynamic> json) =>
      LibraryEntryDetail(
        entry: LibraryEntryView.fromJson(_object(json['entry'])),
      );

  Map<String, dynamic> toJson() => {
        'entry': entry.toJson(),
      };
}

class LibraryEntryList {
  const LibraryEntryList({
    this.games = const [],
    this.total = 0,
  });
  final List<LibraryEntryView> games;
  final int total;

  factory LibraryEntryList.fromJson(Map<String, dynamic> json) =>
      LibraryEntryList(
        games: _list(json['games'], (item) => LibraryEntryView.fromJson(_object(item))),
        total: _int(json['total']),
      );

  Map<String, dynamic> toJson() => {
        'games': [for (final item in games) item.toJson()],
        'total': total,
      };
}

class LibraryEntryView {
  const LibraryEntryView({
    this.id = '',
    this.gameId = '',
    this.name = '',
    this.sortName = null,
    this.year = null,
    this.developer = null,
    this.platform = null,
    this.genres = const [],
    this.categories = const [],
    this.tags = const [],
    this.runner = '',
    this.runnerKind = '',
    this.profileCount = 0,
    this.launchCount = 0,
    this.favorite = false,
    this.hidden = false,
    this.ready = false,
    this.summary = '',
    this.lastLaunchedAt = null,
    this.playtimeSeconds = 0,
    this.artworkPath = null,
    this.source = '',
    this.kind = '',
    this.installState = '',
    this.installDetail = null,
    this.targets = const [],
    this.selectedTargetId = null,
    this.steps = const [],
    this.next = null,
    this.instances = const [],
    this.selectedInstanceId = null,
    this.capabilities = const [],
    this.facts = const {},
    this.addedAt = null,
    this.notes = null,
    this.stale = false,
    this.owningStore = null,
    this.externalIdentity = null,
  });
  final String id;
  final String gameId;
  final String name;
  final String? sortName;
  final int? year;
  final String? developer;
  final String? platform;
  final List<String> genres;
  final List<String> categories;
  final List<String> tags;
  final String runner;
  final String runnerKind;
  final int profileCount;
  final int launchCount;
  final bool favorite;
  final bool hidden;
  final bool ready;
  final String summary;
  final String? lastLaunchedAt;
  final int playtimeSeconds;
  final String? artworkPath;
  final String source;
  final String kind;
  final String installState;
  final String? installDetail;
  final List<LibraryTargetView> targets;
  final String? selectedTargetId;
  final List<LibraryStepView> steps;
  final String? next;
  final List<LauncherInstanceView> instances;
  final String? selectedInstanceId;
  final List<String> capabilities;
  final Map<String, String> facts;
  final String? addedAt;
  final String? notes;
  final bool stale;
  final String? owningStore;
  final GameExternalIdentity? externalIdentity;

  factory LibraryEntryView.fromJson(Map<String, dynamic> json) =>
      LibraryEntryView(
        id: _string(json['id']),
        gameId: _string(json['gameId']),
        name: _string(json['name']),
        sortName: _stringOrNull(json['sortName']),
        year: _intOrNull(json['year']),
        developer: _stringOrNull(json['developer']),
        platform: _stringOrNull(json['platform']),
        genres: _list(json['genres'], (item) => _string(item)),
        categories: _list(json['categories'], (item) => _string(item)),
        tags: _list(json['tags'], (item) => _string(item)),
        runner: _string(json['runner']),
        runnerKind: _string(json['runnerKind']),
        profileCount: _int(json['profileCount']),
        launchCount: _int(json['launchCount']),
        favorite: _bool(json['favorite']),
        hidden: _bool(json['hidden']),
        ready: _bool(json['ready']),
        summary: _string(json['summary']),
        lastLaunchedAt: _stringOrNull(json['lastLaunchedAt']),
        playtimeSeconds: _int(json['playtimeSeconds']),
        artworkPath: _stringOrNull(json['artworkPath']),
        source: _string(json['source']),
        kind: _string(json['kind']),
        installState: _string(json['installState']),
        installDetail: _stringOrNull(json['installDetail']),
        targets: _list(json['targets'], (item) => LibraryTargetView.fromJson(_object(item))),
        selectedTargetId: _stringOrNull(json['selectedTargetId']),
        steps: _list(json['steps'], (item) => LibraryStepView.fromJson(_object(item))),
        next: _stringOrNull(json['next']),
        instances: _list(json['instances'], (item) => LauncherInstanceView.fromJson(_object(item))),
        selectedInstanceId: _stringOrNull(json['selectedInstanceId']),
        capabilities: _list(json['capabilities'], (item) => _string(item)),
        facts: _map(json['facts'], (item) => _string(item)),
        addedAt: _stringOrNull(json['addedAt']),
        notes: _stringOrNull(json['notes']),
        stale: _bool(json['stale']),
        owningStore: _stringOrNull(json['owningStore']),
        externalIdentity: json['externalIdentity'] == null ? null : GameExternalIdentity.fromJson(_object(json['externalIdentity'])),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'gameId': gameId,
        'name': name,
        'sortName': sortName,
        'year': year,
        'developer': developer,
        'platform': platform,
        'genres': genres,
        'categories': categories,
        'tags': tags,
        'runner': runner,
        'runnerKind': runnerKind,
        'profileCount': profileCount,
        'launchCount': launchCount,
        'favorite': favorite,
        'hidden': hidden,
        'ready': ready,
        'summary': summary,
        'lastLaunchedAt': lastLaunchedAt,
        'playtimeSeconds': playtimeSeconds,
        'artworkPath': artworkPath,
        'source': source,
        'kind': kind,
        'installState': installState,
        'installDetail': installDetail,
        'targets': [for (final item in targets) item.toJson()],
        'selectedTargetId': selectedTargetId,
        'steps': [for (final item in steps) item.toJson()],
        'next': next,
        'instances': [for (final item in instances) item.toJson()],
        'selectedInstanceId': selectedInstanceId,
        'capabilities': capabilities,
        'facts': facts,
        'addedAt': addedAt,
        'notes': notes,
        'stale': stale,
        'owningStore': owningStore,
        'externalIdentity': externalIdentity?.toJson(),
      };
}

class LibraryExport {
  const LibraryExport({
    this.schemaVersion = 0,
    this.games = const [],
  });
  final int schemaVersion;
  final List<LocalGame> games;

  factory LibraryExport.fromJson(Map<String, dynamic> json) =>
      LibraryExport(
        schemaVersion: _int(json['schemaVersion']),
        games: _list(json['games'], (item) => LocalGame.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'schemaVersion': schemaVersion,
        'games': [for (final item in games) item.toJson()],
      };
}

class LibraryImportEntry {
  const LibraryImportEntry({
    this.id = '',
    this.name = '',
    this.source = '',
    this.status = '',
    this.detail = null,
  });
  final String id;
  final String name;
  final String source;
  final String status;
  final String? detail;

  factory LibraryImportEntry.fromJson(Map<String, dynamic> json) =>
      LibraryImportEntry(
        id: _string(json['id']),
        name: _string(json['name']),
        source: _string(json['source']),
        status: _string(json['status']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'source': source,
        'status': status,
        'detail': detail,
      };
}

class LibraryImportResult {
  const LibraryImportResult({
    this.source = '',
    this.found = 0,
    this.imported = 0,
    this.skipped = 0,
    this.entries = const [],
    this.detail = null,
  });
  final String source;
  final int found;
  final int imported;
  final int skipped;
  final List<LibraryImportEntry> entries;
  final String? detail;

  factory LibraryImportResult.fromJson(Map<String, dynamic> json) =>
      LibraryImportResult(
        source: _string(json['source']),
        found: _int(json['found']),
        imported: _int(json['imported']),
        skipped: _int(json['skipped']),
        entries: _list(json['entries'], (item) => LibraryImportEntry.fromJson(_object(item))),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'found': found,
        'imported': imported,
        'skipped': skipped,
        'entries': [for (final item in entries) item.toJson()],
        'detail': detail,
      };
}

class LibraryInstallPlan {
  const LibraryInstallPlan({
    this.recipeId = '',
    this.name = '',
    this.installRoot = '',
    this.stageCount = 0,
    this.payloadBytes = 0,
    this.networkBytes = 0,
    this.sources = const [],
    this.stages = const [],
    this.existing = false,
    this.existingStatus = null,
    this.recipePath = null,
  });
  final String recipeId;
  final String name;
  final String installRoot;
  final int stageCount;
  final int payloadBytes;
  final int networkBytes;
  final List<InstallSource> sources;
  final List<InstallPlanStage> stages;
  final bool existing;
  final String? existingStatus;
  final String? recipePath;

  factory LibraryInstallPlan.fromJson(Map<String, dynamic> json) =>
      LibraryInstallPlan(
        recipeId: _string(json['recipeId']),
        name: _string(json['name']),
        installRoot: _string(json['installRoot']),
        stageCount: _int(json['stageCount']),
        payloadBytes: _int(json['payloadBytes']),
        networkBytes: _int(json['networkBytes']),
        sources: _list(json['sources'], (item) => InstallSource.fromJson(_object(item))),
        stages: _list(json['stages'], (item) => InstallPlanStage.fromJson(_object(item))),
        existing: _bool(json['existing']),
        existingStatus: _stringOrNull(json['existingStatus']),
        recipePath: _stringOrNull(json['recipePath']),
      );

  Map<String, dynamic> toJson() => {
        'recipeId': recipeId,
        'name': name,
        'installRoot': installRoot,
        'stageCount': stageCount,
        'payloadBytes': payloadBytes,
        'networkBytes': networkBytes,
        'sources': [for (final item in sources) item.toJson()],
        'stages': [for (final item in stages) item.toJson()],
        'existing': existing,
        'existingStatus': existingStatus,
        'recipePath': recipePath,
      };
}

class LibraryInstallResult {
  const LibraryInstallResult({
    this.accepted = false,
    this.preview = false,
    this.action = '',
    this.recipeId = '',
    this.installRoot = '',
    this.status = '',
    this.stepsCompleted = 0,
    this.stepsTotal = 0,
    this.gameId = null,
    this.errorCode = null,
    this.error = null,
    this.warning = null,
    this.next = null,
  });
  final bool accepted;
  final bool preview;
  final String action;
  final String recipeId;
  final String installRoot;
  final String status;
  final int stepsCompleted;
  final int stepsTotal;
  final String? gameId;
  final String? errorCode;
  final String? error;
  final String? warning;
  final String? next;

  factory LibraryInstallResult.fromJson(Map<String, dynamic> json) =>
      LibraryInstallResult(
        accepted: _bool(json['accepted']),
        preview: _bool(json['preview']),
        action: _string(json['action']),
        recipeId: _string(json['recipeId']),
        installRoot: _string(json['installRoot']),
        status: _string(json['status']),
        stepsCompleted: _int(json['stepsCompleted']),
        stepsTotal: _int(json['stepsTotal']),
        gameId: _stringOrNull(json['gameId']),
        errorCode: _stringOrNull(json['errorCode']),
        error: _stringOrNull(json['error']),
        warning: _stringOrNull(json['warning']),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'accepted': accepted,
        'preview': preview,
        'action': action,
        'recipeId': recipeId,
        'installRoot': installRoot,
        'status': status,
        'stepsCompleted': stepsCompleted,
        'stepsTotal': stepsTotal,
        'gameId': gameId,
        'errorCode': errorCode,
        'error': error,
        'warning': warning,
        'next': next,
      };
}

class LibraryInstallStatus {
  const LibraryInstallStatus({
    this.recipeId = '',
    this.name = null,
    this.installRoot = null,
    this.status = '',
    this.stageIndex = 0,
    this.stepIndex = 0,
    this.stepsCompleted = 0,
    this.stepsTotal = 0,
    this.startedAt = null,
    this.updatedAt = null,
    this.error = null,
    this.recipePath = null,
  });
  final String recipeId;
  final String? name;
  final String? installRoot;
  final String status;
  final int stageIndex;
  final int stepIndex;
  final int stepsCompleted;
  final int stepsTotal;
  final String? startedAt;
  final String? updatedAt;
  final String? error;
  final String? recipePath;

  factory LibraryInstallStatus.fromJson(Map<String, dynamic> json) =>
      LibraryInstallStatus(
        recipeId: _string(json['recipeId']),
        name: _stringOrNull(json['name']),
        installRoot: _stringOrNull(json['installRoot']),
        status: _string(json['status']),
        stageIndex: _int(json['stageIndex']),
        stepIndex: _int(json['stepIndex']),
        stepsCompleted: _int(json['stepsCompleted']),
        stepsTotal: _int(json['stepsTotal']),
        startedAt: _stringOrNull(json['startedAt']),
        updatedAt: _stringOrNull(json['updatedAt']),
        error: _stringOrNull(json['error']),
        recipePath: _stringOrNull(json['recipePath']),
      );

  Map<String, dynamic> toJson() => {
        'recipeId': recipeId,
        'name': name,
        'installRoot': installRoot,
        'status': status,
        'stageIndex': stageIndex,
        'stepIndex': stepIndex,
        'stepsCompleted': stepsCompleted,
        'stepsTotal': stepsTotal,
        'startedAt': startedAt,
        'updatedAt': updatedAt,
        'error': error,
        'recipePath': recipePath,
      };
}

class LibraryInstallUninstallResult {
  const LibraryInstallUninstallResult({
    this.accepted = false,
    this.preview = false,
    this.recipeId = '',
    this.installRoot = '',
    this.status = '',
    this.removed = const [],
    this.kept = const [],
    this.warning = null,
    this.next = null,
  });
  final bool accepted;
  final bool preview;
  final String recipeId;
  final String installRoot;
  final String status;
  final List<String> removed;
  final List<String> kept;
  final String? warning;
  final String? next;

  factory LibraryInstallUninstallResult.fromJson(Map<String, dynamic> json) =>
      LibraryInstallUninstallResult(
        accepted: _bool(json['accepted']),
        preview: _bool(json['preview']),
        recipeId: _string(json['recipeId']),
        installRoot: _string(json['installRoot']),
        status: _string(json['status']),
        removed: _list(json['removed'], (item) => _string(item)),
        kept: _list(json['kept'], (item) => _string(item)),
        warning: _stringOrNull(json['warning']),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'accepted': accepted,
        'preview': preview,
        'recipeId': recipeId,
        'installRoot': installRoot,
        'status': status,
        'removed': removed,
        'kept': kept,
        'warning': warning,
        'next': next,
      };
}

class LibraryInstallVerification {
  const LibraryInstallVerification({
    this.recipeId = '',
    this.name = null,
    this.installRoot = '',
    this.status = '',
    this.clean = false,
    this.ownedFiles = 0,
    this.ownedDirectories = 0,
    this.missing = 0,
    this.modified = 0,
    this.unowned = 0,
    this.issues = const [],
    this.unverifiable = const [],
  });
  final String recipeId;
  final String? name;
  final String installRoot;
  final String status;
  final bool clean;
  final int ownedFiles;
  final int ownedDirectories;
  final int missing;
  final int modified;
  final int unowned;
  final List<LibraryInstallVerificationIssue> issues;
  final List<String> unverifiable;

  factory LibraryInstallVerification.fromJson(Map<String, dynamic> json) =>
      LibraryInstallVerification(
        recipeId: _string(json['recipeId']),
        name: _stringOrNull(json['name']),
        installRoot: _string(json['installRoot']),
        status: _string(json['status']),
        clean: _bool(json['clean']),
        ownedFiles: _int(json['ownedFiles']),
        ownedDirectories: _int(json['ownedDirectories']),
        missing: _int(json['missing']),
        modified: _int(json['modified']),
        unowned: _int(json['unowned']),
        issues: _list(json['issues'], (item) => LibraryInstallVerificationIssue.fromJson(_object(item))),
        unverifiable: _list(json['unverifiable'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'recipeId': recipeId,
        'name': name,
        'installRoot': installRoot,
        'status': status,
        'clean': clean,
        'ownedFiles': ownedFiles,
        'ownedDirectories': ownedDirectories,
        'missing': missing,
        'modified': modified,
        'unowned': unowned,
        'issues': [for (final item in issues) item.toJson()],
        'unverifiable': unverifiable,
      };
}

class LibraryInstallVerificationIssue {
  const LibraryInstallVerificationIssue({
    this.path = '',
    this.kind = '',
    this.expected = null,
    this.actual = null,
  });
  final String path;
  final String kind;
  final String? expected;
  final String? actual;

  factory LibraryInstallVerificationIssue.fromJson(Map<String, dynamic> json) =>
      LibraryInstallVerificationIssue(
        path: _string(json['path']),
        kind: _string(json['kind']),
        expected: _stringOrNull(json['expected']),
        actual: _stringOrNull(json['actual']),
      );

  Map<String, dynamic> toJson() => {
        'path': path,
        'kind': kind,
        'expected': expected,
        'actual': actual,
      };
}

class LibraryLaunchResult {
  const LibraryLaunchResult({
    this.accepted = false,
    this.preview = false,
    this.action = '',
    this.id = '',
    this.profileId = null,
    this.processId = null,
    this.command = null,
    this.errorCode = null,
    this.error = null,
    this.warning = null,
    this.next = null,
    this.status = null,
    this.operationId = null,
    this.exitCode = null,
    this.supervised = false,
  });
  final bool accepted;
  final bool preview;
  final String action;
  final String id;
  final String? profileId;
  final String? processId;
  final String? command;
  final String? errorCode;
  final String? error;
  final String? warning;
  final String? next;
  final LibraryEntryView? status;
  final String? operationId;
  final int? exitCode;
  final bool supervised;

  factory LibraryLaunchResult.fromJson(Map<String, dynamic> json) =>
      LibraryLaunchResult(
        accepted: _bool(json['accepted']),
        preview: _bool(json['preview']),
        action: _string(json['action']),
        id: _string(json['id']),
        profileId: _stringOrNull(json['profileId']),
        processId: _stringOrNull(json['processId']),
        command: _stringOrNull(json['command']),
        errorCode: _stringOrNull(json['errorCode']),
        error: _stringOrNull(json['error']),
        warning: _stringOrNull(json['warning']),
        next: _stringOrNull(json['next']),
        status: json['status'] == null ? null : LibraryEntryView.fromJson(_object(json['status'])),
        operationId: _stringOrNull(json['operationId']),
        exitCode: _intOrNull(json['exitCode']),
        supervised: _bool(json['supervised']),
      );

  Map<String, dynamic> toJson() => {
        'accepted': accepted,
        'preview': preview,
        'action': action,
        'id': id,
        'profileId': profileId,
        'processId': processId,
        'command': command,
        'errorCode': errorCode,
        'error': error,
        'warning': warning,
        'next': next,
        'status': status?.toJson(),
        'operationId': operationId,
        'exitCode': exitCode,
        'supervised': supervised,
      };
}

class LibraryMetadataResult {
  const LibraryMetadataResult({
    this.id = '',
    this.provider = '',
    this.preview = false,
    this.updated = false,
    this.fields = const [],
    this.artwork = const [],
    this.detail = null,
  });
  final String id;
  final String provider;
  final bool preview;
  final bool updated;
  final List<String> fields;
  final List<LibraryArtworkEntry> artwork;
  final String? detail;

  factory LibraryMetadataResult.fromJson(Map<String, dynamic> json) =>
      LibraryMetadataResult(
        id: _string(json['id']),
        provider: _string(json['provider']),
        preview: _bool(json['preview']),
        updated: _bool(json['updated']),
        fields: _list(json['fields'], (item) => _string(item)),
        artwork: _list(json['artwork'], (item) => LibraryArtworkEntry.fromJson(_object(item))),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'provider': provider,
        'preview': preview,
        'updated': updated,
        'fields': fields,
        'artwork': [for (final item in artwork) item.toJson()],
        'detail': detail,
      };
}

class LibraryRunnerList {
  const LibraryRunnerList({
    this.runners = const [],
  });
  final List<DiscoveredRunner> runners;

  factory LibraryRunnerList.fromJson(Map<String, dynamic> json) =>
      LibraryRunnerList(
        runners: _list(json['runners'], (item) => DiscoveredRunner.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'runners': [for (final item in runners) item.toJson()],
      };
}

class LibraryScanEntry {
  const LibraryScanEntry({
    this.id = '',
    this.name = '',
    this.executable = null,
    this.sourceFile = '',
    this.status = '',
    this.reason = null,
  });
  final String id;
  final String name;
  final String? executable;
  final String sourceFile;
  final String status;
  final String? reason;

  factory LibraryScanEntry.fromJson(Map<String, dynamic> json) =>
      LibraryScanEntry(
        id: _string(json['id']),
        name: _string(json['name']),
        executable: _stringOrNull(json['executable']),
        sourceFile: _string(json['sourceFile']),
        status: _string(json['status']),
        reason: _stringOrNull(json['reason']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'executable': executable,
        'sourceFile': sourceFile,
        'status': status,
        'reason': reason,
      };
}

class LibraryScanResult {
  const LibraryScanResult({
    this.source = '',
    this.applied = false,
    this.directories = 0,
    this.scanned = 0,
    this.ignored = 0,
    this.ready = 0,
    this.imported = 0,
    this.skipped = 0,
    this.entries = const [],
    this.detail = null,
  });
  final String source;
  final bool applied;
  final int directories;
  final int scanned;
  final int ignored;
  final int ready;
  final int imported;
  final int skipped;
  final List<LibraryScanEntry> entries;
  final String? detail;

  factory LibraryScanResult.fromJson(Map<String, dynamic> json) =>
      LibraryScanResult(
        source: _string(json['source']),
        applied: _bool(json['applied']),
        directories: _int(json['directories']),
        scanned: _int(json['scanned']),
        ignored: _int(json['ignored']),
        ready: _int(json['ready']),
        imported: _int(json['imported']),
        skipped: _int(json['skipped']),
        entries: _list(json['entries'], (item) => LibraryScanEntry.fromJson(_object(item))),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'applied': applied,
        'directories': directories,
        'scanned': scanned,
        'ignored': ignored,
        'ready': ready,
        'imported': imported,
        'skipped': skipped,
        'entries': [for (final item in entries) item.toJson()],
        'detail': detail,
      };
}

class LibrarySessionActionResult {
  const LibrarySessionActionResult({
    this.accepted = false,
    this.preview = false,
    this.action = '',
    this.sessionId = null,
    this.gameId = '',
    this.state = null,
    this.message = null,
    this.errorCode = null,
    this.next = null,
  });
  final bool accepted;
  final bool preview;
  final String action;
  final String? sessionId;
  final String gameId;
  final String? state;
  final String? message;
  final String? errorCode;
  final String? next;

  factory LibrarySessionActionResult.fromJson(Map<String, dynamic> json) =>
      LibrarySessionActionResult(
        accepted: _bool(json['accepted']),
        preview: _bool(json['preview']),
        action: _string(json['action']),
        sessionId: _stringOrNull(json['sessionId']),
        gameId: _string(json['gameId']),
        state: _stringOrNull(json['state']),
        message: _stringOrNull(json['message']),
        errorCode: _stringOrNull(json['errorCode']),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'accepted': accepted,
        'preview': preview,
        'action': action,
        'sessionId': sessionId,
        'gameId': gameId,
        'state': state,
        'message': message,
        'errorCode': errorCode,
        'next': next,
      };
}

class LibrarySessionList {
  const LibrarySessionList({
    this.sessions = const [],
    this.runningOnly = false,
  });
  final List<LibrarySessionView> sessions;
  final bool runningOnly;

  factory LibrarySessionList.fromJson(Map<String, dynamic> json) =>
      LibrarySessionList(
        sessions: _list(json['sessions'], (item) => LibrarySessionView.fromJson(_object(item))),
        runningOnly: _bool(json['runningOnly']),
      );

  Map<String, dynamic> toJson() => {
        'sessions': [for (final item in sessions) item.toJson()],
        'runningOnly': runningOnly,
      };
}

class LibrarySessionView {
  const LibrarySessionView({
    this.id = '',
    this.gameId = '',
    this.profileId = '',
    this.profileName = '',
    this.state = '',
    this.running = false,
    this.processId = null,
    this.startedAt = '',
    this.endedAt = null,
    this.exitCode = null,
    this.playtimeSeconds = 0,
    this.command = null,
    this.error = null,
  });
  final String id;
  final String gameId;
  final String profileId;
  final String profileName;
  final String state;
  final bool running;
  final int? processId;
  final String startedAt;
  final String? endedAt;
  final int? exitCode;
  final int playtimeSeconds;
  final String? command;
  final String? error;

  factory LibrarySessionView.fromJson(Map<String, dynamic> json) =>
      LibrarySessionView(
        id: _string(json['id']),
        gameId: _string(json['gameId']),
        profileId: _string(json['profileId']),
        profileName: _string(json['profileName']),
        state: _string(json['state']),
        running: _bool(json['running']),
        processId: _intOrNull(json['processId']),
        startedAt: _string(json['startedAt']),
        endedAt: _stringOrNull(json['endedAt']),
        exitCode: _intOrNull(json['exitCode']),
        playtimeSeconds: _int(json['playtimeSeconds']),
        command: _stringOrNull(json['command']),
        error: _stringOrNull(json['error']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'gameId': gameId,
        'profileId': profileId,
        'profileName': profileName,
        'state': state,
        'running': running,
        'processId': processId,
        'startedAt': startedAt,
        'endedAt': endedAt,
        'exitCode': exitCode,
        'playtimeSeconds': playtimeSeconds,
        'command': command,
        'error': error,
      };
}

class LibraryStepView {
  const LibraryStepView({
    this.label = '',
    this.done = false,
    this.command = null,
  });
  final String label;
  final bool done;
  final String? command;

  factory LibraryStepView.fromJson(Map<String, dynamic> json) =>
      LibraryStepView(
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

class LibraryTargetView {
  const LibraryTargetView({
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
    this.activity = null,
  });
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
  final LauncherInstanceActivity? activity;

  factory LibraryTargetView.fromJson(Map<String, dynamic> json) =>
      LibraryTargetView(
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
        activity: json['activity'] == null ? null : LauncherInstanceActivity.fromJson(_object(json['activity'])),
      );

  Map<String, dynamic> toJson() => {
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
        'activity': activity?.toJson(),
      };
}

class LocalGame {
  const LocalGame({
    this.id = '',
    this.name = '',
    this.sortName = null,
    this.metadata = null,
    this.artwork = null,
    this.profiles = null,
    this.categories = null,
    this.tags = null,
    this.favorite = false,
    this.hidden = false,
    this.notes = null,
    this.addedAt = null,
    this.lastLaunchedAt = null,
    this.playtimeSeconds = 0,
    this.launchCount = 0,
    this.schemaVersion = 0,
  });
  final String id;
  final String name;
  final String? sortName;
  final LocalGameMetadata? metadata;
  final LocalGameArtwork? artwork;
  final List<LocalLaunchProfile>? profiles;
  final List<String>? categories;
  final List<String>? tags;
  final bool favorite;
  final bool hidden;
  final String? notes;
  final String? addedAt;
  final String? lastLaunchedAt;
  final int playtimeSeconds;
  final int launchCount;
  final int schemaVersion;

  factory LocalGame.fromJson(Map<String, dynamic> json) =>
      LocalGame(
        id: _string(json['id']),
        name: _string(json['name']),
        sortName: _stringOrNull(json['sortName']),
        metadata: json['metadata'] == null ? null : LocalGameMetadata.fromJson(_object(json['metadata'])),
        artwork: json['artwork'] == null ? null : LocalGameArtwork.fromJson(_object(json['artwork'])),
        profiles: json['profiles'] == null ? null : _list(json['profiles'], (item) => LocalLaunchProfile.fromJson(_object(item))),
        categories: json['categories'] == null ? null : _list(json['categories'], (item) => _string(item)),
        tags: json['tags'] == null ? null : _list(json['tags'], (item) => _string(item)),
        favorite: _bool(json['favorite']),
        hidden: _bool(json['hidden']),
        notes: _stringOrNull(json['notes']),
        addedAt: _stringOrNull(json['addedAt']),
        lastLaunchedAt: _stringOrNull(json['lastLaunchedAt']),
        playtimeSeconds: _int(json['playtimeSeconds']),
        launchCount: _int(json['launchCount']),
        schemaVersion: _int(json['schemaVersion']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'sortName': sortName,
        'metadata': metadata?.toJson(),
        'artwork': artwork?.toJson(),
        'profiles': [for (final item in profiles ?? const []) item.toJson()],
        'categories': categories,
        'tags': tags,
        'favorite': favorite,
        'hidden': hidden,
        'notes': notes,
        'addedAt': addedAt,
        'lastLaunchedAt': lastLaunchedAt,
        'playtimeSeconds': playtimeSeconds,
        'launchCount': launchCount,
        'schemaVersion': schemaVersion,
      };
}

class LocalGameActionResult {
  const LocalGameActionResult({
    this.accepted = false,
    this.preview = false,
    this.action = '',
    this.id = '',
    this.profileId = null,
    this.processId = null,
    this.command = null,
    this.errorCode = null,
    this.error = null,
    this.warning = null,
    this.next = null,
    this.status = null,
    this.operationId = null,
    this.exitCode = null,
    this.supervised = false,
  });
  final bool accepted;
  final bool preview;
  final String action;
  final String id;
  final String? profileId;
  final String? processId;
  final String? command;
  final String? errorCode;
  final String? error;
  final String? warning;
  final String? next;
  final LocalGameStatus? status;
  final String? operationId;
  final int? exitCode;
  final bool supervised;

  factory LocalGameActionResult.fromJson(Map<String, dynamic> json) =>
      LocalGameActionResult(
        accepted: _bool(json['accepted']),
        preview: _bool(json['preview']),
        action: _string(json['action']),
        id: _string(json['id']),
        profileId: _stringOrNull(json['profileId']),
        processId: _stringOrNull(json['processId']),
        command: _stringOrNull(json['command']),
        errorCode: _stringOrNull(json['errorCode']),
        error: _stringOrNull(json['error']),
        warning: _stringOrNull(json['warning']),
        next: _stringOrNull(json['next']),
        status: json['status'] == null ? null : LocalGameStatus.fromJson(_object(json['status'])),
        operationId: _stringOrNull(json['operationId']),
        exitCode: _intOrNull(json['exitCode']),
        supervised: _bool(json['supervised']),
      );

  Map<String, dynamic> toJson() => {
        'accepted': accepted,
        'preview': preview,
        'action': action,
        'id': id,
        'profileId': profileId,
        'processId': processId,
        'command': command,
        'errorCode': errorCode,
        'error': error,
        'warning': warning,
        'next': next,
        'status': status?.toJson(),
        'operationId': operationId,
        'exitCode': exitCode,
        'supervised': supervised,
      };
}

class LocalGameArtwork {
  const LocalGameArtwork({
    this.logo = null,
    this.cover = null,
    this.banner = null,
    this.hero = null,
    this.icon = null,
  });
  final String? logo;
  final String? cover;
  final String? banner;
  final String? hero;
  final String? icon;

  factory LocalGameArtwork.fromJson(Map<String, dynamic> json) =>
      LocalGameArtwork(
        logo: _stringOrNull(json['logo']),
        cover: _stringOrNull(json['cover']),
        banner: _stringOrNull(json['banner']),
        hero: _stringOrNull(json['hero']),
        icon: _stringOrNull(json['icon']),
      );

  Map<String, dynamic> toJson() => {
        'logo': logo,
        'cover': cover,
        'banner': banner,
        'hero': hero,
        'icon': icon,
      };
}

class LocalGameMetadata {
  const LocalGameMetadata({
    this.year = null,
    this.developer = null,
    this.publisher = null,
    this.platform = null,
    this.description = null,
    this.genres = null,
    this.source = null,
    this.sourceId = null,
  });
  final int? year;
  final String? developer;
  final String? publisher;
  final String? platform;
  final String? description;
  final List<String>? genres;
  final String? source;
  final String? sourceId;

  factory LocalGameMetadata.fromJson(Map<String, dynamic> json) =>
      LocalGameMetadata(
        year: _intOrNull(json['year']),
        developer: _stringOrNull(json['developer']),
        publisher: _stringOrNull(json['publisher']),
        platform: _stringOrNull(json['platform']),
        description: _stringOrNull(json['description']),
        genres: json['genres'] == null ? null : _list(json['genres'], (item) => _string(item)),
        source: _stringOrNull(json['source']),
        sourceId: _stringOrNull(json['sourceId']),
      );

  Map<String, dynamic> toJson() => {
        'year': year,
        'developer': developer,
        'publisher': publisher,
        'platform': platform,
        'description': description,
        'genres': genres,
        'source': source,
        'sourceId': sourceId,
      };
}

class LocalGameStatus {
  const LocalGameStatus({
    this.id = '',
    this.name = '',
    this.sortName = null,
    this.year = null,
    this.developer = null,
    this.publisher = null,
    this.platform = null,
    this.description = null,
    this.genres = const [],
    this.categories = const [],
    this.tags = const [],
    this.favorite = false,
    this.hidden = false,
    this.notes = null,
    this.logoPath = null,
    this.logoFound = false,
    this.coverPath = null,
    this.coverFound = false,
    this.runner = '',
    this.runnerKind = '',
    this.runnerId = null,
    this.wineArch = null,
    this.dllOverrides = const [],
    this.wrappers = const [],
    this.executable = '',
    this.workingDirectory = null,
    this.prefix = null,
    this.arguments = null,
    this.environmentKeys = const [],
    this.executableFound = false,
    this.runnerFound = false,
    this.workingDirectoryFound = false,
    this.prefixFound = false,
    this.ready = false,
    this.summary = '',
    this.next = null,
    this.command = '',
    this.defaultProfileId = null,
    this.profiles = const [],
    this.addedAt = null,
    this.lastLaunchedAt = null,
    this.playtimeSeconds = 0,
    this.launchCount = 0,
    this.selectedProfileId = null,
  });
  final String id;
  final String name;
  final String? sortName;
  final int? year;
  final String? developer;
  final String? publisher;
  final String? platform;
  final String? description;
  final List<String> genres;
  final List<String> categories;
  final List<String> tags;
  final bool favorite;
  final bool hidden;
  final String? notes;
  final String? logoPath;
  final bool logoFound;
  final String? coverPath;
  final bool coverFound;
  final String runner;
  final String runnerKind;
  final String? runnerId;
  final String? wineArch;
  final List<String> dllOverrides;
  final List<String> wrappers;
  final String executable;
  final String? workingDirectory;
  final String? prefix;
  final String? arguments;
  final List<String> environmentKeys;
  final bool executableFound;
  final bool runnerFound;
  final bool workingDirectoryFound;
  final bool prefixFound;
  final bool ready;
  final String summary;
  final String? next;
  final String command;
  final String? defaultProfileId;
  final List<LocalLaunchProfileStatus> profiles;
  final String? addedAt;
  final String? lastLaunchedAt;
  final int playtimeSeconds;
  final int launchCount;
  final String? selectedProfileId;

  factory LocalGameStatus.fromJson(Map<String, dynamic> json) =>
      LocalGameStatus(
        id: _string(json['id']),
        name: _string(json['name']),
        sortName: _stringOrNull(json['sortName']),
        year: _intOrNull(json['year']),
        developer: _stringOrNull(json['developer']),
        publisher: _stringOrNull(json['publisher']),
        platform: _stringOrNull(json['platform']),
        description: _stringOrNull(json['description']),
        genres: _list(json['genres'], (item) => _string(item)),
        categories: _list(json['categories'], (item) => _string(item)),
        tags: _list(json['tags'], (item) => _string(item)),
        favorite: _bool(json['favorite']),
        hidden: _bool(json['hidden']),
        notes: _stringOrNull(json['notes']),
        logoPath: _stringOrNull(json['logoPath']),
        logoFound: _bool(json['logoFound']),
        coverPath: _stringOrNull(json['coverPath']),
        coverFound: _bool(json['coverFound']),
        runner: _string(json['runner']),
        runnerKind: _string(json['runnerKind']),
        runnerId: _stringOrNull(json['runnerId']),
        wineArch: _stringOrNull(json['wineArch']),
        dllOverrides: _list(json['dllOverrides'], (item) => _string(item)),
        wrappers: _list(json['wrappers'], (item) => _string(item)),
        executable: _string(json['executable']),
        workingDirectory: _stringOrNull(json['workingDirectory']),
        prefix: _stringOrNull(json['prefix']),
        arguments: _stringOrNull(json['arguments']),
        environmentKeys: _list(json['environmentKeys'], (item) => _string(item)),
        executableFound: _bool(json['executableFound']),
        runnerFound: _bool(json['runnerFound']),
        workingDirectoryFound: _bool(json['workingDirectoryFound']),
        prefixFound: _bool(json['prefixFound']),
        ready: _bool(json['ready']),
        summary: _string(json['summary']),
        next: _stringOrNull(json['next']),
        command: _string(json['command']),
        defaultProfileId: _stringOrNull(json['defaultProfileId']),
        profiles: _list(json['profiles'], (item) => LocalLaunchProfileStatus.fromJson(_object(item))),
        addedAt: _stringOrNull(json['addedAt']),
        lastLaunchedAt: _stringOrNull(json['lastLaunchedAt']),
        playtimeSeconds: _int(json['playtimeSeconds']),
        launchCount: _int(json['launchCount']),
        selectedProfileId: _stringOrNull(json['selectedProfileId']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'sortName': sortName,
        'year': year,
        'developer': developer,
        'publisher': publisher,
        'platform': platform,
        'description': description,
        'genres': genres,
        'categories': categories,
        'tags': tags,
        'favorite': favorite,
        'hidden': hidden,
        'notes': notes,
        'logoPath': logoPath,
        'logoFound': logoFound,
        'coverPath': coverPath,
        'coverFound': coverFound,
        'runner': runner,
        'runnerKind': runnerKind,
        'runnerId': runnerId,
        'wineArch': wineArch,
        'dllOverrides': dllOverrides,
        'wrappers': wrappers,
        'executable': executable,
        'workingDirectory': workingDirectory,
        'prefix': prefix,
        'arguments': arguments,
        'environmentKeys': environmentKeys,
        'executableFound': executableFound,
        'runnerFound': runnerFound,
        'workingDirectoryFound': workingDirectoryFound,
        'prefixFound': prefixFound,
        'ready': ready,
        'summary': summary,
        'next': next,
        'command': command,
        'defaultProfileId': defaultProfileId,
        'profiles': [for (final item in profiles) item.toJson()],
        'addedAt': addedAt,
        'lastLaunchedAt': lastLaunchedAt,
        'playtimeSeconds': playtimeSeconds,
        'launchCount': launchCount,
        'selectedProfileId': selectedProfileId,
      };
}

class LocalLaunchProfile {
  const LocalLaunchProfile({
    this.id = '',
    this.name = '',
    this.executable = '',
    this.runner = '',
    this.runnerArguments = null,
    this.workingDirectory = null,
    this.prefix = null,
    this.arguments = null,
    this.environment = null,
    this.isDefault = false,
    this.runnerKind = '',
    this.wineArch = null,
    this.dllOverrides = null,
    this.wrappers = null,
    this.runnerId = null,
  });
  final String id;
  final String name;
  final String executable;
  final String runner;
  final String? runnerArguments;
  final String? workingDirectory;
  final String? prefix;
  final String? arguments;
  final Map<String, String>? environment;
  final bool isDefault;
  final String runnerKind;
  final String? wineArch;
  final Map<String, String>? dllOverrides;
  final List<String>? wrappers;
  final String? runnerId;

  factory LocalLaunchProfile.fromJson(Map<String, dynamic> json) =>
      LocalLaunchProfile(
        id: _string(json['id']),
        name: _string(json['name']),
        executable: _string(json['executable']),
        runner: _string(json['runner']),
        runnerArguments: _stringOrNull(json['runnerArguments']),
        workingDirectory: _stringOrNull(json['workingDirectory']),
        prefix: _stringOrNull(json['prefix']),
        arguments: _stringOrNull(json['arguments']),
        environment: json['environment'] == null ? null : _map(json['environment'], (item) => _string(item)),
        isDefault: _bool(json['isDefault']),
        runnerKind: _string(json['runnerKind']),
        wineArch: _stringOrNull(json['wineArch']),
        dllOverrides: json['dllOverrides'] == null ? null : _map(json['dllOverrides'], (item) => _string(item)),
        wrappers: json['wrappers'] == null ? null : _list(json['wrappers'], (item) => _string(item)),
        runnerId: _stringOrNull(json['runnerId']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'executable': executable,
        'runner': runner,
        'runnerArguments': runnerArguments,
        'workingDirectory': workingDirectory,
        'prefix': prefix,
        'arguments': arguments,
        'environment': environment,
        'isDefault': isDefault,
        'runnerKind': runnerKind,
        'wineArch': wineArch,
        'dllOverrides': dllOverrides,
        'wrappers': wrappers,
        'runnerId': runnerId,
      };
}

class LocalLaunchProfileStatus {
  const LocalLaunchProfileStatus({
    this.id = '',
    this.name = '',
    this.runnerId = null,
    this.runner = '',
    this.runnerKind = '',
    this.wineArch = null,
    this.dllOverrides = const [],
    this.wrappers = const [],
    this.executable = '',
    this.workingDirectory = null,
    this.prefix = null,
    this.arguments = null,
    this.environmentKeys = const [],
    this.executableFound = false,
    this.runnerFound = false,
    this.workingDirectoryFound = false,
    this.prefixFound = false,
    this.ready = false,
    this.isDefault = false,
    this.summary = '',
    this.command = '',
  });
  final String id;
  final String name;
  final String? runnerId;
  final String runner;
  final String runnerKind;
  final String? wineArch;
  final List<String> dllOverrides;
  final List<String> wrappers;
  final String executable;
  final String? workingDirectory;
  final String? prefix;
  final String? arguments;
  final List<String> environmentKeys;
  final bool executableFound;
  final bool runnerFound;
  final bool workingDirectoryFound;
  final bool prefixFound;
  final bool ready;
  final bool isDefault;
  final String summary;
  final String command;

  factory LocalLaunchProfileStatus.fromJson(Map<String, dynamic> json) =>
      LocalLaunchProfileStatus(
        id: _string(json['id']),
        name: _string(json['name']),
        runnerId: _stringOrNull(json['runnerId']),
        runner: _string(json['runner']),
        runnerKind: _string(json['runnerKind']),
        wineArch: _stringOrNull(json['wineArch']),
        dllOverrides: _list(json['dllOverrides'], (item) => _string(item)),
        wrappers: _list(json['wrappers'], (item) => _string(item)),
        executable: _string(json['executable']),
        workingDirectory: _stringOrNull(json['workingDirectory']),
        prefix: _stringOrNull(json['prefix']),
        arguments: _stringOrNull(json['arguments']),
        environmentKeys: _list(json['environmentKeys'], (item) => _string(item)),
        executableFound: _bool(json['executableFound']),
        runnerFound: _bool(json['runnerFound']),
        workingDirectoryFound: _bool(json['workingDirectoryFound']),
        prefixFound: _bool(json['prefixFound']),
        ready: _bool(json['ready']),
        isDefault: _bool(json['isDefault']),
        summary: _string(json['summary']),
        command: _string(json['command']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'runnerId': runnerId,
        'runner': runner,
        'runnerKind': runnerKind,
        'wineArch': wineArch,
        'dllOverrides': dllOverrides,
        'wrappers': wrappers,
        'executable': executable,
        'workingDirectory': workingDirectory,
        'prefix': prefix,
        'arguments': arguments,
        'environmentKeys': environmentKeys,
        'executableFound': executableFound,
        'runnerFound': runnerFound,
        'workingDirectoryFound': workingDirectoryFound,
        'prefixFound': prefixFound,
        'ready': ready,
        'isDefault': isDefault,
        'summary': summary,
        'command': command,
      };
}

class ManagedComponentActionResult {
  const ManagedComponentActionResult({
    this.accepted = false,
    this.preview = false,
    this.action = '',
    this.kind = '',
    this.componentId = null,
    this.gameId = null,
    this.profileId = null,
    this.prefix = null,
    this.files = 0,
    this.bytes = 0,
    this.errorCode = null,
    this.error = null,
    this.warning = null,
    this.next = null,
  });
  final bool accepted;
  final bool preview;
  final String action;
  final String kind;
  final String? componentId;
  final String? gameId;
  final String? profileId;
  final String? prefix;
  final int files;
  final int bytes;
  final String? errorCode;
  final String? error;
  final String? warning;
  final String? next;

  factory ManagedComponentActionResult.fromJson(Map<String, dynamic> json) =>
      ManagedComponentActionResult(
        accepted: _bool(json['accepted']),
        preview: _bool(json['preview']),
        action: _string(json['action']),
        kind: _string(json['kind']),
        componentId: _stringOrNull(json['componentId']),
        gameId: _stringOrNull(json['gameId']),
        profileId: _stringOrNull(json['profileId']),
        prefix: _stringOrNull(json['prefix']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
        errorCode: _stringOrNull(json['errorCode']),
        error: _stringOrNull(json['error']),
        warning: _stringOrNull(json['warning']),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'accepted': accepted,
        'preview': preview,
        'action': action,
        'kind': kind,
        'componentId': componentId,
        'gameId': gameId,
        'profileId': profileId,
        'prefix': prefix,
        'files': files,
        'bytes': bytes,
        'errorCode': errorCode,
        'error': error,
        'warning': warning,
        'next': next,
      };
}

class ManagedRunnerActionResult {
  const ManagedRunnerActionResult({
    this.accepted = false,
    this.preview = false,
    this.action = '',
    this.id = '',
    this.root = null,
    this.executable = null,
    this.errorCode = null,
    this.error = null,
    this.next = null,
  });
  final bool accepted;
  final bool preview;
  final String action;
  final String id;
  final String? root;
  final String? executable;
  final String? errorCode;
  final String? error;
  final String? next;

  factory ManagedRunnerActionResult.fromJson(Map<String, dynamic> json) =>
      ManagedRunnerActionResult(
        accepted: _bool(json['accepted']),
        preview: _bool(json['preview']),
        action: _string(json['action']),
        id: _string(json['id']),
        root: _stringOrNull(json['root']),
        executable: _stringOrNull(json['executable']),
        errorCode: _stringOrNull(json['errorCode']),
        error: _stringOrNull(json['error']),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'accepted': accepted,
        'preview': preview,
        'action': action,
        'id': id,
        'root': root,
        'executable': executable,
        'errorCode': errorCode,
        'error': error,
        'next': next,
      };
}

class MinecraftComponentChangeView {
  const MinecraftComponentChangeView({
    this.instance = '',
    this.action = '',
    required this.component,
    this.count = 0,
  });
  final String instance;
  final String action;
  final MinecraftComponentView component;
  final int count;

  factory MinecraftComponentChangeView.fromJson(Map<String, dynamic> json) =>
      MinecraftComponentChangeView(
        instance: _string(json['instance']),
        action: _string(json['action']),
        component: MinecraftComponentView.fromJson(_object(json['component'])),
        count: _int(json['count']),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'action': action,
        'component': component.toJson(),
        'count': count,
      };
}

class MinecraftComponentListView {
  const MinecraftComponentListView({
    this.instance = '',
    this.components = const [],
  });
  final String instance;
  final List<MinecraftComponentView> components;

  factory MinecraftComponentListView.fromJson(Map<String, dynamic> json) =>
      MinecraftComponentListView(
        instance: _string(json['instance']),
        components: _list(json['components'], (item) => MinecraftComponentView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'components': [for (final item in components) item.toJson()],
      };
}

class MinecraftComponentView {
  const MinecraftComponentView({
    this.uid = '',
    this.version = '',
    this.name = '',
    this.enabled = false,
    this.order = 0,
    this.source = '',
    this.locked = false,
    this.jar = null,
    this.mainClass = null,
    this.tweakers = const [],
  });
  final String uid;
  final String version;
  final String name;
  final bool enabled;
  final int order;
  final String source;
  final bool locked;
  final String? jar;
  final String? mainClass;
  final List<String> tweakers;

  factory MinecraftComponentView.fromJson(Map<String, dynamic> json) =>
      MinecraftComponentView(
        uid: _string(json['uid']),
        version: _string(json['version']),
        name: _string(json['name']),
        enabled: _bool(json['enabled']),
        order: _int(json['order']),
        source: _string(json['source']),
        locked: _bool(json['locked']),
        jar: _stringOrNull(json['jar']),
        mainClass: _stringOrNull(json['mainClass']),
        tweakers: _list(json['tweakers'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'uid': uid,
        'version': version,
        'name': name,
        'enabled': enabled,
        'order': order,
        'source': source,
        'locked': locked,
        'jar': jar,
        'mainClass': mainClass,
        'tweakers': tweakers,
      };
}

class MinecraftContentPackListView {
  const MinecraftContentPackListView({
    this.instance = '',
    this.kind = '',
    this.packs = const [],
  });
  final String instance;
  final String kind;
  final List<MinecraftContentPackView> packs;

  factory MinecraftContentPackListView.fromJson(Map<String, dynamic> json) =>
      MinecraftContentPackListView(
        instance: _string(json['instance']),
        kind: _string(json['kind']),
        packs: _list(json['packs'], (item) => MinecraftContentPackView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'kind': kind,
        'packs': [for (final item in packs) item.toJson()],
      };
}

class MinecraftContentPackView {
  const MinecraftContentPackView({
    this.name = '',
    this.kind = '',
    this.sizeBytes = 0,
    this.packFormat = null,
    this.description = null,
    this.enabled = false,
    this.error = null,
  });
  final String name;
  final String kind;
  final int sizeBytes;
  final int? packFormat;
  final String? description;
  final bool enabled;
  final String? error;

  factory MinecraftContentPackView.fromJson(Map<String, dynamic> json) =>
      MinecraftContentPackView(
        name: _string(json['name']),
        kind: _string(json['kind']),
        sizeBytes: _int(json['sizeBytes']),
        packFormat: _intOrNull(json['packFormat']),
        description: _stringOrNull(json['description']),
        enabled: _bool(json['enabled']),
        error: _stringOrNull(json['error']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'kind': kind,
        'sizeBytes': sizeBytes,
        'packFormat': packFormat,
        'description': description,
        'enabled': enabled,
        'error': error,
      };
}

class MinecraftCrashListView {
  const MinecraftCrashListView({
    this.instance = '',
    this.reports = const [],
  });
  final String instance;
  final List<MinecraftCrashView> reports;

  factory MinecraftCrashListView.fromJson(Map<String, dynamic> json) =>
      MinecraftCrashListView(
        instance: _string(json['instance']),
        reports: _list(json['reports'], (item) => MinecraftCrashView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'reports': [for (final item in reports) item.toJson()],
      };
}

class MinecraftCrashView {
  const MinecraftCrashView({
    this.instance = '',
    this.file = '',
    this.description = null,
    this.time = null,
    this.minecraftVersion = null,
    this.cause = null,
    this.topFrame = null,
    this.sizeBytes = 0,
    this.modifiedUtc = '',
    this.report = null,
  });
  final String instance;
  final String file;
  final String? description;
  final String? time;
  final String? minecraftVersion;
  final String? cause;
  final String? topFrame;
  final int sizeBytes;
  final String modifiedUtc;
  final String? report;

  factory MinecraftCrashView.fromJson(Map<String, dynamic> json) =>
      MinecraftCrashView(
        instance: _string(json['instance']),
        file: _string(json['file']),
        description: _stringOrNull(json['description']),
        time: _stringOrNull(json['time']),
        minecraftVersion: _stringOrNull(json['minecraftVersion']),
        cause: _stringOrNull(json['cause']),
        topFrame: _stringOrNull(json['topFrame']),
        sizeBytes: _int(json['sizeBytes']),
        modifiedUtc: _string(json['modifiedUtc']),
        report: _stringOrNull(json['report']),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'file': file,
        'description': description,
        'time': time,
        'minecraftVersion': minecraftVersion,
        'cause': cause,
        'topFrame': topFrame,
        'sizeBytes': sizeBytes,
        'modifiedUtc': modifiedUtc,
        'report': report,
      };
}

class MinecraftDefaultsView {
  const MinecraftDefaultsView({
    this.minimumMemoryMiB = 0,
    this.maximumMemoryMiB = 0,
    this.width = 0,
    this.height = 0,
    this.fullscreen = false,
    this.extraJvmArguments = const [],
    this.javaMode = '',
    this.javaTarget = null,
  });
  final int minimumMemoryMiB;
  final int maximumMemoryMiB;
  final int width;
  final int height;
  final bool fullscreen;
  final List<String> extraJvmArguments;
  final String javaMode;
  final String? javaTarget;

  factory MinecraftDefaultsView.fromJson(Map<String, dynamic> json) =>
      MinecraftDefaultsView(
        minimumMemoryMiB: _int(json['minimumMemoryMiB']),
        maximumMemoryMiB: _int(json['maximumMemoryMiB']),
        width: _int(json['width']),
        height: _int(json['height']),
        fullscreen: _bool(json['fullscreen']),
        extraJvmArguments: _list(json['extraJvmArguments'], (item) => _string(item)),
        javaMode: _string(json['javaMode']),
        javaTarget: _stringOrNull(json['javaTarget']),
      );

  Map<String, dynamic> toJson() => {
        'minimumMemoryMiB': minimumMemoryMiB,
        'maximumMemoryMiB': maximumMemoryMiB,
        'width': width,
        'height': height,
        'fullscreen': fullscreen,
        'extraJvmArguments': extraJvmArguments,
        'javaMode': javaMode,
        'javaTarget': javaTarget,
      };
}

class MinecraftInstanceArchiveExportView {
  const MinecraftInstanceArchiveExportView({
    this.instance = '',
    this.file = '',
    this.format = '',
    this.gameVersion = '',
    this.loader = null,
    this.files = 0,
    this.bytes = 0,
    this.skippedLinks = 0,
  });
  final String instance;
  final String file;
  final String format;
  final String gameVersion;
  final String? loader;
  final int files;
  final int bytes;
  final int skippedLinks;

  factory MinecraftInstanceArchiveExportView.fromJson(Map<String, dynamic> json) =>
      MinecraftInstanceArchiveExportView(
        instance: _string(json['instance']),
        file: _string(json['file']),
        format: _string(json['format']),
        gameVersion: _string(json['gameVersion']),
        loader: _stringOrNull(json['loader']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
        skippedLinks: _int(json['skippedLinks']),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'file': file,
        'format': format,
        'gameVersion': gameVersion,
        'loader': loader,
        'files': files,
        'bytes': bytes,
        'skippedLinks': skippedLinks,
      };
}

class MinecraftInstanceArchiveImportView {
  const MinecraftInstanceArchiveImportView({
    this.instance = '',
    this.name = '',
    this.source = '',
    this.gameVersion = '',
    this.loader = null,
    this.merged = false,
    this.files = 0,
    this.bytes = 0,
    this.skippedLinks = 0,
    this.warnings = const [],
  });
  final String instance;
  final String name;
  final String source;
  final String gameVersion;
  final String? loader;
  final bool merged;
  final int files;
  final int bytes;
  final int skippedLinks;
  final List<String> warnings;

  factory MinecraftInstanceArchiveImportView.fromJson(Map<String, dynamic> json) =>
      MinecraftInstanceArchiveImportView(
        instance: _string(json['instance']),
        name: _string(json['name']),
        source: _string(json['source']),
        gameVersion: _string(json['gameVersion']),
        loader: _stringOrNull(json['loader']),
        merged: _bool(json['merged']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
        skippedLinks: _int(json['skippedLinks']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'name': name,
        'source': source,
        'gameVersion': gameVersion,
        'loader': loader,
        'merged': merged,
        'files': files,
        'bytes': bytes,
        'skippedLinks': skippedLinks,
        'warnings': warnings,
      };
}

class MinecraftLogEntry {
  const MinecraftLogEntry({
    this.text = '',
    this.level = '',
  });
  final String text;
  final String level;

  factory MinecraftLogEntry.fromJson(Map<String, dynamic> json) =>
      MinecraftLogEntry(
        text: _string(json['text']),
        level: _string(json['level']),
      );

  Map<String, dynamic> toJson() => {
        'text': text,
        'level': level,
      };
}

class MinecraftLogFileView {
  const MinecraftLogFileView({
    this.name = '',
    this.sizeBytes = 0,
    this.modifiedUtc = '',
  });
  final String name;
  final int sizeBytes;
  final String modifiedUtc;

  factory MinecraftLogFileView.fromJson(Map<String, dynamic> json) =>
      MinecraftLogFileView(
        name: _string(json['name']),
        sizeBytes: _int(json['sizeBytes']),
        modifiedUtc: _string(json['modifiedUtc']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'sizeBytes': sizeBytes,
        'modifiedUtc': modifiedUtc,
      };
}

class MinecraftLogLevelCount {
  const MinecraftLogLevelCount({
    this.level = '',
    this.count = 0,
  });
  final String level;
  final int count;

  factory MinecraftLogLevelCount.fromJson(Map<String, dynamic> json) =>
      MinecraftLogLevelCount(
        level: _string(json['level']),
        count: _int(json['count']),
      );

  Map<String, dynamic> toJson() => {
        'level': level,
        'count': count,
      };
}

class MinecraftLogListView {
  const MinecraftLogListView({
    this.instance = '',
    this.files = const [],
  });
  final String instance;
  final List<MinecraftLogFileView> files;

  factory MinecraftLogListView.fromJson(Map<String, dynamic> json) =>
      MinecraftLogListView(
        instance: _string(json['instance']),
        files: _list(json['files'], (item) => MinecraftLogFileView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'files': [for (final item in files) item.toJson()],
      };
}

class MinecraftLogTailView {
  const MinecraftLogTailView({
    this.instance = '',
    this.file = '',
    this.lines = 0,
    this.truncated = false,
    this.entries = const [],
    this.levels = const [],
    this.nextCursor = 0,
  });
  final String instance;
  final String file;
  final int lines;
  final bool truncated;
  final List<MinecraftLogEntry> entries;
  final List<MinecraftLogLevelCount> levels;
  final int nextCursor;

  factory MinecraftLogTailView.fromJson(Map<String, dynamic> json) =>
      MinecraftLogTailView(
        instance: _string(json['instance']),
        file: _string(json['file']),
        lines: _int(json['lines']),
        truncated: _bool(json['truncated']),
        entries: _list(json['entries'], (item) => MinecraftLogEntry.fromJson(_object(item))),
        levels: _list(json['levels'], (item) => MinecraftLogLevelCount.fromJson(_object(item))),
        nextCursor: _int(json['nextCursor']),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'file': file,
        'lines': lines,
        'truncated': truncated,
        'entries': [for (final item in entries) item.toJson()],
        'levels': [for (final item in levels) item.toJson()],
        'nextCursor': nextCursor,
      };
}

class MinecraftPackSearchView {
  const MinecraftPackSearchView({
    this.hits = const [],
  });
  final List<ModpackSearchHit> hits;

  factory MinecraftPackSearchView.fromJson(Map<String, dynamic> json) =>
      MinecraftPackSearchView(
        hits: _list(json['hits'], (item) => ModpackSearchHit.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'hits': [for (final item in hits) item.toJson()],
      };
}

class MinecraftServerChangeView {
  const MinecraftServerChangeView({
    this.instance = '',
    this.file = '',
    this.name = '',
    this.address = '',
    this.hidden = false,
    this.acceptTextures = false,
    this.count = 0,
  });
  final String instance;
  final String file;
  final String name;
  final String address;
  final bool hidden;
  final bool acceptTextures;
  final int count;

  factory MinecraftServerChangeView.fromJson(Map<String, dynamic> json) =>
      MinecraftServerChangeView(
        instance: _string(json['instance']),
        file: _string(json['file']),
        name: _string(json['name']),
        address: _string(json['address']),
        hidden: _bool(json['hidden']),
        acceptTextures: _bool(json['acceptTextures']),
        count: _int(json['count']),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'file': file,
        'name': name,
        'address': address,
        'hidden': hidden,
        'acceptTextures': acceptTextures,
        'count': count,
      };
}

class MinecraftServerListView {
  const MinecraftServerListView({
    this.instance = '',
    this.file = '',
    this.servers = const [],
  });
  final String instance;
  final String file;
  final List<MinecraftServerView> servers;

  factory MinecraftServerListView.fromJson(Map<String, dynamic> json) =>
      MinecraftServerListView(
        instance: _string(json['instance']),
        file: _string(json['file']),
        servers: _list(json['servers'], (item) => MinecraftServerView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'file': file,
        'servers': [for (final item in servers) item.toJson()],
      };
}

class MinecraftServerView {
  const MinecraftServerView({
    this.name = '',
    this.address = '',
    this.host = '',
    this.port = 0,
    this.hidden = false,
    this.acceptTextures = false,
    this.hasIcon = false,
  });
  final String name;
  final String address;
  final String host;
  final int port;
  final bool hidden;
  final bool acceptTextures;
  final bool hasIcon;

  factory MinecraftServerView.fromJson(Map<String, dynamic> json) =>
      MinecraftServerView(
        name: _string(json['name']),
        address: _string(json['address']),
        host: _string(json['host']),
        port: _int(json['port']),
        hidden: _bool(json['hidden']),
        acceptTextures: _bool(json['acceptTextures']),
        hasIcon: _bool(json['hasIcon']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'address': address,
        'host': host,
        'port': port,
        'hidden': hidden,
        'acceptTextures': acceptTextures,
        'hasIcon': hasIcon,
      };
}

class MinecraftWorldArchiveView {
  const MinecraftWorldArchiveView({
    this.instance = '',
    this.world = '',
    this.file = '',
    this.files = 0,
    this.bytes = 0,
    this.skippedLinks = 0,
  });
  final String instance;
  final String world;
  final String file;
  final int files;
  final int bytes;
  final int skippedLinks;

  factory MinecraftWorldArchiveView.fromJson(Map<String, dynamic> json) =>
      MinecraftWorldArchiveView(
        instance: _string(json['instance']),
        world: _string(json['world']),
        file: _string(json['file']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
        skippedLinks: _int(json['skippedLinks']),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'world': world,
        'file': file,
        'files': files,
        'bytes': bytes,
        'skippedLinks': skippedLinks,
      };
}

class MinecraftWorldImportView {
  const MinecraftWorldImportView({
    this.instance = '',
    this.world = '',
    this.source = '',
    this.path = '',
  });
  final String instance;
  final String world;
  final String source;
  final String path;

  factory MinecraftWorldImportView.fromJson(Map<String, dynamic> json) =>
      MinecraftWorldImportView(
        instance: _string(json['instance']),
        world: _string(json['world']),
        source: _string(json['source']),
        path: _string(json['path']),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'world': world,
        'source': source,
        'path': path,
      };
}

class MinecraftWorldList {
  const MinecraftWorldList({
    this.instance = '',
    this.worlds = const [],
  });
  final String instance;
  final List<MinecraftWorldView> worlds;

  factory MinecraftWorldList.fromJson(Map<String, dynamic> json) =>
      MinecraftWorldList(
        instance: _string(json['instance']),
        worlds: _list(json['worlds'], (item) => MinecraftWorldView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instance': instance,
        'worlds': [for (final item in worlds) item.toJson()],
      };
}

class MinecraftWorldView {
  const MinecraftWorldView({
    this.directory = '',
    this.name = '',
    this.version = null,
    this.seed = null,
    this.gameType = null,
    this.difficulty = null,
    this.hardcore = false,
    this.lastPlayedMillis = null,
    this.sizeBytes = 0,
    this.readError = null,
  });
  final String directory;
  final String name;
  final String? version;
  final int? seed;
  final int? gameType;
  final int? difficulty;
  final bool hardcore;
  final int? lastPlayedMillis;
  final int sizeBytes;
  final String? readError;

  factory MinecraftWorldView.fromJson(Map<String, dynamic> json) =>
      MinecraftWorldView(
        directory: _string(json['directory']),
        name: _string(json['name']),
        version: _stringOrNull(json['version']),
        seed: _intOrNull(json['seed']),
        gameType: _intOrNull(json['gameType']),
        difficulty: _intOrNull(json['difficulty']),
        hardcore: _bool(json['hardcore']),
        lastPlayedMillis: _intOrNull(json['lastPlayedMillis']),
        sizeBytes: _int(json['sizeBytes']),
        readError: _stringOrNull(json['readError']),
      );

  Map<String, dynamic> toJson() => {
        'directory': directory,
        'name': name,
        'version': version,
        'seed': seed,
        'gameType': gameType,
        'difficulty': difficulty,
        'hardcore': hardcore,
        'lastPlayedMillis': lastPlayedMillis,
        'sizeBytes': sizeBytes,
        'readError': readError,
      };
}

class ModpackSearchHit {
  const ModpackSearchHit({
    this.provider = '',
    this.projectId = '',
    this.slug = '',
    this.title = '',
    this.summary = null,
    this.author = null,
    this.downloads = 0,
    this.iconUrl = null,
  });
  final String provider;
  final String projectId;
  final String slug;
  final String title;
  final String? summary;
  final String? author;
  final int downloads;
  final String? iconUrl;

  factory ModpackSearchHit.fromJson(Map<String, dynamic> json) =>
      ModpackSearchHit(
        provider: _string(json['provider']),
        projectId: _string(json['projectId']),
        slug: _string(json['slug']),
        title: _string(json['title']),
        summary: _stringOrNull(json['summary']),
        author: _stringOrNull(json['author']),
        downloads: _int(json['downloads']),
        iconUrl: _stringOrNull(json['iconUrl']),
      );

  Map<String, dynamic> toJson() => {
        'provider': provider,
        'projectId': projectId,
        'slug': slug,
        'title': title,
        'summary': summary,
        'author': author,
        'downloads': downloads,
        'iconUrl': iconUrl,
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

class NetplayHostView {
  const NetplayHostView({
    this.sessionId = '',
    this.role = '',
    this.gameId = '',
    this.operationId = '',
    this.code = null,
    this.address = null,
    this.port = 0,
    this.udpPort = null,
    this.transport = '',
    this.expiresAt = '',
    this.status = '',
  });
  final String sessionId;
  final String role;
  final String gameId;
  final String operationId;
  final String? code;
  final String? address;
  final int port;
  final int? udpPort;
  final String transport;
  final String expiresAt;
  final String status;

  factory NetplayHostView.fromJson(Map<String, dynamic> json) =>
      NetplayHostView(
        sessionId: _string(json['sessionId']),
        role: _string(json['role']),
        gameId: _string(json['gameId']),
        operationId: _string(json['operationId']),
        code: _stringOrNull(json['code']),
        address: _stringOrNull(json['address']),
        port: _int(json['port']),
        udpPort: _intOrNull(json['udpPort']),
        transport: _string(json['transport']),
        expiresAt: _string(json['expiresAt']),
        status: _string(json['status']),
      );

  Map<String, dynamic> toJson() => {
        'sessionId': sessionId,
        'role': role,
        'gameId': gameId,
        'operationId': operationId,
        'code': code,
        'address': address,
        'port': port,
        'udpPort': udpPort,
        'transport': transport,
        'expiresAt': expiresAt,
        'status': status,
      };
}

class NetplayJoinView {
  const NetplayJoinView({
    this.sessionId = '',
    this.role = '',
    this.gameId = '',
    this.operationId = '',
    this.address = '',
    this.port = 0,
    this.udpPort = null,
    this.transport = '',
    this.expiresAt = '',
    this.status = '',
  });
  final String sessionId;
  final String role;
  final String gameId;
  final String operationId;
  final String address;
  final int port;
  final int? udpPort;
  final String transport;
  final String expiresAt;
  final String status;

  factory NetplayJoinView.fromJson(Map<String, dynamic> json) =>
      NetplayJoinView(
        sessionId: _string(json['sessionId']),
        role: _string(json['role']),
        gameId: _string(json['gameId']),
        operationId: _string(json['operationId']),
        address: _string(json['address']),
        port: _int(json['port']),
        udpPort: _intOrNull(json['udpPort']),
        transport: _string(json['transport']),
        expiresAt: _string(json['expiresAt']),
        status: _string(json['status']),
      );

  Map<String, dynamic> toJson() => {
        'sessionId': sessionId,
        'role': role,
        'gameId': gameId,
        'operationId': operationId,
        'address': address,
        'port': port,
        'udpPort': udpPort,
        'transport': transport,
        'expiresAt': expiresAt,
        'status': status,
      };
}

class NetplayLeaveView {
  const NetplayLeaveView({
    this.stopped = 0,
    this.cleared = 0,
  });
  final int stopped;
  final int cleared;

  factory NetplayLeaveView.fromJson(Map<String, dynamic> json) =>
      NetplayLeaveView(
        stopped: _int(json['stopped']),
        cleared: _int(json['cleared']),
      );

  Map<String, dynamic> toJson() => {
        'stopped': stopped,
        'cleared': cleared,
      };
}

class NetplayPeerActionView {
  const NetplayPeerActionView({
    this.action = '',
    this.outcome = '',
    this.sessionId = '',
    this.guest = '',
  });
  final String action;
  final String outcome;
  final String sessionId;
  final String guest;

  factory NetplayPeerActionView.fromJson(Map<String, dynamic> json) =>
      NetplayPeerActionView(
        action: _string(json['action']),
        outcome: _string(json['outcome']),
        sessionId: _string(json['sessionId']),
        guest: _string(json['guest']),
      );

  Map<String, dynamic> toJson() => {
        'action': action,
        'outcome': outcome,
        'sessionId': sessionId,
        'guest': guest,
      };
}

class NetplayPeerView {
  const NetplayPeerView({
    this.id = '',
    this.state = '',
    this.connected = false,
  });
  final String id;
  final String state;
  final bool connected;

  factory NetplayPeerView.fromJson(Map<String, dynamic> json) =>
      NetplayPeerView(
        id: _string(json['id']),
        state: _string(json['state']),
        connected: _bool(json['connected']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'state': state,
        'connected': connected,
      };
}

class NetplaySessionView {
  const NetplaySessionView({
    this.sessionId = '',
    this.role = '',
    this.gameId = '',
    this.operationId = '',
    this.code = null,
    this.address = null,
    this.port = 0,
    this.udpPort = null,
    this.expiresAt = '',
    this.status = '',
    this.error = null,
    this.rttMs = null,
    this.path = null,
    this.relay = null,
    this.sentBytes = null,
    this.receivedBytes = null,
    this.lostPackets = null,
    this.connections = null,
    this.telemetryAt = null,
    this.peers = null,
    this.connectionState = null,
    this.reconnects = null,
  });
  final String sessionId;
  final String role;
  final String gameId;
  final String operationId;
  final String? code;
  final String? address;
  final int port;
  final int? udpPort;
  final String expiresAt;
  final String status;
  final String? error;
  final int? rttMs;
  final String? path;
  final String? relay;
  final int? sentBytes;
  final int? receivedBytes;
  final int? lostPackets;
  final int? connections;
  final String? telemetryAt;
  final List<NetplayPeerView>? peers;
  final String? connectionState;
  final int? reconnects;

  factory NetplaySessionView.fromJson(Map<String, dynamic> json) =>
      NetplaySessionView(
        sessionId: _string(json['sessionId']),
        role: _string(json['role']),
        gameId: _string(json['gameId']),
        operationId: _string(json['operationId']),
        code: _stringOrNull(json['code']),
        address: _stringOrNull(json['address']),
        port: _int(json['port']),
        udpPort: _intOrNull(json['udpPort']),
        expiresAt: _string(json['expiresAt']),
        status: _string(json['status']),
        error: _stringOrNull(json['error']),
        rttMs: _intOrNull(json['rttMs']),
        path: _stringOrNull(json['path']),
        relay: _stringOrNull(json['relay']),
        sentBytes: _intOrNull(json['sentBytes']),
        receivedBytes: _intOrNull(json['receivedBytes']),
        lostPackets: _intOrNull(json['lostPackets']),
        connections: _intOrNull(json['connections']),
        telemetryAt: _stringOrNull(json['telemetryAt']),
        peers: json['peers'] == null ? null : _list(json['peers'], (item) => NetplayPeerView.fromJson(_object(item))),
        connectionState: _stringOrNull(json['connectionState']),
        reconnects: _intOrNull(json['reconnects']),
      );

  Map<String, dynamic> toJson() => {
        'sessionId': sessionId,
        'role': role,
        'gameId': gameId,
        'operationId': operationId,
        'code': code,
        'address': address,
        'port': port,
        'udpPort': udpPort,
        'expiresAt': expiresAt,
        'status': status,
        'error': error,
        'rttMs': rttMs,
        'path': path,
        'relay': relay,
        'sentBytes': sentBytes,
        'receivedBytes': receivedBytes,
        'lostPackets': lostPackets,
        'connections': connections,
        'telemetryAt': telemetryAt,
        'peers': [for (final item in peers ?? const []) item.toJson()],
        'connectionState': connectionState,
        'reconnects': reconnects,
      };
}

class NetplaySessionsView {
  const NetplaySessionsView({
    this.sessions = const [],
  });
  final List<NetplaySessionView> sessions;

  factory NetplaySessionsView.fromJson(Map<String, dynamic> json) =>
      NetplaySessionsView(
        sessions: _list(json['sessions'], (item) => NetplaySessionView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'sessions': [for (final item in sessions) item.toJson()],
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

class PrefixComponentStatus {
  const PrefixComponentStatus({
    this.gameId = '',
    this.profileId = '',
    this.prefix = null,
    this.prefixExists = false,
    this.initialized = false,
    this.arch = null,
    this.components = const [],
    this.dllOverrides = const [],
    this.summary = '',
  });
  final String gameId;
  final String profileId;
  final String? prefix;
  final bool prefixExists;
  final bool initialized;
  final String? arch;
  final List<PrefixComponentView> components;
  final List<String> dllOverrides;
  final String summary;

  factory PrefixComponentStatus.fromJson(Map<String, dynamic> json) =>
      PrefixComponentStatus(
        gameId: _string(json['gameId']),
        profileId: _string(json['profileId']),
        prefix: _stringOrNull(json['prefix']),
        prefixExists: _bool(json['prefixExists']),
        initialized: _bool(json['initialized']),
        arch: _stringOrNull(json['arch']),
        components: _list(json['components'], (item) => PrefixComponentView.fromJson(_object(item))),
        dllOverrides: _list(json['dllOverrides'], (item) => _string(item)),
        summary: _string(json['summary']),
      );

  Map<String, dynamic> toJson() => {
        'gameId': gameId,
        'profileId': profileId,
        'prefix': prefix,
        'prefixExists': prefixExists,
        'initialized': initialized,
        'arch': arch,
        'components': [for (final item in components) item.toJson()],
        'dllOverrides': dllOverrides,
        'summary': summary,
      };
}

class PrefixComponentView {
  const PrefixComponentView({
    this.kind = '',
    this.componentId = '',
    this.version = '',
    this.files = 0,
    this.appliedAt = '',
  });
  final String kind;
  final String componentId;
  final String version;
  final int files;
  final String appliedAt;

  factory PrefixComponentView.fromJson(Map<String, dynamic> json) =>
      PrefixComponentView(
        kind: _string(json['kind']),
        componentId: _string(json['componentId']),
        version: _string(json['version']),
        files: _int(json['files']),
        appliedAt: _string(json['appliedAt']),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'componentId': componentId,
        'version': version,
        'files': files,
        'appliedAt': appliedAt,
      };
}

class PrefixToolResult {
  const PrefixToolResult({
    this.action = '',
    this.gameId = '',
    this.profileId = '',
    this.tool = '',
    this.prefix = null,
    this.command = null,
    this.preview = false,
    this.processId = null,
    this.exitCode = null,
    this.errorCode = null,
    this.error = null,
    this.next = null,
  });
  final String action;
  final String gameId;
  final String profileId;
  final String tool;
  final String? prefix;
  final String? command;
  final bool preview;
  final String? processId;
  final int? exitCode;
  final String? errorCode;
  final String? error;
  final String? next;

  factory PrefixToolResult.fromJson(Map<String, dynamic> json) =>
      PrefixToolResult(
        action: _string(json['action']),
        gameId: _string(json['gameId']),
        profileId: _string(json['profileId']),
        tool: _string(json['tool']),
        prefix: _stringOrNull(json['prefix']),
        command: _stringOrNull(json['command']),
        preview: _bool(json['preview']),
        processId: _stringOrNull(json['processId']),
        exitCode: _intOrNull(json['exitCode']),
        errorCode: _stringOrNull(json['errorCode']),
        error: _stringOrNull(json['error']),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'action': action,
        'gameId': gameId,
        'profileId': profileId,
        'tool': tool,
        'prefix': prefix,
        'command': command,
        'preview': preview,
        'processId': processId,
        'exitCode': exitCode,
        'errorCode': errorCode,
        'error': error,
        'next': next,
      };
}

class ProtonActionResult {
  const ProtonActionResult({
    this.succeeded = false,
    this.action = '',
    this.id = '',
    this.path = null,
    this.changed = false,
    this.detail = '',
  });
  final bool succeeded;
  final String action;
  final String id;
  final String? path;
  final bool changed;
  final String detail;

  factory ProtonActionResult.fromJson(Map<String, dynamic> json) =>
      ProtonActionResult(
        succeeded: _bool(json['succeeded']),
        action: _string(json['action']),
        id: _string(json['id']),
        path: _stringOrNull(json['path']),
        changed: _bool(json['changed']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'succeeded': succeeded,
        'action': action,
        'id': id,
        'path': path,
        'changed': changed,
        'detail': detail,
      };
}

class ProtonCacheCleanResult {
  const ProtonCacheCleanResult({
    this.preview = false,
    this.files = 0,
    this.bytes = 0,
    this.path = '',
    this.detail = '',
  });
  final bool preview;
  final int files;
  final int bytes;
  final String path;
  final String detail;

  factory ProtonCacheCleanResult.fromJson(Map<String, dynamic> json) =>
      ProtonCacheCleanResult(
        preview: _bool(json['preview']),
        files: _int(json['files']),
        bytes: _int(json['bytes']),
        path: _string(json['path']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'preview': preview,
        'files': files,
        'bytes': bytes,
        'path': path,
        'detail': detail,
      };
}

class ProtonCatalogEntry {
  const ProtonCatalogEntry({
    this.id = '',
    this.displayName = '',
    this.folder = '',
    this.channel = '',
    this.version = '',
    this.url = '',
    this.sha512 = '',
    this.bytes = 0,
    this.provider = '',
    this.architecture = '',
  });
  final String id;
  final String displayName;
  final String folder;
  final String channel;
  final String version;
  final String url;
  final String sha512;
  final int bytes;
  final String provider;
  final String architecture;

  factory ProtonCatalogEntry.fromJson(Map<String, dynamic> json) =>
      ProtonCatalogEntry(
        id: _string(json['id']),
        displayName: _string(json['displayName']),
        folder: _string(json['folder']),
        channel: _string(json['channel']),
        version: _string(json['version']),
        url: _string(json['url']),
        sha512: _string(json['sha512']),
        bytes: _int(json['bytes']),
        provider: _string(json['provider']),
        architecture: _string(json['architecture']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'displayName': displayName,
        'folder': folder,
        'channel': channel,
        'version': version,
        'url': url,
        'sha512': sha512,
        'bytes': bytes,
        'provider': provider,
        'architecture': architecture,
      };
}

class ProtonCatalogRefreshResult {
  const ProtonCatalogRefreshResult({
    this.preview = false,
    this.source = '',
    this.path = null,
    this.entries = 0,
    this.detail = '',
  });
  final bool preview;
  final String source;
  final String? path;
  final int entries;
  final String detail;

  factory ProtonCatalogRefreshResult.fromJson(Map<String, dynamic> json) =>
      ProtonCatalogRefreshResult(
        preview: _bool(json['preview']),
        source: _string(json['source']),
        path: _stringOrNull(json['path']),
        entries: _int(json['entries']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'preview': preview,
        'source': source,
        'path': path,
        'entries': entries,
        'detail': detail,
      };
}

class ProtonCatalogResetResult {
  const ProtonCatalogResetResult({
    this.removed = false,
    this.path = '',
    this.detail = '',
  });
  final bool removed;
  final String path;
  final String detail;

  factory ProtonCatalogResetResult.fromJson(Map<String, dynamic> json) =>
      ProtonCatalogResetResult(
        removed: _bool(json['removed']),
        path: _string(json['path']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'removed': removed,
        'path': path,
        'detail': detail,
      };
}

class ProtonCatalogView {
  const ProtonCatalogView({
    this.entries = const [],
    this.source = '',
  });
  final List<ProtonCatalogEntry> entries;
  final String source;

  factory ProtonCatalogView.fromJson(Map<String, dynamic> json) =>
      ProtonCatalogView(
        entries: _list(json['entries'], (item) => ProtonCatalogEntry.fromJson(_object(item))),
        source: _string(json['source']),
      );

  Map<String, dynamic> toJson() => {
        'entries': [for (final item in entries) item.toJson()],
        'source': source,
      };
}

class ProtonGameView {
  const ProtonGameView({
    this.appId = 0,
    this.name = '',
    this.installState = '',
    this.compatTool = null,
    this.global = false,
    this.toolInstalled = null,
    this.launchOptions = null,
  });
  final int appId;
  final String name;
  final String installState;
  final String? compatTool;
  final bool global;
  final bool? toolInstalled;
  final String? launchOptions;

  factory ProtonGameView.fromJson(Map<String, dynamic> json) =>
      ProtonGameView(
        appId: _int(json['appId']),
        name: _string(json['name']),
        installState: _string(json['installState']),
        compatTool: _stringOrNull(json['compatTool']),
        global: _bool(json['global']),
        toolInstalled: _boolOrNull(json['toolInstalled']),
        launchOptions: _stringOrNull(json['launchOptions']),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'name': name,
        'installState': installState,
        'compatTool': compatTool,
        'global': global,
        'toolInstalled': toolInstalled,
        'launchOptions': launchOptions,
      };
}

class ProtonGamesView {
  const ProtonGamesView({
    this.steamFound = false,
    this.steamRoot = null,
    this.games = const [],
  });
  final bool steamFound;
  final String? steamRoot;
  final List<ProtonGameView> games;

  factory ProtonGamesView.fromJson(Map<String, dynamic> json) =>
      ProtonGamesView(
        steamFound: _bool(json['steamFound']),
        steamRoot: _stringOrNull(json['steamRoot']),
        games: _list(json['games'], (item) => ProtonGameView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'steamFound': steamFound,
        'steamRoot': steamRoot,
        'games': [for (final item in games) item.toJson()],
      };
}

class ProtonLaunchOptionToken {
  const ProtonLaunchOptionToken({
    this.text = '',
    this.kind = '',
    this.key = null,
    this.value = null,
    this.known = false,
    this.description = null,
  });
  final String text;
  final String kind;
  final String? key;
  final String? value;
  final bool known;
  final String? description;

  factory ProtonLaunchOptionToken.fromJson(Map<String, dynamic> json) =>
      ProtonLaunchOptionToken(
        text: _string(json['text']),
        kind: _string(json['kind']),
        key: _stringOrNull(json['key']),
        value: _stringOrNull(json['value']),
        known: _bool(json['known']),
        description: _stringOrNull(json['description']),
      );

  Map<String, dynamic> toJson() => {
        'text': text,
        'kind': kind,
        'key': key,
        'value': value,
        'known': known,
        'description': description,
      };
}

class ProtonLaunchOptionsBatchView {
  const ProtonLaunchOptionsBatchView({
    this.preview = false,
    this.items = const [],
  });
  final bool preview;
  final List<ProtonLaunchOptionsResult> items;

  factory ProtonLaunchOptionsBatchView.fromJson(Map<String, dynamic> json) =>
      ProtonLaunchOptionsBatchView(
        preview: _bool(json['preview']),
        items: _list(json['items'], (item) => ProtonLaunchOptionsResult.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'preview': preview,
        'items': [for (final item in items) item.toJson()],
      };
}

class ProtonLaunchOptionsResult {
  const ProtonLaunchOptionsResult({
    this.appId = 0,
    this.userId = '',
    this.before = null,
    this.after = null,
    this.changed = false,
    this.configPath = '',
    this.backupPath = null,
    this.preview = false,
    this.detail = '',
    this.tokens = null,
    this.warnings = null,
    this.commandPreview = null,
  });
  final int appId;
  final String userId;
  final String? before;
  final String? after;
  final bool changed;
  final String configPath;
  final String? backupPath;
  final bool preview;
  final String detail;
  final List<ProtonLaunchOptionToken>? tokens;
  final List<String>? warnings;
  final String? commandPreview;

  factory ProtonLaunchOptionsResult.fromJson(Map<String, dynamic> json) =>
      ProtonLaunchOptionsResult(
        appId: _int(json['appId']),
        userId: _string(json['userId']),
        before: _stringOrNull(json['before']),
        after: _stringOrNull(json['after']),
        changed: _bool(json['changed']),
        configPath: _string(json['configPath']),
        backupPath: _stringOrNull(json['backupPath']),
        preview: _bool(json['preview']),
        detail: _string(json['detail']),
        tokens: json['tokens'] == null ? null : _list(json['tokens'], (item) => ProtonLaunchOptionToken.fromJson(_object(item))),
        warnings: json['warnings'] == null ? null : _list(json['warnings'], (item) => _string(item)),
        commandPreview: _stringOrNull(json['commandPreview']),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'userId': userId,
        'before': before,
        'after': after,
        'changed': changed,
        'configPath': configPath,
        'backupPath': backupPath,
        'preview': preview,
        'detail': detail,
        'tokens': [for (final item in tokens ?? const []) item.toJson()],
        'warnings': warnings,
        'commandPreview': commandPreview,
      };
}

class ProtonMappingBatchView {
  const ProtonMappingBatchView({
    this.preview = false,
    this.items = const [],
  });
  final bool preview;
  final List<ProtonMappingResult> items;

  factory ProtonMappingBatchView.fromJson(Map<String, dynamic> json) =>
      ProtonMappingBatchView(
        preview: _bool(json['preview']),
        items: _list(json['items'], (item) => ProtonMappingResult.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'preview': preview,
        'items': [for (final item in items) item.toJson()],
      };
}

class ProtonMappingResult {
  const ProtonMappingResult({
    this.appId = 0,
    this.global = false,
    this.tool = null,
    this.previousTool = null,
    this.changed = false,
    this.configPath = '',
    this.backupPath = null,
    this.preview = false,
    this.detail = '',
  });
  final int appId;
  final bool global;
  final String? tool;
  final String? previousTool;
  final bool changed;
  final String configPath;
  final String? backupPath;
  final bool preview;
  final String detail;

  factory ProtonMappingResult.fromJson(Map<String, dynamic> json) =>
      ProtonMappingResult(
        appId: _int(json['appId']),
        global: _bool(json['global']),
        tool: _stringOrNull(json['tool']),
        previousTool: _stringOrNull(json['previousTool']),
        changed: _bool(json['changed']),
        configPath: _string(json['configPath']),
        backupPath: _stringOrNull(json['backupPath']),
        preview: _bool(json['preview']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'global': global,
        'tool': tool,
        'previousTool': previousTool,
        'changed': changed,
        'configPath': configPath,
        'backupPath': backupPath,
        'preview': preview,
        'detail': detail,
      };
}

class ProtonToolView {
  const ProtonToolView({
    this.name = '',
    this.folder = '',
    this.mappingName = '',
    this.source = '',
    this.version = null,
    this.path = null,
    this.managed = false,
    this.catalogId = null,
    this.updateAvailable = false,
    this.architecture = '',
  });
  final String name;
  final String folder;
  final String mappingName;
  final String source;
  final String? version;
  final String? path;
  final bool managed;
  final String? catalogId;
  final bool updateAvailable;
  final String architecture;

  factory ProtonToolView.fromJson(Map<String, dynamic> json) =>
      ProtonToolView(
        name: _string(json['name']),
        folder: _string(json['folder']),
        mappingName: _string(json['mappingName']),
        source: _string(json['source']),
        version: _stringOrNull(json['version']),
        path: _stringOrNull(json['path']),
        managed: _bool(json['managed']),
        catalogId: _stringOrNull(json['catalogId']),
        updateAvailable: _bool(json['updateAvailable']),
        architecture: _string(json['architecture']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'folder': folder,
        'mappingName': mappingName,
        'source': source,
        'version': version,
        'path': path,
        'managed': managed,
        'catalogId': catalogId,
        'updateAvailable': updateAvailable,
        'architecture': architecture,
      };
}

class ProtonToolsView {
  const ProtonToolsView({
    this.tools = const [],
    this.steamFound = false,
    this.steamRoot = null,
    this.toolsRoot = '',
  });
  final List<ProtonToolView> tools;
  final bool steamFound;
  final String? steamRoot;
  final String toolsRoot;

  factory ProtonToolsView.fromJson(Map<String, dynamic> json) =>
      ProtonToolsView(
        tools: _list(json['tools'], (item) => ProtonToolView.fromJson(_object(item))),
        steamFound: _bool(json['steamFound']),
        steamRoot: _stringOrNull(json['steamRoot']),
        toolsRoot: _string(json['toolsRoot']),
      );

  Map<String, dynamic> toJson() => {
        'tools': [for (final item in tools) item.toJson()],
        'steamFound': steamFound,
        'steamRoot': steamRoot,
        'toolsRoot': toolsRoot,
      };
}

class ProtonUpdateView {
  const ProtonUpdateView({
    this.preview = false,
    this.items = const [],
  });
  final bool preview;
  final List<ProtonActionResult> items;

  factory ProtonUpdateView.fromJson(Map<String, dynamic> json) =>
      ProtonUpdateView(
        preview: _bool(json['preview']),
        items: _list(json['items'], (item) => ProtonActionResult.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'preview': preview,
        'items': [for (final item in items) item.toJson()],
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

class RimWorldDependency {
  const RimWorldDependency({
    this.packageId = '',
    this.displayName = null,
    this.workshopId = null,
    this.alternativePackageIds = null,
    this.allPackageIds = const [],
  });
  final String packageId;
  final String? displayName;
  final int? workshopId;
  final List<String>? alternativePackageIds;
  final List<String> allPackageIds;

  factory RimWorldDependency.fromJson(Map<String, dynamic> json) =>
      RimWorldDependency(
        packageId: _string(json['packageId']),
        displayName: _stringOrNull(json['displayName']),
        workshopId: _intOrNull(json['workshopId']),
        alternativePackageIds: json['alternativePackageIds'] == null ? null : _list(json['alternativePackageIds'], (item) => _string(item)),
        allPackageIds: _list(json['allPackageIds'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'packageId': packageId,
        'displayName': displayName,
        'workshopId': workshopId,
        'alternativePackageIds': alternativePackageIds,
        'allPackageIds': allPackageIds,
      };
}

class RimWorldDependencyEntry {
  const RimWorldDependencyEntry({
    this.packageId = '',
    this.displayName = null,
    this.workshopId = null,
    this.alternativePackageIds = const [],
    this.requiredBy = const [],
    this.installed = false,
    this.active = false,
    this.path = null,
    this.downloadable = false,
    this.installCommand = null,
  });
  final String packageId;
  final String? displayName;
  final int? workshopId;
  final List<String> alternativePackageIds;
  final List<String> requiredBy;
  final bool installed;
  final bool active;
  final String? path;
  final bool downloadable;
  final String? installCommand;

  factory RimWorldDependencyEntry.fromJson(Map<String, dynamic> json) =>
      RimWorldDependencyEntry(
        packageId: _string(json['packageId']),
        displayName: _stringOrNull(json['displayName']),
        workshopId: _intOrNull(json['workshopId']),
        alternativePackageIds: _list(json['alternativePackageIds'], (item) => _string(item)),
        requiredBy: _list(json['requiredBy'], (item) => _string(item)),
        installed: _bool(json['installed']),
        active: _bool(json['active']),
        path: _stringOrNull(json['path']),
        downloadable: _bool(json['downloadable']),
        installCommand: _stringOrNull(json['installCommand']),
      );

  Map<String, dynamic> toJson() => {
        'packageId': packageId,
        'displayName': displayName,
        'workshopId': workshopId,
        'alternativePackageIds': alternativePackageIds,
        'requiredBy': requiredBy,
        'installed': installed,
        'active': active,
        'path': path,
        'downloadable': downloadable,
        'installCommand': installCommand,
      };
}

class RimWorldDependencyView {
  const RimWorldDependencyView({
    this.missing = const [],
    this.inactive = const [],
    this.satisfied = const [],
    this.diagnostics = const [],
    this.downloadable = const [],
    this.next = '',
  });
  final List<RimWorldDependencyEntry> missing;
  final List<RimWorldDependencyEntry> inactive;
  final List<RimWorldDependencyEntry> satisfied;
  final List<RimWorldDiagnostic> diagnostics;
  final List<RimWorldDependencyEntry> downloadable;
  final String next;

  factory RimWorldDependencyView.fromJson(Map<String, dynamic> json) =>
      RimWorldDependencyView(
        missing: _list(json['missing'], (item) => RimWorldDependencyEntry.fromJson(_object(item))),
        inactive: _list(json['inactive'], (item) => RimWorldDependencyEntry.fromJson(_object(item))),
        satisfied: _list(json['satisfied'], (item) => RimWorldDependencyEntry.fromJson(_object(item))),
        diagnostics: _list(json['diagnostics'], (item) => RimWorldDiagnostic.fromJson(_object(item))),
        downloadable: _list(json['downloadable'], (item) => RimWorldDependencyEntry.fromJson(_object(item))),
        next: _string(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'missing': [for (final item in missing) item.toJson()],
        'inactive': [for (final item in inactive) item.toJson()],
        'satisfied': [for (final item in satisfied) item.toJson()],
        'diagnostics': [for (final item in diagnostics) item.toJson()],
        'downloadable': [for (final item in downloadable) item.toJson()],
        'next': next,
      };
}

class RimWorldDiagnostic {
  const RimWorldDiagnostic({
    this.code = '',
    this.severity = '',
    this.message = '',
    this.packageId = null,
    this.paths = null,
  });
  final String code;
  final String severity;
  final String message;
  final String? packageId;
  final List<String>? paths;

  factory RimWorldDiagnostic.fromJson(Map<String, dynamic> json) =>
      RimWorldDiagnostic(
        code: _string(json['code']),
        severity: _string(json['severity']),
        message: _string(json['message']),
        packageId: _stringOrNull(json['packageId']),
        paths: json['paths'] == null ? null : _list(json['paths'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'code': code,
        'severity': severity,
        'message': message,
        'packageId': packageId,
        'paths': paths,
      };
}

class RimWorldDlcContent {
  const RimWorldDlcContent({
    this.steamAppId = null,
    this.name = '',
    this.steamRecorded = false,
    this.contentPresent = false,
    this.directory = null,
  });
  final int? steamAppId;
  final String name;
  final bool steamRecorded;
  final bool contentPresent;
  final String? directory;

  factory RimWorldDlcContent.fromJson(Map<String, dynamic> json) =>
      RimWorldDlcContent(
        steamAppId: _intOrNull(json['steamAppId']),
        name: _string(json['name']),
        steamRecorded: _bool(json['steamRecorded']),
        contentPresent: _bool(json['contentPresent']),
        directory: _stringOrNull(json['directory']),
      );

  Map<String, dynamic> toJson() => {
        'steamAppId': steamAppId,
        'name': name,
        'steamRecorded': steamRecorded,
        'contentPresent': contentPresent,
        'directory': directory,
      };
}

class RimWorldImportView {
  const RimWorldImportView({
    this.source = '',
    this.targetDir = '',
    this.packageId = '',
    this.name = '',
    this.extracted = false,
  });
  final String source;
  final String targetDir;
  final String packageId;
  final String name;
  final bool extracted;

  factory RimWorldImportView.fromJson(Map<String, dynamic> json) =>
      RimWorldImportView(
        source: _string(json['source']),
        targetDir: _string(json['targetDir']),
        packageId: _string(json['packageId']),
        name: _string(json['name']),
        extracted: _bool(json['extracted']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'targetDir': targetDir,
        'packageId': packageId,
        'name': name,
        'extracted': extracted,
      };
}

class RimWorldMod {
  const RimWorldMod({
    this.name = '',
    this.author = null,
    this.packageId = '',
    this.modVersion = null,
    this.supportedVersions = const [],
    this.dependencies = const [],
    this.loadAfter = const [],
    this.loadBefore = const [],
    this.forceLoadAfter = const [],
    this.forceLoadBefore = const [],
    this.incompatibleWith = const [],
    this.source = '',
    this.path = '',
    this.publishedFileId = null,
    this.active = false,
    this.dependencyDetails = const [],
    this.authors = const [],
    this.url = null,
    this.description = null,
    this.supportedVersionText = null,
  });
  final String name;
  final String? author;
  final String packageId;
  final String? modVersion;
  final List<String> supportedVersions;
  final List<String> dependencies;
  final List<String> loadAfter;
  final List<String> loadBefore;
  final List<String> forceLoadAfter;
  final List<String> forceLoadBefore;
  final List<String> incompatibleWith;
  final String source;
  final String path;
  final int? publishedFileId;
  final bool active;
  final List<RimWorldDependency> dependencyDetails;
  final List<String> authors;
  final String? url;
  final String? description;
  final String? supportedVersionText;

  factory RimWorldMod.fromJson(Map<String, dynamic> json) =>
      RimWorldMod(
        name: _string(json['name']),
        author: _stringOrNull(json['author']),
        packageId: _string(json['packageId']),
        modVersion: _stringOrNull(json['modVersion']),
        supportedVersions: _list(json['supportedVersions'], (item) => _string(item)),
        dependencies: _list(json['dependencies'], (item) => _string(item)),
        loadAfter: _list(json['loadAfter'], (item) => _string(item)),
        loadBefore: _list(json['loadBefore'], (item) => _string(item)),
        forceLoadAfter: _list(json['forceLoadAfter'], (item) => _string(item)),
        forceLoadBefore: _list(json['forceLoadBefore'], (item) => _string(item)),
        incompatibleWith: _list(json['incompatibleWith'], (item) => _string(item)),
        source: _string(json['source']),
        path: _string(json['path']),
        publishedFileId: _intOrNull(json['publishedFileId']),
        active: _bool(json['active']),
        dependencyDetails: _list(json['dependencyDetails'], (item) => RimWorldDependency.fromJson(_object(item))),
        authors: _list(json['authors'], (item) => _string(item)),
        url: _stringOrNull(json['url']),
        description: _stringOrNull(json['description']),
        supportedVersionText: _stringOrNull(json['supportedVersionText']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'author': author,
        'packageId': packageId,
        'modVersion': modVersion,
        'supportedVersions': supportedVersions,
        'dependencies': dependencies,
        'loadAfter': loadAfter,
        'loadBefore': loadBefore,
        'forceLoadAfter': forceLoadAfter,
        'forceLoadBefore': forceLoadBefore,
        'incompatibleWith': incompatibleWith,
        'source': source,
        'path': path,
        'publishedFileId': publishedFileId,
        'active': active,
        'dependencyDetails': [for (final item in dependencyDetails) item.toJson()],
        'authors': authors,
        'url': url,
        'description': description,
        'supportedVersionText': supportedVersionText,
      };
}

class RimWorldModsView {
  const RimWorldModsView({
    this.mods = const [],
    this.total = 0,
    this.issues = const [],
    this.includeInactive = false,
    this.query = null,
    this.warnings = const [],
    this.autoEnabled = const [],
  });
  final List<RimWorldMod> mods;
  final int total;
  final List<RimWorldDiagnostic> issues;
  final bool includeInactive;
  final String? query;
  final List<RimWorldDiagnostic> warnings;
  final List<String> autoEnabled;

  factory RimWorldModsView.fromJson(Map<String, dynamic> json) =>
      RimWorldModsView(
        mods: _list(json['mods'], (item) => RimWorldMod.fromJson(_object(item))),
        total: _int(json['total']),
        issues: _list(json['issues'], (item) => RimWorldDiagnostic.fromJson(_object(item))),
        includeInactive: _bool(json['includeInactive']),
        query: _stringOrNull(json['query']),
        warnings: _list(json['warnings'], (item) => RimWorldDiagnostic.fromJson(_object(item))),
        autoEnabled: _list(json['autoEnabled'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'mods': [for (final item in mods) item.toJson()],
        'total': total,
        'issues': [for (final item in issues) item.toJson()],
        'includeInactive': includeInactive,
        'query': query,
        'warnings': [for (final item in warnings) item.toJson()],
        'autoEnabled': autoEnabled,
      };
}

class RimWorldPlayView {
  const RimWorldPlayView({
    this.action = '',
    this.preview = false,
    this.launched = false,
    this.program = null,
    this.arguments = const [],
    this.steamFallback = null,
    this.error = null,
  });
  final String action;
  final bool preview;
  final bool launched;
  final String? program;
  final List<String> arguments;
  final String? steamFallback;
  final String? error;

  factory RimWorldPlayView.fromJson(Map<String, dynamic> json) =>
      RimWorldPlayView(
        action: _string(json['action']),
        preview: _bool(json['preview']),
        launched: _bool(json['launched']),
        program: _stringOrNull(json['program']),
        arguments: _list(json['arguments'], (item) => _string(item)),
        steamFallback: _stringOrNull(json['steamFallback']),
        error: _stringOrNull(json['error']),
      );

  Map<String, dynamic> toJson() => {
        'action': action,
        'preview': preview,
        'launched': launched,
        'program': program,
        'arguments': arguments,
        'steamFallback': steamFallback,
        'error': error,
      };
}

class RimWorldProfile {
  const RimWorldProfile({
    this.schemaVersion = 0,
    this.name = '',
    this.gameVersion = null,
    this.savedAt = '',
    this.activeMods = const [],
  });
  final int schemaVersion;
  final String name;
  final String? gameVersion;
  final String savedAt;
  final List<String> activeMods;

  factory RimWorldProfile.fromJson(Map<String, dynamic> json) =>
      RimWorldProfile(
        schemaVersion: _int(json['schemaVersion']),
        name: _string(json['name']),
        gameVersion: _stringOrNull(json['gameVersion']),
        savedAt: _string(json['savedAt']),
        activeMods: _list(json['activeMods'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'schemaVersion': schemaVersion,
        'name': name,
        'gameVersion': gameVersion,
        'savedAt': savedAt,
        'activeMods': activeMods,
      };
}

class RimWorldProfileSummary {
  const RimWorldProfileSummary({
    this.name = '',
    this.gameVersion = null,
    this.savedAt = '',
    this.modCount = 0,
    this.path = '',
  });
  final String name;
  final String? gameVersion;
  final String savedAt;
  final int modCount;
  final String path;

  factory RimWorldProfileSummary.fromJson(Map<String, dynamic> json) =>
      RimWorldProfileSummary(
        name: _string(json['name']),
        gameVersion: _stringOrNull(json['gameVersion']),
        savedAt: _string(json['savedAt']),
        modCount: _int(json['modCount']),
        path: _string(json['path']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'gameVersion': gameVersion,
        'savedAt': savedAt,
        'modCount': modCount,
        'path': path,
      };
}

class RimWorldProfileView {
  const RimWorldProfileView({
    this.action = '',
    required this.profile,
    this.path = '',
    this.missingMods = const [],
    this.findings = const [],
  });
  final String action;
  final RimWorldProfile profile;
  final String path;
  final List<String> missingMods;
  final List<RimWorldDiagnostic> findings;

  factory RimWorldProfileView.fromJson(Map<String, dynamic> json) =>
      RimWorldProfileView(
        action: _string(json['action']),
        profile: RimWorldProfile.fromJson(_object(json['profile'])),
        path: _string(json['path']),
        missingMods: _list(json['missingMods'], (item) => _string(item)),
        findings: _list(json['findings'], (item) => RimWorldDiagnostic.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'action': action,
        'profile': profile.toJson(),
        'path': path,
        'missingMods': missingMods,
        'findings': [for (final item in findings) item.toJson()],
      };
}

class RimWorldProfilesView {
  const RimWorldProfilesView({
    this.profiles = const [],
    this.directory = '',
  });
  final List<RimWorldProfileSummary> profiles;
  final String directory;

  factory RimWorldProfilesView.fromJson(Map<String, dynamic> json) =>
      RimWorldProfilesView(
        profiles: _list(json['profiles'], (item) => RimWorldProfileSummary.fromJson(_object(item))),
        directory: _string(json['directory']),
      );

  Map<String, dynamic> toJson() => {
        'profiles': [for (final item in profiles) item.toJson()],
        'directory': directory,
      };
}

class RimWorldRuleSummary {
  const RimWorldRuleSummary({
    this.packageId = '',
    this.comment = null,
    this.loadAfter = 0,
    this.loadBefore = 0,
    this.incompatibleWith = 0,
    this.loadTop = false,
    this.loadBottom = false,
    this.isFramework = false,
    this.activeTargets = const [],
  });
  final String packageId;
  final String? comment;
  final int loadAfter;
  final int loadBefore;
  final int incompatibleWith;
  final bool loadTop;
  final bool loadBottom;
  final bool isFramework;
  final List<String> activeTargets;

  factory RimWorldRuleSummary.fromJson(Map<String, dynamic> json) =>
      RimWorldRuleSummary(
        packageId: _string(json['packageId']),
        comment: _stringOrNull(json['comment']),
        loadAfter: _int(json['loadAfter']),
        loadBefore: _int(json['loadBefore']),
        incompatibleWith: _int(json['incompatibleWith']),
        loadTop: _bool(json['loadTop']),
        loadBottom: _bool(json['loadBottom']),
        isFramework: _bool(json['isFramework']),
        activeTargets: _list(json['activeTargets'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'packageId': packageId,
        'comment': comment,
        'loadAfter': loadAfter,
        'loadBefore': loadBefore,
        'incompatibleWith': incompatibleWith,
        'loadTop': loadTop,
        'loadBottom': loadBottom,
        'isFramework': isFramework,
        'activeTargets': activeTargets,
      };
}

class RimWorldRulesImportView {
  const RimWorldRulesImportView({
    this.source = '',
    this.target = '',
    this.count = 0,
    this.replaced = false,
  });
  final String source;
  final String target;
  final int count;
  final bool replaced;

  factory RimWorldRulesImportView.fromJson(Map<String, dynamic> json) =>
      RimWorldRulesImportView(
        source: _string(json['source']),
        target: _string(json['target']),
        count: _int(json['count']),
        replaced: _bool(json['replaced']),
      );

  Map<String, dynamic> toJson() => {
        'source': source,
        'target': target,
        'count': count,
        'replaced': replaced,
      };
}

class RimWorldRulesView {
  const RimWorldRulesView({
    this.count = 0,
    this.sources = const [],
    this.rules = const [],
    this.warnings = const [],
    this.installedCount = 0,
    this.activeCount = 0,
  });
  final int count;
  final List<String> sources;
  final List<RimWorldRuleSummary> rules;
  final List<String> warnings;
  final int installedCount;
  final int activeCount;

  factory RimWorldRulesView.fromJson(Map<String, dynamic> json) =>
      RimWorldRulesView(
        count: _int(json['count']),
        sources: _list(json['sources'], (item) => _string(item)),
        rules: _list(json['rules'], (item) => RimWorldRuleSummary.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
        installedCount: _int(json['installedCount']),
        activeCount: _int(json['activeCount']),
      );

  Map<String, dynamic> toJson() => {
        'count': count,
        'sources': sources,
        'rules': [for (final item in rules) item.toJson()],
        'warnings': warnings,
        'installedCount': installedCount,
        'activeCount': activeCount,
      };
}

class RimWorldSetupView {
  const RimWorldSetupView({
    this.gameDir = null,
    this.configDir = null,
    this.cleared = false,
    this.settingsFile = '',
    this.note = null,
  });
  final String? gameDir;
  final String? configDir;
  final bool cleared;
  final String settingsFile;
  final String? note;

  factory RimWorldSetupView.fromJson(Map<String, dynamic> json) =>
      RimWorldSetupView(
        gameDir: _stringOrNull(json['gameDir']),
        configDir: _stringOrNull(json['configDir']),
        cleared: _bool(json['cleared']),
        settingsFile: _string(json['settingsFile']),
        note: _stringOrNull(json['note']),
      );

  Map<String, dynamic> toJson() => {
        'gameDir': gameDir,
        'configDir': configDir,
        'cleared': cleared,
        'settingsFile': settingsFile,
        'note': note,
      };
}

class RimWorldSortView {
  const RimWorldSortView({
    this.applied = false,
    this.preview = false,
    this.order = const [],
    this.diagnostics = const [],
    this.cycleMembers = const [],
    this.missingDependencies = const [],
    this.incompatiblePairs = const [],
    this.unsupportedVersions = const [],
    this.modsConfigPath = '',
    this.missingActiveMods = const [],
    this.rulesApplied = 0,
  });
  final bool applied;
  final bool preview;
  final List<String> order;
  final List<RimWorldDiagnostic> diagnostics;
  final List<String> cycleMembers;
  final List<String> missingDependencies;
  final List<String> incompatiblePairs;
  final List<String> unsupportedVersions;
  final String modsConfigPath;
  final List<String> missingActiveMods;
  final int rulesApplied;

  factory RimWorldSortView.fromJson(Map<String, dynamic> json) =>
      RimWorldSortView(
        applied: _bool(json['applied']),
        preview: _bool(json['preview']),
        order: _list(json['order'], (item) => _string(item)),
        diagnostics: _list(json['diagnostics'], (item) => RimWorldDiagnostic.fromJson(_object(item))),
        cycleMembers: _list(json['cycleMembers'], (item) => _string(item)),
        missingDependencies: _list(json['missingDependencies'], (item) => _string(item)),
        incompatiblePairs: _list(json['incompatiblePairs'], (item) => _string(item)),
        unsupportedVersions: _list(json['unsupportedVersions'], (item) => _string(item)),
        modsConfigPath: _string(json['modsConfigPath']),
        missingActiveMods: _list(json['missingActiveMods'], (item) => _string(item)),
        rulesApplied: _int(json['rulesApplied']),
      );

  Map<String, dynamic> toJson() => {
        'applied': applied,
        'preview': preview,
        'order': order,
        'diagnostics': [for (final item in diagnostics) item.toJson()],
        'cycleMembers': cycleMembers,
        'missingDependencies': missingDependencies,
        'incompatiblePairs': incompatiblePairs,
        'unsupportedVersions': unsupportedVersions,
        'modsConfigPath': modsConfigPath,
        'missingActiveMods': missingActiveMods,
        'rulesApplied': rulesApplied,
      };
}

class RimWorldStatus {
  const RimWorldStatus({
    this.found = false,
    this.gameDir = null,
    this.configDir = '',
    this.version = null,
    this.gameVersion = null,
    this.installSource = '',
    this.detail = null,
    this.modsConfigPath = '',
    this.modsConfigPresent = false,
    this.gameRunning = false,
    this.steamFound = false,
    this.modCount = 0,
    this.activeCount = 0,
    this.officialCount = 0,
    this.localCount = 0,
    this.workshopCount = 0,
    this.mods = const [],
    this.issues = const [],
    this.next = '',
    this.loadOrderClean = false,
    this.sortDiagnostics = const [],
    this.activeMods = const [],
    this.rulesApplied = 0,
    this.outdatedWorkshopItems = 0,
    this.dlc = const [],
  });
  final bool found;
  final String? gameDir;
  final String configDir;
  final String? version;
  final String? gameVersion;
  final String installSource;
  final String? detail;
  final String modsConfigPath;
  final bool modsConfigPresent;
  final bool gameRunning;
  final bool steamFound;
  final int modCount;
  final int activeCount;
  final int officialCount;
  final int localCount;
  final int workshopCount;
  final List<RimWorldMod> mods;
  final List<RimWorldDiagnostic> issues;
  final String next;
  final bool loadOrderClean;
  final List<RimWorldDiagnostic> sortDiagnostics;
  final List<String> activeMods;
  final int rulesApplied;
  final int outdatedWorkshopItems;
  final List<RimWorldDlcContent> dlc;

  factory RimWorldStatus.fromJson(Map<String, dynamic> json) =>
      RimWorldStatus(
        found: _bool(json['found']),
        gameDir: _stringOrNull(json['gameDir']),
        configDir: _string(json['configDir']),
        version: _stringOrNull(json['version']),
        gameVersion: _stringOrNull(json['gameVersion']),
        installSource: _string(json['installSource']),
        detail: _stringOrNull(json['detail']),
        modsConfigPath: _string(json['modsConfigPath']),
        modsConfigPresent: _bool(json['modsConfigPresent']),
        gameRunning: _bool(json['gameRunning']),
        steamFound: _bool(json['steamFound']),
        modCount: _int(json['modCount']),
        activeCount: _int(json['activeCount']),
        officialCount: _int(json['officialCount']),
        localCount: _int(json['localCount']),
        workshopCount: _int(json['workshopCount']),
        mods: _list(json['mods'], (item) => RimWorldMod.fromJson(_object(item))),
        issues: _list(json['issues'], (item) => RimWorldDiagnostic.fromJson(_object(item))),
        next: _string(json['next']),
        loadOrderClean: _bool(json['loadOrderClean']),
        sortDiagnostics: _list(json['sortDiagnostics'], (item) => RimWorldDiagnostic.fromJson(_object(item))),
        activeMods: _list(json['activeMods'], (item) => _string(item)),
        rulesApplied: _int(json['rulesApplied']),
        outdatedWorkshopItems: _int(json['outdatedWorkshopItems']),
        dlc: _list(json['dlc'], (item) => RimWorldDlcContent.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'found': found,
        'gameDir': gameDir,
        'configDir': configDir,
        'version': version,
        'gameVersion': gameVersion,
        'installSource': installSource,
        'detail': detail,
        'modsConfigPath': modsConfigPath,
        'modsConfigPresent': modsConfigPresent,
        'gameRunning': gameRunning,
        'steamFound': steamFound,
        'modCount': modCount,
        'activeCount': activeCount,
        'officialCount': officialCount,
        'localCount': localCount,
        'workshopCount': workshopCount,
        'mods': [for (final item in mods) item.toJson()],
        'issues': [for (final item in issues) item.toJson()],
        'next': next,
        'loadOrderClean': loadOrderClean,
        'sortDiagnostics': [for (final item in sortDiagnostics) item.toJson()],
        'activeMods': activeMods,
        'rulesApplied': rulesApplied,
        'outdatedWorkshopItems': outdatedWorkshopItems,
        'dlc': [for (final item in dlc) item.toJson()],
      };
}

class RimWorldValidationView {
  const RimWorldValidationView({
    this.valid = false,
    this.diagnostics = const [],
    this.modCount = 0,
    this.activeCount = 0,
    this.duplicateCount = 0,
    this.missingDependencyCount = 0,
    this.cycleCount = 0,
    this.incompatibleCount = 0,
    this.unsupportedVersionCount = 0,
    this.modsConfigPath = null,
    this.rulesApplied = 0,
    this.loadFolderIssues = 0,
  });
  final bool valid;
  final List<RimWorldDiagnostic> diagnostics;
  final int modCount;
  final int activeCount;
  final int duplicateCount;
  final int missingDependencyCount;
  final int cycleCount;
  final int incompatibleCount;
  final int unsupportedVersionCount;
  final String? modsConfigPath;
  final int rulesApplied;
  final int loadFolderIssues;

  factory RimWorldValidationView.fromJson(Map<String, dynamic> json) =>
      RimWorldValidationView(
        valid: _bool(json['valid']),
        diagnostics: _list(json['diagnostics'], (item) => RimWorldDiagnostic.fromJson(_object(item))),
        modCount: _int(json['modCount']),
        activeCount: _int(json['activeCount']),
        duplicateCount: _int(json['duplicateCount']),
        missingDependencyCount: _int(json['missingDependencyCount']),
        cycleCount: _int(json['cycleCount']),
        incompatibleCount: _int(json['incompatibleCount']),
        unsupportedVersionCount: _int(json['unsupportedVersionCount']),
        modsConfigPath: _stringOrNull(json['modsConfigPath']),
        rulesApplied: _int(json['rulesApplied']),
        loadFolderIssues: _int(json['loadFolderIssues']),
      );

  Map<String, dynamic> toJson() => {
        'valid': valid,
        'diagnostics': [for (final item in diagnostics) item.toJson()],
        'modCount': modCount,
        'activeCount': activeCount,
        'duplicateCount': duplicateCount,
        'missingDependencyCount': missingDependencyCount,
        'cycleCount': cycleCount,
        'incompatibleCount': incompatibleCount,
        'unsupportedVersionCount': unsupportedVersionCount,
        'modsConfigPath': modsConfigPath,
        'rulesApplied': rulesApplied,
        'loadFolderIssues': loadFolderIssues,
      };
}

class RimWorldWorkshopIntegrityView {
  const RimWorldWorkshopIntegrityView({
    this.items = const [],
    this.complete = 0,
    this.incomplete = 0,
    this.missing = 0,
    this.extra = 0,
    this.unknown = 0,
  });
  final List<SteamWorkshopIntegrity> items;
  final int complete;
  final int incomplete;
  final int missing;
  final int extra;
  final int unknown;

  factory RimWorldWorkshopIntegrityView.fromJson(Map<String, dynamic> json) =>
      RimWorldWorkshopIntegrityView(
        items: _list(json['items'], (item) => SteamWorkshopIntegrity.fromJson(_object(item))),
        complete: _int(json['complete']),
        incomplete: _int(json['incomplete']),
        missing: _int(json['missing']),
        extra: _int(json['extra']),
        unknown: _int(json['unknown']),
      );

  Map<String, dynamic> toJson() => {
        'items': [for (final item in items) item.toJson()],
        'complete': complete,
        'incomplete': incomplete,
        'missing': missing,
        'extra': extra,
        'unknown': unknown,
      };
}

class RunnerCatalog {
  const RunnerCatalog({
    this.schemaVersion = 0,
    this.entries = const [],
  });
  final int schemaVersion;
  final List<RunnerCatalogEntry> entries;

  factory RunnerCatalog.fromJson(Map<String, dynamic> json) =>
      RunnerCatalog(
        schemaVersion: _int(json['schemaVersion']),
        entries: _list(json['entries'], (item) => RunnerCatalogEntry.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'schemaVersion': schemaVersion,
        'entries': [for (final item in entries) item.toJson()],
      };
}

class RunnerCatalogEntry {
  const RunnerCatalogEntry({
    this.id = '',
    this.kind = '',
    this.version = '',
    this.url = '',
    this.hash = '',
    this.hashAlgorithm = '',
    this.bytes = 0,
  });
  final String id;
  final String kind;
  final String version;
  final String url;
  final String hash;
  final String hashAlgorithm;
  final int bytes;

  factory RunnerCatalogEntry.fromJson(Map<String, dynamic> json) =>
      RunnerCatalogEntry(
        id: _string(json['id']),
        kind: _string(json['kind']),
        version: _string(json['version']),
        url: _string(json['url']),
        hash: _string(json['hash']),
        hashAlgorithm: _string(json['hashAlgorithm']),
        bytes: _int(json['bytes']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'kind': kind,
        'version': version,
        'url': url,
        'hash': hash,
        'hashAlgorithm': hashAlgorithm,
        'bytes': bytes,
      };
}

class RunnerUpdateEntry {
  const RunnerUpdateEntry({
    this.id = '',
    this.installedVersion = null,
    this.availableVersion = null,
    this.status = '',
    this.detail = null,
  });
  final String id;
  final String? installedVersion;
  final String? availableVersion;
  final String status;
  final String? detail;

  factory RunnerUpdateEntry.fromJson(Map<String, dynamic> json) =>
      RunnerUpdateEntry(
        id: _string(json['id']),
        installedVersion: _stringOrNull(json['installedVersion']),
        availableVersion: _stringOrNull(json['availableVersion']),
        status: _string(json['status']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'installedVersion': installedVersion,
        'availableVersion': availableVersion,
        'status': status,
        'detail': detail,
      };
}

class RunnerUpdateResult {
  const RunnerUpdateResult({
    this.checkOnly = false,
    this.entries = const [],
  });
  final bool checkOnly;
  final List<RunnerUpdateEntry> entries;

  factory RunnerUpdateResult.fromJson(Map<String, dynamic> json) =>
      RunnerUpdateResult(
        checkOnly: _bool(json['checkOnly']),
        entries: _list(json['entries'], (item) => RunnerUpdateEntry.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'checkOnly': checkOnly,
        'entries': [for (final item in entries) item.toJson()],
      };
}

class SS14AccountList {
  const SS14AccountList({
    this.accounts = const [],
    this.selectedAccountId = null,
  });
  final List<SS14AccountRow> accounts;
  final String? selectedAccountId;

  factory SS14AccountList.fromJson(Map<String, dynamic> json) =>
      SS14AccountList(
        accounts: _list(json['accounts'], (item) => SS14AccountRow.fromJson(_object(item))),
        selectedAccountId: _stringOrNull(json['selectedAccountId']),
      );

  Map<String, dynamic> toJson() => {
        'accounts': [for (final item in accounts) item.toJson()],
        'selectedAccountId': selectedAccountId,
      };
}

class SS14AccountRemoval {
  const SS14AccountRemoval({
    this.accountId = '',
    this.removed = false,
  });
  final String accountId;
  final bool removed;

  factory SS14AccountRemoval.fromJson(Map<String, dynamic> json) =>
      SS14AccountRemoval(
        accountId: _string(json['accountId']),
        removed: _bool(json['removed']),
      );

  Map<String, dynamic> toJson() => {
        'accountId': accountId,
        'removed': removed,
      };
}

class SS14AccountRow {
  const SS14AccountRow({
    this.id = '',
    this.username = '',
    this.userId = null,
    this.expiresAt = null,
    this.selected = false,
  });
  final String id;
  final String username;
  final String? userId;
  final String? expiresAt;
  final bool selected;

  factory SS14AccountRow.fromJson(Map<String, dynamic> json) =>
      SS14AccountRow(
        id: _string(json['id']),
        username: _string(json['username']),
        userId: _stringOrNull(json['userId']),
        expiresAt: _stringOrNull(json['expiresAt']),
        selected: _bool(json['selected']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'username': username,
        'userId': userId,
        'expiresAt': expiresAt,
        'selected': selected,
      };
}

class SS14BundleView {
  const SS14BundleView({
    this.path = '',
    this.sha256 = '',
    this.hasManifest = false,
    this.engineVersion = null,
    this.baseForkId = null,
    this.baseVersion = null,
    this.serverGc = false,
    this.contentVersion = null,
    this.modules = const [],
    this.overlayZip = null,
    this.preview = false,
    this.started = false,
    this.successful = false,
    this.exitCode = null,
    this.error = null,
    this.next = null,
  });
  final String path;
  final String sha256;
  final bool hasManifest;
  final String? engineVersion;
  final String? baseForkId;
  final String? baseVersion;
  final bool serverGc;
  final int? contentVersion;
  final List<String> modules;
  final String? overlayZip;
  final bool preview;
  final bool started;
  final bool successful;
  final int? exitCode;
  final String? error;
  final String? next;

  factory SS14BundleView.fromJson(Map<String, dynamic> json) =>
      SS14BundleView(
        path: _string(json['path']),
        sha256: _string(json['sha256']),
        hasManifest: _bool(json['hasManifest']),
        engineVersion: _stringOrNull(json['engineVersion']),
        baseForkId: _stringOrNull(json['baseForkId']),
        baseVersion: _stringOrNull(json['baseVersion']),
        serverGc: _bool(json['serverGc']),
        contentVersion: _intOrNull(json['contentVersion']),
        modules: _list(json['modules'], (item) => _string(item)),
        overlayZip: _stringOrNull(json['overlayZip']),
        preview: _bool(json['preview']),
        started: _bool(json['started']),
        successful: _bool(json['successful']),
        exitCode: _intOrNull(json['exitCode']),
        error: _stringOrNull(json['error']),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'path': path,
        'sha256': sha256,
        'hasManifest': hasManifest,
        'engineVersion': engineVersion,
        'baseForkId': baseForkId,
        'baseVersion': baseVersion,
        'serverGc': serverGc,
        'contentVersion': contentVersion,
        'modules': modules,
        'overlayZip': overlayZip,
        'preview': preview,
        'started': started,
        'successful': successful,
        'exitCode': exitCode,
        'error': error,
        'next': next,
      };
}

class SS14ClientView {
  const SS14ClientView({
    this.exitCode = 0,
    this.error = null,
  });
  final int exitCode;
  final String? error;

  factory SS14ClientView.fromJson(Map<String, dynamic> json) =>
      SS14ClientView(
        exitCode: _int(json['exitCode']),
        error: _stringOrNull(json['error']),
      );

  Map<String, dynamic> toJson() => {
        'exitCode': exitCode,
        'error': error,
      };
}

class SS14ContentCleanView {
  const SS14ContentCleanView({
    this.versionsRemoved = 0,
    this.blobsRemoved = 0,
    this.bytesReclaimed = 0,
    this.protectedVersions = const [],
  });
  final int versionsRemoved;
  final int blobsRemoved;
  final int bytesReclaimed;
  final List<int> protectedVersions;

  factory SS14ContentCleanView.fromJson(Map<String, dynamic> json) =>
      SS14ContentCleanView(
        versionsRemoved: _int(json['versionsRemoved']),
        blobsRemoved: _int(json['blobsRemoved']),
        bytesReclaimed: _int(json['bytesReclaimed']),
        protectedVersions: _list(json['protectedVersions'], (item) => _int(item)),
      );

  Map<String, dynamic> toJson() => {
        'versionsRemoved': versionsRemoved,
        'blobsRemoved': blobsRemoved,
        'bytesReclaimed': bytesReclaimed,
        'protectedVersions': protectedVersions,
      };
}

class SS14ContentList {
  const SS14ContentList({
    this.versions = const [],
  });
  final List<SS14ContentRow> versions;

  factory SS14ContentList.fromJson(Map<String, dynamic> json) =>
      SS14ContentList(
        versions: _list(json['versions'], (item) => SS14ContentRow.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'versions': [for (final item in versions) item.toJson()],
      };
}

class SS14ContentRow {
  const SS14ContentRow({
    this.id = 0,
    this.forkId = '',
    this.forkVersion = '',
    this.manifestHash = '',
    this.engineVersion = null,
    this.lastUsed = '',
    this.fileCount = 0,
    this.bytes = 0,
    this.inUse = false,
  });
  final int id;
  final String forkId;
  final String forkVersion;
  final String manifestHash;
  final String? engineVersion;
  final String lastUsed;
  final int fileCount;
  final int bytes;
  final bool inUse;

  factory SS14ContentRow.fromJson(Map<String, dynamic> json) =>
      SS14ContentRow(
        id: _int(json['id']),
        forkId: _string(json['forkId']),
        forkVersion: _string(json['forkVersion']),
        manifestHash: _string(json['manifestHash']),
        engineVersion: _stringOrNull(json['engineVersion']),
        lastUsed: _string(json['lastUsed']),
        fileCount: _int(json['fileCount']),
        bytes: _int(json['bytes']),
        inUse: _bool(json['inUse']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'forkId': forkId,
        'forkVersion': forkVersion,
        'manifestHash': manifestHash,
        'engineVersion': engineVersion,
        'lastUsed': lastUsed,
        'fileCount': fileCount,
        'bytes': bytes,
        'inUse': inUse,
      };
}

class SS14ContentVerifyView {
  const SS14ContentVerifyView({
    this.healthy = false,
    this.versions = 0,
    this.files = 0,
    this.missingBlobs = 0,
    this.corruptBlobs = 0,
    this.problems = const [],
  });
  final bool healthy;
  final int versions;
  final int files;
  final int missingBlobs;
  final int corruptBlobs;
  final List<String> problems;

  factory SS14ContentVerifyView.fromJson(Map<String, dynamic> json) =>
      SS14ContentVerifyView(
        healthy: _bool(json['healthy']),
        versions: _int(json['versions']),
        files: _int(json['files']),
        missingBlobs: _int(json['missingBlobs']),
        corruptBlobs: _int(json['corruptBlobs']),
        problems: _list(json['problems'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'healthy': healthy,
        'versions': versions,
        'files': files,
        'missingBlobs': missingBlobs,
        'corruptBlobs': corruptBlobs,
        'problems': problems,
      };
}

class SS14DoctorView {
  const SS14DoctorView({
    this.healthy = false,
    this.findings = const [],
    this.next = null,
  });
  final bool healthy;
  final List<String> findings;
  final String? next;

  factory SS14DoctorView.fromJson(Map<String, dynamic> json) =>
      SS14DoctorView(
        healthy: _bool(json['healthy']),
        findings: _list(json['findings'], (item) => _string(item)),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'healthy': healthy,
        'findings': findings,
        'next': next,
      };
}

class SS14EngineList {
  const SS14EngineList({
    this.engines = const [],
  });
  final List<SS14EngineRow> engines;

  factory SS14EngineList.fromJson(Map<String, dynamic> json) =>
      SS14EngineList(
        engines: _list(json['engines'], (item) => SS14EngineRow.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'engines': [for (final item in engines) item.toJson()],
      };
}

class SS14EngineRemoval {
  const SS14EngineRemoval({
    this.version = '',
    this.removed = false,
  });
  final String version;
  final bool removed;

  factory SS14EngineRemoval.fromJson(Map<String, dynamic> json) =>
      SS14EngineRemoval(
        version: _string(json['version']),
        removed: _bool(json['removed']),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'removed': removed,
      };
}

class SS14EngineRow {
  const SS14EngineRow({
    this.version = '',
    this.path = '',
    this.present = false,
    this.bytes = 0,
    this.sha256 = '',
    this.installedAt = '',
  });
  final String version;
  final String path;
  final bool present;
  final int bytes;
  final String sha256;
  final String installedAt;

  factory SS14EngineRow.fromJson(Map<String, dynamic> json) =>
      SS14EngineRow(
        version: _string(json['version']),
        path: _string(json['path']),
        present: _bool(json['present']),
        bytes: _int(json['bytes']),
        sha256: _string(json['sha256']),
        installedAt: _string(json['installedAt']),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'path': path,
        'present': present,
        'bytes': bytes,
        'sha256': sha256,
        'installedAt': installedAt,
      };
}

class SS14FavoriteList {
  const SS14FavoriteList({
    this.favorites = const [],
  });
  final List<SS14FavoriteRow> favorites;

  factory SS14FavoriteList.fromJson(Map<String, dynamic> json) =>
      SS14FavoriteList(
        favorites: _list(json['favorites'], (item) => SS14FavoriteRow.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'favorites': [for (final item in favorites) item.toJson()],
      };
}

class SS14FavoriteRemoval {
  const SS14FavoriteRemoval({
    this.address = '',
    this.removed = false,
  });
  final String address;
  final bool removed;

  factory SS14FavoriteRemoval.fromJson(Map<String, dynamic> json) =>
      SS14FavoriteRemoval(
        address: _string(json['address']),
        removed: _bool(json['removed']),
      );

  Map<String, dynamic> toJson() => {
        'address': address,
        'removed': removed,
      };
}

class SS14FavoriteRow {
  const SS14FavoriteRow({
    this.address = '',
    this.name = null,
    this.addedAt = '',
  });
  final String address;
  final String? name;
  final String addedAt;

  factory SS14FavoriteRow.fromJson(Map<String, dynamic> json) =>
      SS14FavoriteRow(
        address: _string(json['address']),
        name: _stringOrNull(json['name']),
        addedAt: _string(json['addedAt']),
      );

  Map<String, dynamic> toJson() => {
        'address': address,
        'name': name,
        'addedAt': addedAt,
      };
}

class SS14HistoryCleared {
  const SS14HistoryCleared({
    this.removed = 0,
  });
  final int removed;

  factory SS14HistoryCleared.fromJson(Map<String, dynamic> json) =>
      SS14HistoryCleared(
        removed: _int(json['removed']),
      );

  Map<String, dynamic> toJson() => {
        'removed': removed,
      };
}

class SS14HistoryList {
  const SS14HistoryList({
    this.history = const [],
  });
  final List<SS14HistoryRow> history;

  factory SS14HistoryList.fromJson(Map<String, dynamic> json) =>
      SS14HistoryList(
        history: _list(json['history'], (item) => SS14HistoryRow.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'history': [for (final item in history) item.toJson()],
      };
}

class SS14HistoryRow {
  const SS14HistoryRow({
    this.address = '',
    this.name = null,
    this.lastConnectedAt = '',
    this.connections = 0,
  });
  final String address;
  final String? name;
  final String lastConnectedAt;
  final int connections;

  factory SS14HistoryRow.fromJson(Map<String, dynamic> json) =>
      SS14HistoryRow(
        address: _string(json['address']),
        name: _stringOrNull(json['name']),
        lastConnectedAt: _string(json['lastConnectedAt']),
        connections: _int(json['connections']),
      );

  Map<String, dynamic> toJson() => {
        'address': address,
        'name': name,
        'lastConnectedAt': lastConnectedAt,
        'connections': connections,
      };
}

class SS14HubList {
  const SS14HubList({
    this.hubs = const [],
  });
  final List<SS14HubRow> hubs;

  factory SS14HubList.fromJson(Map<String, dynamic> json) =>
      SS14HubList(
        hubs: _list(json['hubs'], (item) => SS14HubRow.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'hubs': [for (final item in hubs) item.toJson()],
      };
}

class SS14HubRemoval {
  const SS14HubRemoval({
    this.reference = '',
    this.removed = false,
  });
  final String reference;
  final bool removed;

  factory SS14HubRemoval.fromJson(Map<String, dynamic> json) =>
      SS14HubRemoval(
        reference: _string(json['reference']),
        removed: _bool(json['removed']),
      );

  Map<String, dynamic> toJson() => {
        'reference': reference,
        'removed': removed,
      };
}

class SS14HubRow {
  const SS14HubRow({
    this.id = '',
    this.name = '',
    this.url = '',
    this.fallbackUrl = null,
    this.official = false,
    this.enabled = false,
  });
  final String id;
  final String name;
  final String url;
  final String? fallbackUrl;
  final bool official;
  final bool enabled;

  factory SS14HubRow.fromJson(Map<String, dynamic> json) =>
      SS14HubRow(
        id: _string(json['id']),
        name: _string(json['name']),
        url: _string(json['url']),
        fallbackUrl: _stringOrNull(json['fallbackUrl']),
        official: _bool(json['official']),
        enabled: _bool(json['enabled']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'url': url,
        'fallbackUrl': fallbackUrl,
        'official': official,
        'enabled': enabled,
      };
}

class SS14LogView {
  const SS14LogView({
    this.path = null,
    this.text = '',
    this.lines = 0,
  });
  final String? path;
  final String text;
  final int lines;

  factory SS14LogView.fromJson(Map<String, dynamic> json) =>
      SS14LogView(
        path: _stringOrNull(json['path']),
        text: _string(json['text']),
        lines: _int(json['lines']),
      );

  Map<String, dynamic> toJson() => {
        'path': path,
        'text': text,
        'lines': lines,
      };
}

class SS14PlayEnvironmentView {
  const SS14PlayEnvironmentView({
    this.engineVersion = '',
    this.contentVersion = 0,
    this.modules = const [],
    this.contentDownloaded = false,
    this.engineDownloaded = false,
  });
  final String engineVersion;
  final int contentVersion;
  final List<String> modules;
  final bool contentDownloaded;
  final bool engineDownloaded;

  factory SS14PlayEnvironmentView.fromJson(Map<String, dynamic> json) =>
      SS14PlayEnvironmentView(
        engineVersion: _string(json['engineVersion']),
        contentVersion: _int(json['contentVersion']),
        modules: _list(json['modules'], (item) => _string(item)),
        contentDownloaded: _bool(json['contentDownloaded']),
        engineDownloaded: _bool(json['engineDownloaded']),
      );

  Map<String, dynamic> toJson() => {
        'engineVersion': engineVersion,
        'contentVersion': contentVersion,
        'modules': modules,
        'contentDownloaded': contentDownloaded,
        'engineDownloaded': engineDownloaded,
      };
}

class SS14PlayView {
  const SS14PlayView({
    this.address = '',
    this.name = null,
    this.kind = '',
    this.preview = false,
    this.started = false,
    this.successful = false,
    this.exitCode = null,
    this.error = null,
    this.consent = null,
    this.caveat = null,
    this.next = null,
    this.engineArguments = const [],
    required this.environment,
  });
  final String address;
  final String? name;
  final String kind;
  final bool preview;
  final bool started;
  final bool successful;
  final int? exitCode;
  final String? error;
  final String? consent;
  final String? caveat;
  final String? next;
  final List<String> engineArguments;
  final SS14PlayEnvironmentView environment;

  factory SS14PlayView.fromJson(Map<String, dynamic> json) =>
      SS14PlayView(
        address: _string(json['address']),
        name: _stringOrNull(json['name']),
        kind: _string(json['kind']),
        preview: _bool(json['preview']),
        started: _bool(json['started']),
        successful: _bool(json['successful']),
        exitCode: _intOrNull(json['exitCode']),
        error: _stringOrNull(json['error']),
        consent: _stringOrNull(json['consent']),
        caveat: _stringOrNull(json['caveat']),
        next: _stringOrNull(json['next']),
        engineArguments: _list(json['engineArguments'], (item) => _string(item)),
        environment: SS14PlayEnvironmentView.fromJson(_object(json['environment'])),
      );

  Map<String, dynamic> toJson() => {
        'address': address,
        'name': name,
        'kind': kind,
        'preview': preview,
        'started': started,
        'successful': successful,
        'exitCode': exitCode,
        'error': error,
        'consent': consent,
        'caveat': caveat,
        'next': next,
        'engineArguments': engineArguments,
        'environment': environment.toJson(),
      };
}

class SS14RedialView {
  const SS14RedialView({
    this.connect = null,
    this.reason = '',
    this.spawned = false,
  });
  final Object? connect;
  final String reason;
  final bool spawned;

  factory SS14RedialView.fromJson(Map<String, dynamic> json) =>
      SS14RedialView(
        connect: json['connect'],
        reason: _string(json['reason']),
        spawned: _bool(json['spawned']),
      );

  Map<String, dynamic> toJson() => {
        'connect': connect,
        'reason': reason,
        'spawned': spawned,
      };
}

class SS14RepairView {
  const SS14RepairView({
    this.enginesRemoved = 0,
    this.versionsRemoved = 0,
    this.blobsRemoved = 0,
    this.healthy = false,
    this.problems = const [],
  });
  final int enginesRemoved;
  final int versionsRemoved;
  final int blobsRemoved;
  final bool healthy;
  final List<String> problems;

  factory SS14RepairView.fromJson(Map<String, dynamic> json) =>
      SS14RepairView(
        enginesRemoved: _int(json['enginesRemoved']),
        versionsRemoved: _int(json['versionsRemoved']),
        blobsRemoved: _int(json['blobsRemoved']),
        healthy: _bool(json['healthy']),
        problems: _list(json['problems'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'enginesRemoved': enginesRemoved,
        'versionsRemoved': versionsRemoved,
        'blobsRemoved': blobsRemoved,
        'healthy': healthy,
        'problems': problems,
      };
}

class SS14ServerDetail {
  const SS14ServerDetail({
    this.address = '',
    this.name = '',
    this.description = null,
    this.players = 0,
    this.softMaxPlayers = 0,
    this.tags = const [],
    this.authMode = '',
    this.authPublicKey = null,
    this.engineVersion = null,
    this.forkId = null,
    this.gameVersion = null,
    this.downloadUrl = null,
    this.manifestUrl = null,
    this.manifestDownloadUrl = null,
    this.manifestHash = null,
    this.azc = false,
    this.privacyPolicyIdentifier = null,
    this.privacyPolicyVersion = null,
    this.privacyPolicyLink = null,
    this.map = null,
    this.runLevel = null,
    this.source = '',
    this.links = const [],
  });
  final String address;
  final String name;
  final String? description;
  final int players;
  final int softMaxPlayers;
  final List<String> tags;
  final String authMode;
  final String? authPublicKey;
  final String? engineVersion;
  final String? forkId;
  final String? gameVersion;
  final String? downloadUrl;
  final String? manifestUrl;
  final String? manifestDownloadUrl;
  final String? manifestHash;
  final bool azc;
  final String? privacyPolicyIdentifier;
  final String? privacyPolicyVersion;
  final String? privacyPolicyLink;
  final String? map;
  final int? runLevel;
  final String source;
  final List<SS14ServerLink> links;

  factory SS14ServerDetail.fromJson(Map<String, dynamic> json) =>
      SS14ServerDetail(
        address: _string(json['address']),
        name: _string(json['name']),
        description: _stringOrNull(json['description']),
        players: _int(json['players']),
        softMaxPlayers: _int(json['softMaxPlayers']),
        tags: _list(json['tags'], (item) => _string(item)),
        authMode: _string(json['authMode']),
        authPublicKey: _stringOrNull(json['authPublicKey']),
        engineVersion: _stringOrNull(json['engineVersion']),
        forkId: _stringOrNull(json['forkId']),
        gameVersion: _stringOrNull(json['gameVersion']),
        downloadUrl: _stringOrNull(json['downloadUrl']),
        manifestUrl: _stringOrNull(json['manifestUrl']),
        manifestDownloadUrl: _stringOrNull(json['manifestDownloadUrl']),
        manifestHash: _stringOrNull(json['manifestHash']),
        azc: _bool(json['azc']),
        privacyPolicyIdentifier: _stringOrNull(json['privacyPolicyIdentifier']),
        privacyPolicyVersion: _stringOrNull(json['privacyPolicyVersion']),
        privacyPolicyLink: _stringOrNull(json['privacyPolicyLink']),
        map: _stringOrNull(json['map']),
        runLevel: _intOrNull(json['runLevel']),
        source: _string(json['source']),
        links: _list(json['links'], (item) => SS14ServerLink.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'address': address,
        'name': name,
        'description': description,
        'players': players,
        'softMaxPlayers': softMaxPlayers,
        'tags': tags,
        'authMode': authMode,
        'authPublicKey': authPublicKey,
        'engineVersion': engineVersion,
        'forkId': forkId,
        'gameVersion': gameVersion,
        'downloadUrl': downloadUrl,
        'manifestUrl': manifestUrl,
        'manifestDownloadUrl': manifestDownloadUrl,
        'manifestHash': manifestHash,
        'azc': azc,
        'privacyPolicyIdentifier': privacyPolicyIdentifier,
        'privacyPolicyVersion': privacyPolicyVersion,
        'privacyPolicyLink': privacyPolicyLink,
        'map': map,
        'runLevel': runLevel,
        'source': source,
        'links': [for (final item in links) item.toJson()],
      };
}

class SS14ServerLink {
  const SS14ServerLink({
    this.name = '',
    this.icon = null,
    this.url = '',
  });
  final String name;
  final String? icon;
  final String url;

  factory SS14ServerLink.fromJson(Map<String, dynamic> json) =>
      SS14ServerLink(
        name: _string(json['name']),
        icon: _stringOrNull(json['icon']),
        url: _string(json['url']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'icon': icon,
        'url': url,
      };
}

class SS14ServerList {
  const SS14ServerList({
    this.servers = const [],
    this.warnings = const [],
  });
  final List<SS14ServerRow> servers;
  final List<String> warnings;

  factory SS14ServerList.fromJson(Map<String, dynamic> json) =>
      SS14ServerList(
        servers: _list(json['servers'], (item) => SS14ServerRow.fromJson(_object(item))),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'servers': [for (final item in servers) item.toJson()],
        'warnings': warnings,
      };
}

class SS14ServerRow {
  const SS14ServerRow({
    this.address = '',
    this.name = '',
    this.description = null,
    this.players = 0,
    this.softMaxPlayers = 0,
    this.tags = const [],
    this.region = null,
    this.language = null,
    this.rolePlay = null,
    this.whitelist = false,
    this.eighteenPlus = false,
    this.favorite = false,
    this.inHistory = false,
    this.authMode = '',
    this.forkId = null,
    this.engineVersion = null,
    this.gameVersion = null,
    this.map = null,
    this.runLevel = null,
    this.lastConnectedAt = null,
    this.source = '',
  });
  final String address;
  final String name;
  final String? description;
  final int players;
  final int softMaxPlayers;
  final List<String> tags;
  final String? region;
  final String? language;
  final String? rolePlay;
  final bool whitelist;
  final bool eighteenPlus;
  final bool favorite;
  final bool inHistory;
  final String authMode;
  final String? forkId;
  final String? engineVersion;
  final String? gameVersion;
  final String? map;
  final int? runLevel;
  final String? lastConnectedAt;
  final String source;

  factory SS14ServerRow.fromJson(Map<String, dynamic> json) =>
      SS14ServerRow(
        address: _string(json['address']),
        name: _string(json['name']),
        description: _stringOrNull(json['description']),
        players: _int(json['players']),
        softMaxPlayers: _int(json['softMaxPlayers']),
        tags: _list(json['tags'], (item) => _string(item)),
        region: _stringOrNull(json['region']),
        language: _stringOrNull(json['language']),
        rolePlay: _stringOrNull(json['rolePlay']),
        whitelist: _bool(json['whitelist']),
        eighteenPlus: _bool(json['eighteenPlus']),
        favorite: _bool(json['favorite']),
        inHistory: _bool(json['inHistory']),
        authMode: _string(json['authMode']),
        forkId: _stringOrNull(json['forkId']),
        engineVersion: _stringOrNull(json['engineVersion']),
        gameVersion: _stringOrNull(json['gameVersion']),
        map: _stringOrNull(json['map']),
        runLevel: _intOrNull(json['runLevel']),
        lastConnectedAt: _stringOrNull(json['lastConnectedAt']),
        source: _string(json['source']),
      );

  Map<String, dynamic> toJson() => {
        'address': address,
        'name': name,
        'description': description,
        'players': players,
        'softMaxPlayers': softMaxPlayers,
        'tags': tags,
        'region': region,
        'language': language,
        'rolePlay': rolePlay,
        'whitelist': whitelist,
        'eighteenPlus': eighteenPlus,
        'favorite': favorite,
        'inHistory': inHistory,
        'authMode': authMode,
        'forkId': forkId,
        'engineVersion': engineVersion,
        'gameVersion': gameVersion,
        'map': map,
        'runLevel': runLevel,
        'lastConnectedAt': lastConnectedAt,
        'source': source,
      };
}

class SS14SessionList {
  const SS14SessionList({
    this.sessions = const [],
  });
  final List<SS14SessionRow> sessions;

  factory SS14SessionList.fromJson(Map<String, dynamic> json) =>
      SS14SessionList(
        sessions: _list(json['sessions'], (item) => SS14SessionRow.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'sessions': [for (final item in sessions) item.toJson()],
      };
}

class SS14SessionRow {
  const SS14SessionRow({
    this.processId = 0,
    this.mainModule = '',
    this.versionId = 0,
    this.forkId = '',
    this.forkVersion = '',
    this.engineVersion = null,
  });
  final int processId;
  final String mainModule;
  final int versionId;
  final String forkId;
  final String forkVersion;
  final String? engineVersion;

  factory SS14SessionRow.fromJson(Map<String, dynamic> json) =>
      SS14SessionRow(
        processId: _int(json['processId']),
        mainModule: _string(json['mainModule']),
        versionId: _int(json['versionId']),
        forkId: _string(json['forkId']),
        forkVersion: _string(json['forkVersion']),
        engineVersion: _stringOrNull(json['engineVersion']),
      );

  Map<String, dynamic> toJson() => {
        'processId': processId,
        'mainModule': mainModule,
        'versionId': versionId,
        'forkId': forkId,
        'forkVersion': forkVersion,
        'engineVersion': engineVersion,
      };
}

class SS14SettingsView {
  const SS14SettingsView({
    this.extraArguments = null,
  });
  final String? extraArguments;

  factory SS14SettingsView.fromJson(Map<String, dynamic> json) =>
      SS14SettingsView(
        extraArguments: _stringOrNull(json['extraArguments']),
      );

  Map<String, dynamic> toJson() => {
        'extraArguments': extraArguments,
      };
}

class SS14StatusView {
  const SS14StatusView({
    this.engines = const [],
    this.content = const [],
    this.favorites = const [],
    this.historyCount = 0,
    this.selectedServer = null,
    this.accountId = null,
    this.accountName = null,
    this.accountsAvailable = false,
    this.running = false,
    this.next = '',
  });
  final List<SS14EngineRow> engines;
  final List<SS14ContentRow> content;
  final List<SS14FavoriteRow> favorites;
  final int historyCount;
  final String? selectedServer;
  final String? accountId;
  final String? accountName;
  final bool accountsAvailable;
  final bool running;
  final String next;

  factory SS14StatusView.fromJson(Map<String, dynamic> json) =>
      SS14StatusView(
        engines: _list(json['engines'], (item) => SS14EngineRow.fromJson(_object(item))),
        content: _list(json['content'], (item) => SS14ContentRow.fromJson(_object(item))),
        favorites: _list(json['favorites'], (item) => SS14FavoriteRow.fromJson(_object(item))),
        historyCount: _int(json['historyCount']),
        selectedServer: _stringOrNull(json['selectedServer']),
        accountId: _stringOrNull(json['accountId']),
        accountName: _stringOrNull(json['accountName']),
        accountsAvailable: _bool(json['accountsAvailable']),
        running: _bool(json['running']),
        next: _string(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'engines': [for (final item in engines) item.toJson()],
        'content': [for (final item in content) item.toJson()],
        'favorites': [for (final item in favorites) item.toJson()],
        'historyCount': historyCount,
        'selectedServer': selectedServer,
        'accountId': accountId,
        'accountName': accountName,
        'accountsAvailable': accountsAvailable,
        'running': running,
        'next': next,
      };
}

class SS14StopView {
  const SS14StopView({
    this.stopped = const [],
    this.kept = const [],
  });
  final List<int> stopped;
  final List<int> kept;

  factory SS14StopView.fromJson(Map<String, dynamic> json) =>
      SS14StopView(
        stopped: _list(json['stopped'], (item) => _int(item)),
        kept: _list(json['kept'], (item) => _int(item)),
      );

  Map<String, dynamic> toJson() => {
        'stopped': stopped,
        'kept': kept,
      };
}

class SS14StorageView {
  const SS14StorageView({
    this.databaseBytes = 0,
    this.engineBytes = 0,
    this.moduleBytes = 0,
    this.cacheBytes = 0,
    this.totalBytes = 0,
    this.engineCount = 0,
    this.contentVersionCount = 0,
    this.blobCount = 0,
  });
  final int databaseBytes;
  final int engineBytes;
  final int moduleBytes;
  final int cacheBytes;
  final int totalBytes;
  final int engineCount;
  final int contentVersionCount;
  final int blobCount;

  factory SS14StorageView.fromJson(Map<String, dynamic> json) =>
      SS14StorageView(
        databaseBytes: _int(json['databaseBytes']),
        engineBytes: _int(json['engineBytes']),
        moduleBytes: _int(json['moduleBytes']),
        cacheBytes: _int(json['cacheBytes']),
        totalBytes: _int(json['totalBytes']),
        engineCount: _int(json['engineCount']),
        contentVersionCount: _int(json['contentVersionCount']),
        blobCount: _int(json['blobCount']),
      );

  Map<String, dynamic> toJson() => {
        'databaseBytes': databaseBytes,
        'engineBytes': engineBytes,
        'moduleBytes': moduleBytes,
        'cacheBytes': cacheBytes,
        'totalBytes': totalBytes,
        'engineCount': engineCount,
        'contentVersionCount': contentVersionCount,
        'blobCount': blobCount,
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

class StatusInstance {
  const StatusInstance({
    this.name = '',
    this.minecraftVersion = '',
    this.loader = null,
    this.java = '',
    this.mods = 0,
  });
  final String name;
  final String minecraftVersion;
  final String? loader;
  final String java;
  final int mods;

  factory StatusInstance.fromJson(Map<String, dynamic> json) =>
      StatusInstance(
        name: _string(json['name']),
        minecraftVersion: _string(json['minecraftVersion']),
        loader: _stringOrNull(json['loader']),
        java: _string(json['java']),
        mods: _int(json['mods']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'minecraftVersion': minecraftVersion,
        'loader': loader,
        'java': java,
        'mods': mods,
      };
}

class StatusView {
  const StatusView({
    this.version = '',
    this.dataDir = '',
    this.account = null,
    this.instance = null,
    this.instanceCount = 0,
    this.accountCount = 0,
    this.installed = false,
    this.next = '',
    this.notice = '',
  });
  final String version;
  final String dataDir;
  final String? account;
  final StatusInstance? instance;
  final int instanceCount;
  final int accountCount;
  final bool installed;
  final String next;
  final String notice;

  factory StatusView.fromJson(Map<String, dynamic> json) =>
      StatusView(
        version: _string(json['version']),
        dataDir: _string(json['dataDir']),
        account: _stringOrNull(json['account']),
        instance: json['instance'] == null ? null : StatusInstance.fromJson(_object(json['instance'])),
        instanceCount: _int(json['instanceCount']),
        accountCount: _int(json['accountCount']),
        installed: _bool(json['installed']),
        next: _string(json['next']),
        notice: _string(json['notice']),
      );

  Map<String, dynamic> toJson() => {
        'version': version,
        'dataDir': dataDir,
        'account': account,
        'instance': instance?.toJson(),
        'instanceCount': instanceCount,
        'accountCount': accountCount,
        'installed': installed,
        'next': next,
        'notice': notice,
      };
}

class SteamAppStatus {
  const SteamAppStatus({
    this.steamFound = false,
    this.steamRoot = null,
    required this.client,
    required this.session,
    required this.ownership,
    this.appId = 0,
    this.appName = null,
    this.installed = false,
    this.installState = '',
    this.installDirectory = null,
    this.libraryRoot = null,
    this.buildId = null,
    this.updatedAt = null,
    required this.launch,
    this.prefixExists = false,
    this.prefixVersion = null,
    this.next = '',
    this.manifestIssues = const [],
    this.artwork = null,
    this.transfer = null,
    this.sizeOnDisk = null,
    this.targetBuildId = null,
    this.installedDepots = const [],
    this.sharedDepots = const [],
    this.dlcAppIds = const [],
  });
  final bool steamFound;
  final String? steamRoot;
  final SteamClientState client;
  final SteamSessionState session;
  final SteamOwnershipState ownership;
  final int appId;
  final String? appName;
  final bool installed;
  final String installState;
  final String? installDirectory;
  final String? libraryRoot;
  final String? buildId;
  final String? updatedAt;
  final SteamLaunchConfiguration launch;
  final bool prefixExists;
  final String? prefixVersion;
  final String next;
  final List<SteamManifestIssue> manifestIssues;
  final SteamArtwork? artwork;
  final SteamTransferProgress? transfer;
  final int? sizeOnDisk;
  final String? targetBuildId;
  final List<SteamDepot> installedDepots;
  final List<SteamSharedDepot> sharedDepots;
  final List<int> dlcAppIds;

  factory SteamAppStatus.fromJson(Map<String, dynamic> json) =>
      SteamAppStatus(
        steamFound: _bool(json['steamFound']),
        steamRoot: _stringOrNull(json['steamRoot']),
        client: SteamClientState.fromJson(_object(json['client'])),
        session: SteamSessionState.fromJson(_object(json['session'])),
        ownership: SteamOwnershipState.fromJson(_object(json['ownership'])),
        appId: _int(json['appId']),
        appName: _stringOrNull(json['appName']),
        installed: _bool(json['installed']),
        installState: _string(json['installState']),
        installDirectory: _stringOrNull(json['installDirectory']),
        libraryRoot: _stringOrNull(json['libraryRoot']),
        buildId: _stringOrNull(json['buildId']),
        updatedAt: _stringOrNull(json['updatedAt']),
        launch: SteamLaunchConfiguration.fromJson(_object(json['launch'])),
        prefixExists: _bool(json['prefixExists']),
        prefixVersion: _stringOrNull(json['prefixVersion']),
        next: _string(json['next']),
        manifestIssues: _list(json['manifestIssues'], (item) => SteamManifestIssue.fromJson(_object(item))),
        artwork: json['artwork'] == null ? null : SteamArtwork.fromJson(_object(json['artwork'])),
        transfer: json['transfer'] == null ? null : SteamTransferProgress.fromJson(_object(json['transfer'])),
        sizeOnDisk: _intOrNull(json['sizeOnDisk']),
        targetBuildId: _stringOrNull(json['targetBuildId']),
        installedDepots: _list(json['installedDepots'], (item) => SteamDepot.fromJson(_object(item))),
        sharedDepots: _list(json['sharedDepots'], (item) => SteamSharedDepot.fromJson(_object(item))),
        dlcAppIds: _list(json['dlcAppIds'], (item) => _int(item)),
      );

  Map<String, dynamic> toJson() => {
        'steamFound': steamFound,
        'steamRoot': steamRoot,
        'client': client.toJson(),
        'session': session.toJson(),
        'ownership': ownership.toJson(),
        'appId': appId,
        'appName': appName,
        'installed': installed,
        'installState': installState,
        'installDirectory': installDirectory,
        'libraryRoot': libraryRoot,
        'buildId': buildId,
        'updatedAt': updatedAt,
        'launch': launch.toJson(),
        'prefixExists': prefixExists,
        'prefixVersion': prefixVersion,
        'next': next,
        'manifestIssues': [for (final item in manifestIssues) item.toJson()],
        'artwork': artwork?.toJson(),
        'transfer': transfer?.toJson(),
        'sizeOnDisk': sizeOnDisk,
        'targetBuildId': targetBuildId,
        'installedDepots': [for (final item in installedDepots) item.toJson()],
        'sharedDepots': [for (final item in sharedDepots) item.toJson()],
        'dlcAppIds': dlcAppIds,
      };
}

class SteamAppView {
  const SteamAppView({
    this.appId = 0,
    this.name = '',
    this.installed = false,
    this.installState = '',
    this.buildId = null,
    this.installDirectory = null,
    this.libraryRoot = null,
    this.updatedAt = null,
    this.sizeOnDisk = null,
    this.targetBuildId = null,
    this.transferPercent = null,
    this.installedDepots = const [],
    this.sharedDepots = const [],
    this.dlcAppIds = const [],
  });
  final int appId;
  final String name;
  final bool installed;
  final String installState;
  final String? buildId;
  final String? installDirectory;
  final String? libraryRoot;
  final String? updatedAt;
  final int? sizeOnDisk;
  final String? targetBuildId;
  final int? transferPercent;
  final List<SteamDepot> installedDepots;
  final List<SteamSharedDepot> sharedDepots;
  final List<int> dlcAppIds;

  factory SteamAppView.fromJson(Map<String, dynamic> json) =>
      SteamAppView(
        appId: _int(json['appId']),
        name: _string(json['name']),
        installed: _bool(json['installed']),
        installState: _string(json['installState']),
        buildId: _stringOrNull(json['buildId']),
        installDirectory: _stringOrNull(json['installDirectory']),
        libraryRoot: _stringOrNull(json['libraryRoot']),
        updatedAt: _stringOrNull(json['updatedAt']),
        sizeOnDisk: _intOrNull(json['sizeOnDisk']),
        targetBuildId: _stringOrNull(json['targetBuildId']),
        transferPercent: _intOrNull(json['transferPercent']),
        installedDepots: _list(json['installedDepots'], (item) => SteamDepot.fromJson(_object(item))),
        sharedDepots: _list(json['sharedDepots'], (item) => SteamSharedDepot.fromJson(_object(item))),
        dlcAppIds: _list(json['dlcAppIds'], (item) => _int(item)),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'name': name,
        'installed': installed,
        'installState': installState,
        'buildId': buildId,
        'installDirectory': installDirectory,
        'libraryRoot': libraryRoot,
        'updatedAt': updatedAt,
        'sizeOnDisk': sizeOnDisk,
        'targetBuildId': targetBuildId,
        'transferPercent': transferPercent,
        'installedDepots': [for (final item in installedDepots) item.toJson()],
        'sharedDepots': [for (final item in sharedDepots) item.toJson()],
        'dlcAppIds': dlcAppIds,
      };
}

class SteamArtwork {
  const SteamArtwork({
    this.path = '',
    this.kind = '',
  });
  final String path;
  final String kind;

  factory SteamArtwork.fromJson(Map<String, dynamic> json) =>
      SteamArtwork(
        path: _string(json['path']),
        kind: _string(json['kind']),
      );

  Map<String, dynamic> toJson() => {
        'path': path,
        'kind': kind,
      };
}

class SteamClientState {
  const SteamClientState({
    this.running = false,
    this.pid = null,
    this.detail = '',
  });
  final bool running;
  final int? pid;
  final String detail;

  factory SteamClientState.fromJson(Map<String, dynamic> json) =>
      SteamClientState(
        running: _bool(json['running']),
        pid: _intOrNull(json['pid']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'running': running,
        'pid': pid,
        'detail': detail,
      };
}

class SteamDepot {
  const SteamDepot({
    this.depotId = 0,
    this.manifestId = null,
    this.sizeOnDisk = null,
    this.dlcAppId = null,
  });
  final int depotId;
  final String? manifestId;
  final int? sizeOnDisk;
  final int? dlcAppId;

  factory SteamDepot.fromJson(Map<String, dynamic> json) =>
      SteamDepot(
        depotId: _int(json['depotId']),
        manifestId: _stringOrNull(json['manifestId']),
        sizeOnDisk: _intOrNull(json['sizeOnDisk']),
        dlcAppId: _intOrNull(json['dlcAppId']),
      );

  Map<String, dynamic> toJson() => {
        'depotId': depotId,
        'manifestId': manifestId,
        'sizeOnDisk': sizeOnDisk,
        'dlcAppId': dlcAppId,
      };
}

class SteamDiscoveryReport {
  const SteamDiscoveryReport({
    this.root = null,
    this.searched = const [],
    this.libraries = const [],
    this.detail = '',
  });
  final String? root;
  final List<String> searched;
  final List<String> libraries;
  final String detail;

  factory SteamDiscoveryReport.fromJson(Map<String, dynamic> json) =>
      SteamDiscoveryReport(
        root: _stringOrNull(json['root']),
        searched: _list(json['searched'], (item) => _string(item)),
        libraries: _list(json['libraries'], (item) => _string(item)),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'root': root,
        'searched': searched,
        'libraries': libraries,
        'detail': detail,
      };
}

class SteamDoctorView {
  const SteamDoctorView({
    required this.discovery,
    required this.client,
    required this.session,
    this.apps = 0,
    this.games = 0,
    this.issues = const [],
  });
  final SteamDiscoveryReport discovery;
  final SteamClientState client;
  final SteamSessionState session;
  final int apps;
  final int games;
  final List<SteamManifestIssue> issues;

  factory SteamDoctorView.fromJson(Map<String, dynamic> json) =>
      SteamDoctorView(
        discovery: SteamDiscoveryReport.fromJson(_object(json['discovery'])),
        client: SteamClientState.fromJson(_object(json['client'])),
        session: SteamSessionState.fromJson(_object(json['session'])),
        apps: _int(json['apps']),
        games: _int(json['games']),
        issues: _list(json['issues'], (item) => SteamManifestIssue.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'discovery': discovery.toJson(),
        'client': client.toJson(),
        'session': session.toJson(),
        'apps': apps,
        'games': games,
        'issues': [for (final item in issues) item.toJson()],
      };
}

class SteamLaunchConfiguration {
  const SteamLaunchConfiguration({
    this.appId = 0,
    this.userId = null,
    this.launchOptions = null,
    this.compatTool = null,
    this.compatConfig = null,
    this.compatPriority = null,
    this.compatToolInstalled = null,
    this.compatToolVersion = null,
    this.hasLaunchOptions = false,
    this.hasCompatTool = false,
    this.compatToolIsGlobal = false,
    this.detail = '',
  });
  final int appId;
  final String? userId;
  final String? launchOptions;
  final String? compatTool;
  final String? compatConfig;
  final int? compatPriority;
  final bool? compatToolInstalled;
  final String? compatToolVersion;
  final bool hasLaunchOptions;
  final bool hasCompatTool;
  final bool compatToolIsGlobal;
  final String detail;

  factory SteamLaunchConfiguration.fromJson(Map<String, dynamic> json) =>
      SteamLaunchConfiguration(
        appId: _int(json['appId']),
        userId: _stringOrNull(json['userId']),
        launchOptions: _stringOrNull(json['launchOptions']),
        compatTool: _stringOrNull(json['compatTool']),
        compatConfig: _stringOrNull(json['compatConfig']),
        compatPriority: _intOrNull(json['compatPriority']),
        compatToolInstalled: _boolOrNull(json['compatToolInstalled']),
        compatToolVersion: _stringOrNull(json['compatToolVersion']),
        hasLaunchOptions: _bool(json['hasLaunchOptions']),
        hasCompatTool: _bool(json['hasCompatTool']),
        compatToolIsGlobal: _bool(json['compatToolIsGlobal']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'userId': userId,
        'launchOptions': launchOptions,
        'compatTool': compatTool,
        'compatConfig': compatConfig,
        'compatPriority': compatPriority,
        'compatToolInstalled': compatToolInstalled,
        'compatToolVersion': compatToolVersion,
        'hasLaunchOptions': hasLaunchOptions,
        'hasCompatTool': hasCompatTool,
        'compatToolIsGlobal': compatToolIsGlobal,
        'detail': detail,
      };
}

class SteamManifestIssue {
  const SteamManifestIssue({
    this.appId = 0,
    this.path = '',
    this.detail = '',
  });
  final int appId;
  final String path;
  final String detail;

  factory SteamManifestIssue.fromJson(Map<String, dynamic> json) =>
      SteamManifestIssue(
        appId: _int(json['appId']),
        path: _string(json['path']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'path': path,
        'detail': detail,
      };
}

class SteamOwnershipState {
  const SteamOwnershipState({
    this.known = false,
    this.owned = false,
    this.detail = '',
  });
  final bool known;
  final bool owned;
  final String detail;

  factory SteamOwnershipState.fromJson(Map<String, dynamic> json) =>
      SteamOwnershipState(
        known: _bool(json['known']),
        owned: _bool(json['owned']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'known': known,
        'owned': owned,
        'detail': detail,
      };
}

class SteamSessionState {
  const SteamSessionState({
    this.known = false,
    this.accountId = null,
    this.accountName = null,
    this.personaName = null,
    this.lastLogin = null,
    this.detail = '',
  });
  final bool known;
  final String? accountId;
  final String? accountName;
  final String? personaName;
  final String? lastLogin;
  final String detail;

  factory SteamSessionState.fromJson(Map<String, dynamic> json) =>
      SteamSessionState(
        known: _bool(json['known']),
        accountId: _stringOrNull(json['accountId']),
        accountName: _stringOrNull(json['accountName']),
        personaName: _stringOrNull(json['personaName']),
        lastLogin: _stringOrNull(json['lastLogin']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'known': known,
        'accountId': accountId,
        'accountName': accountName,
        'personaName': personaName,
        'lastLogin': lastLogin,
        'detail': detail,
      };
}

class SteamSharedDepot {
  const SteamSharedDepot({
    this.depotId = 0,
    this.appId = 0,
  });
  final int depotId;
  final int appId;

  factory SteamSharedDepot.fromJson(Map<String, dynamic> json) =>
      SteamSharedDepot(
        depotId: _int(json['depotId']),
        appId: _int(json['appId']),
      );

  Map<String, dynamic> toJson() => {
        'depotId': depotId,
        'appId': appId,
      };
}

class SteamTransferProgress {
  const SteamTransferProgress({
    this.bytesDownloaded = 0,
    this.bytesToDownload = 0,
    this.bytesStaged = 0,
    this.bytesToStage = 0,
    this.completedBytes = 0,
    this.totalBytes = 0,
    this.remainingBytes = 0,
    this.isActive = false,
    this.percent = null,
  });
  final int bytesDownloaded;
  final int bytesToDownload;
  final int bytesStaged;
  final int bytesToStage;
  final int completedBytes;
  final int totalBytes;
  final int remainingBytes;
  final bool isActive;
  final int? percent;

  factory SteamTransferProgress.fromJson(Map<String, dynamic> json) =>
      SteamTransferProgress(
        bytesDownloaded: _int(json['bytesDownloaded']),
        bytesToDownload: _int(json['bytesToDownload']),
        bytesStaged: _int(json['bytesStaged']),
        bytesToStage: _int(json['bytesToStage']),
        completedBytes: _int(json['completedBytes']),
        totalBytes: _int(json['totalBytes']),
        remainingBytes: _int(json['remainingBytes']),
        isActive: _bool(json['isActive']),
        percent: _intOrNull(json['percent']),
      );

  Map<String, dynamic> toJson() => {
        'bytesDownloaded': bytesDownloaded,
        'bytesToDownload': bytesToDownload,
        'bytesStaged': bytesStaged,
        'bytesToStage': bytesToStage,
        'completedBytes': completedBytes,
        'totalBytes': totalBytes,
        'remainingBytes': remainingBytes,
        'isActive': isActive,
        'percent': percent,
      };
}

class SteamWorkshopDownloadItemView {
  const SteamWorkshopDownloadItemView({
    this.itemId = 0,
    this.path = null,
    this.settled = false,
    this.alreadyPresent = false,
    this.recordedBytes = null,
    this.actualBytes = null,
    this.integrity = null,
    this.detail = null,
  });
  final int itemId;
  final String? path;
  final bool settled;
  final bool alreadyPresent;
  final int? recordedBytes;
  final int? actualBytes;
  final String? integrity;
  final String? detail;

  factory SteamWorkshopDownloadItemView.fromJson(Map<String, dynamic> json) =>
      SteamWorkshopDownloadItemView(
        itemId: _int(json['itemId']),
        path: _stringOrNull(json['path']),
        settled: _bool(json['settled']),
        alreadyPresent: _bool(json['alreadyPresent']),
        recordedBytes: _intOrNull(json['recordedBytes']),
        actualBytes: _intOrNull(json['actualBytes']),
        integrity: _stringOrNull(json['integrity']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'itemId': itemId,
        'path': path,
        'settled': settled,
        'alreadyPresent': alreadyPresent,
        'recordedBytes': recordedBytes,
        'actualBytes': actualBytes,
        'integrity': integrity,
        'detail': detail,
      };
}

class SteamWorkshopDownloadView {
  const SteamWorkshopDownloadView({
    this.appId = 0,
    this.requested = false,
    this.verified = false,
    this.items = const [],
  });
  final int appId;
  final bool requested;
  final bool verified;
  final List<SteamWorkshopDownloadItemView> items;

  factory SteamWorkshopDownloadView.fromJson(Map<String, dynamic> json) =>
      SteamWorkshopDownloadView(
        appId: _int(json['appId']),
        requested: _bool(json['requested']),
        verified: _bool(json['verified']),
        items: _list(json['items'], (item) => SteamWorkshopDownloadItemView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'requested': requested,
        'verified': verified,
        'items': [for (final item in items) item.toJson()],
      };
}

class SteamWorkshopIntegrity {
  const SteamWorkshopIntegrity({
    this.itemId = 0,
    this.state = '',
    this.expectedBytes = null,
    this.actualBytes = null,
    this.path = null,
    this.detail = null,
    this.isComplete = false,
    this.needsRefresh = false,
  });
  final int itemId;
  final String state;
  final int? expectedBytes;
  final int? actualBytes;
  final String? path;
  final String? detail;
  final bool isComplete;
  final bool needsRefresh;

  factory SteamWorkshopIntegrity.fromJson(Map<String, dynamic> json) =>
      SteamWorkshopIntegrity(
        itemId: _int(json['itemId']),
        state: _string(json['state']),
        expectedBytes: _intOrNull(json['expectedBytes']),
        actualBytes: _intOrNull(json['actualBytes']),
        path: _stringOrNull(json['path']),
        detail: _stringOrNull(json['detail']),
        isComplete: _bool(json['isComplete']),
        needsRefresh: _bool(json['needsRefresh']),
      );

  Map<String, dynamic> toJson() => {
        'itemId': itemId,
        'state': state,
        'expectedBytes': expectedBytes,
        'actualBytes': actualBytes,
        'path': path,
        'detail': detail,
        'isComplete': isComplete,
        'needsRefresh': needsRefresh,
      };
}

class SteamWorkshopItemView {
  const SteamWorkshopItemView({
    this.itemId = 0,
    this.size = 0,
    this.updatedAt = null,
    this.path = null,
    this.integrity = null,
    this.actualBytes = null,
    this.detail = null,
  });
  final int itemId;
  final int size;
  final String? updatedAt;
  final String? path;
  final String? integrity;
  final int? actualBytes;
  final String? detail;

  factory SteamWorkshopItemView.fromJson(Map<String, dynamic> json) =>
      SteamWorkshopItemView(
        itemId: _int(json['itemId']),
        size: _int(json['size']),
        updatedAt: _stringOrNull(json['updatedAt']),
        path: _stringOrNull(json['path']),
        integrity: _stringOrNull(json['integrity']),
        actualBytes: _intOrNull(json['actualBytes']),
        detail: _stringOrNull(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'itemId': itemId,
        'size': size,
        'updatedAt': updatedAt,
        'path': path,
        'integrity': integrity,
        'actualBytes': actualBytes,
        'detail': detail,
      };
}

class SteamWorkshopView {
  const SteamWorkshopView({
    this.appId = 0,
    this.verified = false,
    this.items = const [],
  });
  final int appId;
  final bool verified;
  final List<SteamWorkshopItemView> items;

  factory SteamWorkshopView.fromJson(Map<String, dynamic> json) =>
      SteamWorkshopView(
        appId: _int(json['appId']),
        verified: _bool(json['verified']),
        items: _list(json['items'], (item) => SteamWorkshopItemView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'verified': verified,
        'items': [for (final item in items) item.toJson()],
      };
}

class SunriseAccountView {
  const SunriseAccountView({
    this.onlineReady = false,
    this.accountId = null,
    this.message = '',
  });
  final bool onlineReady;
  final String? accountId;
  final String message;

  factory SunriseAccountView.fromJson(Map<String, dynamic> json) =>
      SunriseAccountView(
        onlineReady: _bool(json['onlineReady']),
        accountId: _stringOrNull(json['accountId']),
        message: _string(json['message']),
      );

  Map<String, dynamic> toJson() => {
        'onlineReady': onlineReady,
        'accountId': accountId,
        'message': message,
      };
}

class SunriseImportView {
  const SunriseImportView({
    this.id = '',
    this.name = '',
    this.kind = '',
    this.home = '',
  });
  final String id;
  final String name;
  final String kind;
  final String home;

  factory SunriseImportView.fromJson(Map<String, dynamic> json) =>
      SunriseImportView(
        id: _string(json['id']),
        name: _string(json['name']),
        kind: _string(json['kind']),
        home: _string(json['home']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'kind': kind,
        'home': home,
      };
}

class SunriseInstanceList {
  const SunriseInstanceList({
    this.instances = const [],
  });
  final List<SunriseInstanceView> instances;

  factory SunriseInstanceList.fromJson(Map<String, dynamic> json) =>
      SunriseInstanceList(
        instances: _list(json['instances'], (item) => SunriseInstanceView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instances': [for (final item in instances) item.toJson()],
      };
}

class SunriseInstanceView {
  const SunriseInstanceView({
    this.id = '',
    this.name = '',
    this.kind = '',
    this.home = '',
    this.icon = null,
    this.group = null,
    this.selected = false,
    this.version = '',
    this.versionLabel = null,
    this.minecraft = null,
    this.loader = null,
    this.javaHome = null,
    this.memoryMiB = null,
    this.jvmArguments = null,
    this.window = null,
    this.playedSeconds = 0,
    this.lastPlayedMilliseconds = null,
  });
  final String id;
  final String name;
  final String kind;
  final String home;
  final String? icon;
  final String? group;
  final bool selected;
  final String version;
  final String? versionLabel;
  final String? minecraft;
  final String? loader;
  final String? javaHome;
  final int? memoryMiB;
  final String? jvmArguments;
  final String? window;
  final int playedSeconds;
  final int? lastPlayedMilliseconds;

  factory SunriseInstanceView.fromJson(Map<String, dynamic> json) =>
      SunriseInstanceView(
        id: _string(json['id']),
        name: _string(json['name']),
        kind: _string(json['kind']),
        home: _string(json['home']),
        icon: _stringOrNull(json['icon']),
        group: _stringOrNull(json['group']),
        selected: _bool(json['selected']),
        version: _string(json['version']),
        versionLabel: _stringOrNull(json['versionLabel']),
        minecraft: _stringOrNull(json['minecraft']),
        loader: _stringOrNull(json['loader']),
        javaHome: _stringOrNull(json['javaHome']),
        memoryMiB: _intOrNull(json['memoryMiB']),
        jvmArguments: _stringOrNull(json['jvmArguments']),
        window: _stringOrNull(json['window']),
        playedSeconds: _int(json['playedSeconds']),
        lastPlayedMilliseconds: _intOrNull(json['lastPlayedMilliseconds']),
      );

  Map<String, dynamic> toJson() => {
        'id': id,
        'name': name,
        'kind': kind,
        'home': home,
        'icon': icon,
        'group': group,
        'selected': selected,
        'version': version,
        'versionLabel': versionLabel,
        'minecraft': minecraft,
        'loader': loader,
        'javaHome': javaHome,
        'memoryMiB': memoryMiB,
        'jvmArguments': jvmArguments,
        'window': window,
        'playedSeconds': playedSeconds,
        'lastPlayedMilliseconds': lastPlayedMilliseconds,
      };
}

class SunriseModList {
  const SunriseModList({
    this.instanceId = '',
    this.mods = const [],
  });
  final String instanceId;
  final List<SunriseModView> mods;

  factory SunriseModList.fromJson(Map<String, dynamic> json) =>
      SunriseModList(
        instanceId: _string(json['instanceId']),
        mods: _list(json['mods'], (item) => SunriseModView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'instanceId': instanceId,
        'mods': [for (final item in mods) item.toJson()],
      };
}

class SunriseModView {
  const SunriseModView({
    this.title = '',
    this.slug = '',
    this.version = '',
    this.source = '',
    this.file = '',
  });
  final String title;
  final String slug;
  final String version;
  final String source;
  final String file;

  factory SunriseModView.fromJson(Map<String, dynamic> json) =>
      SunriseModView(
        title: _string(json['title']),
        slug: _string(json['slug']),
        version: _string(json['version']),
        source: _string(json['source']),
        file: _string(json['file']),
      );

  Map<String, dynamic> toJson() => {
        'title': title,
        'slug': slug,
        'version': version,
        'source': source,
        'file': file,
      };
}

class SunrisePackList {
  const SunrisePackList({
    this.packs = const [],
  });
  final List<SunrisePackView> packs;

  factory SunrisePackList.fromJson(Map<String, dynamic> json) =>
      SunrisePackList(
        packs: _list(json['packs'], (item) => SunrisePackView.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'packs': [for (final item in packs) item.toJson()],
      };
}

class SunrisePackView {
  const SunrisePackView({
    this.name = '',
    this.path = '',
    this.bytes = 0,
  });
  final String name;
  final String path;
  final int bytes;

  factory SunrisePackView.fromJson(Map<String, dynamic> json) =>
      SunrisePackView(
        name: _string(json['name']),
        path: _string(json['path']),
        bytes: _int(json['bytes']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'path': path,
        'bytes': bytes,
      };
}

class SunriseResultView {
  const SunriseResultView({
    this.operation = '',
    this.tag = '',
    this.minecraft = null,
    this.directory = null,
    this.resources = null,
    this.next = null,
  });
  final String operation;
  final String tag;
  final String? minecraft;
  final String? directory;
  final String? resources;
  final String? next;

  factory SunriseResultView.fromJson(Map<String, dynamic> json) =>
      SunriseResultView(
        operation: _string(json['operation']),
        tag: _string(json['tag']),
        minecraft: _stringOrNull(json['minecraft']),
        directory: _stringOrNull(json['directory']),
        resources: _stringOrNull(json['resources']),
        next: _stringOrNull(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'operation': operation,
        'tag': tag,
        'minecraft': minecraft,
        'directory': directory,
        'resources': resources,
        'next': next,
      };
}

class SunriseStatusView {
  const SunriseStatusView({
    this.installation = '',
    this.launcherVersion = '',
    this.build = null,
    this.prepared = false,
    this.selectedInstanceId = null,
    this.playSession = '',
    this.next = null,
    this.instances = const [],
    this.notice = '',
  });
  final String installation;
  final String launcherVersion;
  final String? build;
  final bool prepared;
  final String? selectedInstanceId;
  final String playSession;
  final String? next;
  final List<SunriseInstanceView> instances;
  final String notice;

  factory SunriseStatusView.fromJson(Map<String, dynamic> json) =>
      SunriseStatusView(
        installation: _string(json['installation']),
        launcherVersion: _string(json['launcherVersion']),
        build: _stringOrNull(json['build']),
        prepared: _bool(json['prepared']),
        selectedInstanceId: _stringOrNull(json['selectedInstanceId']),
        playSession: _string(json['playSession']),
        next: _stringOrNull(json['next']),
        instances: _list(json['instances'], (item) => SunriseInstanceView.fromJson(_object(item))),
        notice: _string(json['notice']),
      );

  Map<String, dynamic> toJson() => {
        'installation': installation,
        'launcherVersion': launcherVersion,
        'build': build,
        'prepared': prepared,
        'selectedInstanceId': selectedInstanceId,
        'playSession': playSession,
        'next': next,
        'instances': [for (final item in instances) item.toJson()],
        'notice': notice,
      };
}

class SunriseVersionList {
  const SunriseVersionList({
    this.versions = const [],
    this.selected = null,
  });
  final List<SunriseVersionView> versions;
  final String? selected;

  factory SunriseVersionList.fromJson(Map<String, dynamic> json) =>
      SunriseVersionList(
        versions: _list(json['versions'], (item) => SunriseVersionView.fromJson(_object(item))),
        selected: _stringOrNull(json['selected']),
      );

  Map<String, dynamic> toJson() => {
        'versions': [for (final item in versions) item.toJson()],
        'selected': selected,
      };
}

class SunriseVersionView {
  const SunriseVersionView({
    this.tag = '',
    this.name = null,
    this.date = null,
    this.installed = false,
    this.availableHere = false,
    this.prerelease = false,
    this.selected = false,
  });
  final String tag;
  final String? name;
  final String? date;
  final bool installed;
  final bool availableHere;
  final bool prerelease;
  final bool selected;

  factory SunriseVersionView.fromJson(Map<String, dynamic> json) =>
      SunriseVersionView(
        tag: _string(json['tag']),
        name: _stringOrNull(json['name']),
        date: _stringOrNull(json['date']),
        installed: _bool(json['installed']),
        availableHere: _bool(json['availableHere']),
        prerelease: _bool(json['prerelease']),
        selected: _bool(json['selected']),
      );

  Map<String, dynamic> toJson() => {
        'tag': tag,
        'name': name,
        'date': date,
        'installed': installed,
        'availableHere': availableHere,
        'prerelease': prerelease,
        'selected': selected,
      };
}

class TerrariaApp {
  const TerrariaApp({
    this.edition = '',
    this.appId = 0,
    this.displayName = '',
    this.installed = false,
    this.installDirectory = null,
    this.buildId = null,
    this.updatedAt = null,
    this.installState = '',
    this.stateFlags = 0,
    this.dlcAppIds = const [],
  });
  final String edition;
  final int appId;
  final String displayName;
  final bool installed;
  final String? installDirectory;
  final String? buildId;
  final String? updatedAt;
  final String installState;
  final int stateFlags;
  final List<int> dlcAppIds;

  factory TerrariaApp.fromJson(Map<String, dynamic> json) =>
      TerrariaApp(
        edition: _string(json['edition']),
        appId: _int(json['appId']),
        displayName: _string(json['displayName']),
        installed: _bool(json['installed']),
        installDirectory: _stringOrNull(json['installDirectory']),
        buildId: _stringOrNull(json['buildId']),
        updatedAt: _stringOrNull(json['updatedAt']),
        installState: _string(json['installState']),
        stateFlags: _int(json['stateFlags']),
        dlcAppIds: _list(json['dlcAppIds'], (item) => _int(item)),
      );

  Map<String, dynamic> toJson() => {
        'edition': edition,
        'appId': appId,
        'displayName': displayName,
        'installed': installed,
        'installDirectory': installDirectory,
        'buildId': buildId,
        'updatedAt': updatedAt,
        'installState': installState,
        'stateFlags': stateFlags,
        'dlcAppIds': dlcAppIds,
      };
}

class TerrariaBootstrapState {
  const TerrariaBootstrapState({
    this.known = false,
    this.pending = false,
    this.detail = '',
  });
  final bool known;
  final bool pending;
  final String detail;

  factory TerrariaBootstrapState.fromJson(Map<String, dynamic> json) =>
      TerrariaBootstrapState(
        known: _bool(json['known']),
        pending: _bool(json['pending']),
        detail: _string(json['detail']),
      );

  Map<String, dynamic> toJson() => {
        'known': known,
        'pending': pending,
        'detail': detail,
      };
}

class TerrariaCatalogVersion {
  const TerrariaCatalogVersion({
    this.modVersion = '',
    this.tModLoaderVersion = '',
  });
  final String modVersion;
  final String tModLoaderVersion;

  factory TerrariaCatalogVersion.fromJson(Map<String, dynamic> json) =>
      TerrariaCatalogVersion(
        modVersion: _string(json['modVersion']),
        tModLoaderVersion: _string(json['tModLoaderVersion']),
      );

  Map<String, dynamic> toJson() => {
        'modVersion': modVersion,
        'tModLoaderVersion': tModLoaderVersion,
      };
}

class TerrariaLayout {
  const TerrariaLayout({
    this.dataRoot = '',
    this.tModLoaderRoot = '',
    this.mods = '',
    this.enabledFile = '',
    this.betaKey = null,
    this.worlds = '',
    this.players = '',
  });
  final String dataRoot;
  final String tModLoaderRoot;
  final String mods;
  final String enabledFile;
  final String? betaKey;
  final String worlds;
  final String players;

  factory TerrariaLayout.fromJson(Map<String, dynamic> json) =>
      TerrariaLayout(
        dataRoot: _string(json['dataRoot']),
        tModLoaderRoot: _string(json['tModLoaderRoot']),
        mods: _string(json['mods']),
        enabledFile: _string(json['enabledFile']),
        betaKey: _stringOrNull(json['betaKey']),
        worlds: _string(json['worlds']),
        players: _string(json['players']),
      );

  Map<String, dynamic> toJson() => {
        'dataRoot': dataRoot,
        'tModLoaderRoot': tModLoaderRoot,
        'mods': mods,
        'enabledFile': enabledFile,
        'betaKey': betaKey,
        'worlds': worlds,
        'players': players,
      };
}

class TerrariaLocalFile {
  const TerrariaLocalFile({
    this.name = '',
    this.path = '',
    this.bytes = 0,
    this.modifiedUtc = '',
  });
  final String name;
  final String path;
  final int bytes;
  final String modifiedUtc;

  factory TerrariaLocalFile.fromJson(Map<String, dynamic> json) =>
      TerrariaLocalFile(
        name: _string(json['name']),
        path: _string(json['path']),
        bytes: _int(json['bytes']),
        modifiedUtc: _string(json['modifiedUtc']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'path': path,
        'bytes': bytes,
        'modifiedUtc': modifiedUtc,
      };
}

class TerrariaLocalListView {
  const TerrariaLocalListView({
    this.kind = '',
    this.files = const [],
  });
  final String kind;
  final List<TerrariaLocalFile> files;

  factory TerrariaLocalListView.fromJson(Map<String, dynamic> json) =>
      TerrariaLocalListView(
        kind: _string(json['kind']),
        files: _list(json['files'], (item) => TerrariaLocalFile.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'kind': kind,
        'files': [for (final item in files) item.toJson()],
      };
}

class TerrariaMod {
  const TerrariaMod({
    this.name = '',
    this.displayName = '',
    this.version = '',
    this.enabled = false,
    this.source = '',
    this.workshopId = null,
    this.path = '',
  });
  final String name;
  final String displayName;
  final String version;
  final bool enabled;
  final String source;
  final int? workshopId;
  final String path;

  factory TerrariaMod.fromJson(Map<String, dynamic> json) =>
      TerrariaMod(
        name: _string(json['name']),
        displayName: _string(json['displayName']),
        version: _string(json['version']),
        enabled: _bool(json['enabled']),
        source: _string(json['source']),
        workshopId: _intOrNull(json['workshopId']),
        path: _string(json['path']),
      );

  Map<String, dynamic> toJson() => {
        'name': name,
        'displayName': displayName,
        'version': version,
        'enabled': enabled,
        'source': source,
        'workshopId': workshopId,
        'path': path,
      };
}

class TerrariaModInfo {
  const TerrariaModInfo({
    this.workshopId = 0,
    this.internalName = '',
    this.displayName = '',
    this.version = '',
    this.references = const [],
    this.versions = const [],
    this.enabledName = '',
  });
  final int workshopId;
  final String internalName;
  final String displayName;
  final String version;
  final List<String> references;
  final List<TerrariaCatalogVersion> versions;
  final String enabledName;

  factory TerrariaModInfo.fromJson(Map<String, dynamic> json) =>
      TerrariaModInfo(
        workshopId: _int(json['workshopId']),
        internalName: _string(json['internalName']),
        displayName: _string(json['displayName']),
        version: _string(json['version']),
        references: _list(json['references'], (item) => _string(item)),
        versions: _list(json['versions'], (item) => TerrariaCatalogVersion.fromJson(_object(item))),
        enabledName: _string(json['enabledName']),
      );

  Map<String, dynamic> toJson() => {
        'workshopId': workshopId,
        'internalName': internalName,
        'displayName': displayName,
        'version': version,
        'references': references,
        'versions': [for (final item in versions) item.toJson()],
        'enabledName': enabledName,
      };
}

class TerrariaModIssue {
  const TerrariaModIssue({
    this.file = '',
    this.reason = '',
  });
  final String file;
  final String reason;

  factory TerrariaModIssue.fromJson(Map<String, dynamic> json) =>
      TerrariaModIssue(
        file: _string(json['file']),
        reason: _string(json['reason']),
      );

  Map<String, dynamic> toJson() => {
        'file': file,
        'reason': reason,
      };
}

class TerrariaModSearchView {
  const TerrariaModSearchView({
    this.mods = const [],
    this.source = '',
    this.fetchedAt = null,
    this.stale = false,
    this.installedTModLoaderVersion = null,
    this.warnings = const [],
  });
  final List<TerrariaModInfo> mods;
  final String source;
  final String? fetchedAt;
  final bool stale;
  final String? installedTModLoaderVersion;
  final List<String> warnings;

  factory TerrariaModSearchView.fromJson(Map<String, dynamic> json) =>
      TerrariaModSearchView(
        mods: _list(json['mods'], (item) => TerrariaModInfo.fromJson(_object(item))),
        source: _string(json['source']),
        fetchedAt: _stringOrNull(json['fetchedAt']),
        stale: _bool(json['stale']),
        installedTModLoaderVersion: _stringOrNull(json['installedTModLoaderVersion']),
        warnings: _list(json['warnings'], (item) => _string(item)),
      );

  Map<String, dynamic> toJson() => {
        'mods': [for (final item in mods) item.toJson()],
        'source': source,
        'fetchedAt': fetchedAt,
        'stale': stale,
        'installedTModLoaderVersion': installedTModLoaderVersion,
        'warnings': warnings,
      };
}

class TerrariaModsView {
  const TerrariaModsView({
    this.mods = const [],
    this.issues = const [],
  });
  final List<TerrariaMod> mods;
  final List<TerrariaModIssue> issues;

  factory TerrariaModsView.fromJson(Map<String, dynamic> json) =>
      TerrariaModsView(
        mods: _list(json['mods'], (item) => TerrariaMod.fromJson(_object(item))),
        issues: _list(json['issues'], (item) => TerrariaModIssue.fromJson(_object(item))),
      );

  Map<String, dynamic> toJson() => {
        'mods': [for (final item in mods) item.toJson()],
        'issues': [for (final item in issues) item.toJson()],
      };
}

class TerrariaStatus {
  const TerrariaStatus({
    this.steamFound = false,
    this.steamRoot = null,
    required this.steamClient,
    required this.steamSession,
    required this.steamOwnership,
    required this.vanilla,
    required this.tModLoader,
    required this.layout,
    this.mods = const [],
    this.discovery = null,
    this.manifestIssues = const [],
    this.modIssues = const [],
    this.workshopIssues = const [],
    required this.bootstrap,
    required this.target,
    this.preferredEdition = '',
    this.readyToPlay = false,
    this.tModLoaderPlayable = false,
    this.next = '',
  });
  final bool steamFound;
  final String? steamRoot;
  final SteamClientState steamClient;
  final SteamSessionState steamSession;
  final SteamOwnershipState steamOwnership;
  final TerrariaApp vanilla;
  final TerrariaApp tModLoader;
  final TerrariaLayout layout;
  final List<TerrariaMod> mods;
  final SteamDiscoveryReport? discovery;
  final List<SteamManifestIssue> manifestIssues;
  final List<TerrariaModIssue> modIssues;
  final List<TerrariaWorkshopIssue> workshopIssues;
  final TerrariaBootstrapState bootstrap;
  final TerrariaTarget target;
  final String preferredEdition;
  final bool readyToPlay;
  final bool tModLoaderPlayable;
  final String next;

  factory TerrariaStatus.fromJson(Map<String, dynamic> json) =>
      TerrariaStatus(
        steamFound: _bool(json['steamFound']),
        steamRoot: _stringOrNull(json['steamRoot']),
        steamClient: SteamClientState.fromJson(_object(json['steamClient'])),
        steamSession: SteamSessionState.fromJson(_object(json['steamSession'])),
        steamOwnership: SteamOwnershipState.fromJson(_object(json['steamOwnership'])),
        vanilla: TerrariaApp.fromJson(_object(json['vanilla'])),
        tModLoader: TerrariaApp.fromJson(_object(json['tModLoader'])),
        layout: TerrariaLayout.fromJson(_object(json['layout'])),
        mods: _list(json['mods'], (item) => TerrariaMod.fromJson(_object(item))),
        discovery: json['discovery'] == null ? null : SteamDiscoveryReport.fromJson(_object(json['discovery'])),
        manifestIssues: _list(json['manifestIssues'], (item) => SteamManifestIssue.fromJson(_object(item))),
        modIssues: _list(json['modIssues'], (item) => TerrariaModIssue.fromJson(_object(item))),
        workshopIssues: _list(json['workshopIssues'], (item) => TerrariaWorkshopIssue.fromJson(_object(item))),
        bootstrap: TerrariaBootstrapState.fromJson(_object(json['bootstrap'])),
        target: TerrariaTarget.fromJson(_object(json['target'])),
        preferredEdition: _string(json['preferredEdition']),
        readyToPlay: _bool(json['readyToPlay']),
        tModLoaderPlayable: _bool(json['tModLoaderPlayable']),
        next: _string(json['next']),
      );

  Map<String, dynamic> toJson() => {
        'steamFound': steamFound,
        'steamRoot': steamRoot,
        'steamClient': steamClient.toJson(),
        'steamSession': steamSession.toJson(),
        'steamOwnership': steamOwnership.toJson(),
        'vanilla': vanilla.toJson(),
        'tModLoader': tModLoader.toJson(),
        'layout': layout.toJson(),
        'mods': [for (final item in mods) item.toJson()],
        'discovery': discovery?.toJson(),
        'manifestIssues': [for (final item in manifestIssues) item.toJson()],
        'modIssues': [for (final item in modIssues) item.toJson()],
        'workshopIssues': [for (final item in workshopIssues) item.toJson()],
        'bootstrap': bootstrap.toJson(),
        'target': target.toJson(),
        'preferredEdition': preferredEdition,
        'readyToPlay': readyToPlay,
        'tModLoaderPlayable': tModLoaderPlayable,
        'next': next,
      };
}

class TerrariaTarget {
  const TerrariaTarget({
    this.runtime = '',
    this.steamIntegration = '',
    this.supported = false,
    this.workshopHint = '',
  });
  final String runtime;
  final String steamIntegration;
  final bool supported;
  final String workshopHint;

  factory TerrariaTarget.fromJson(Map<String, dynamic> json) =>
      TerrariaTarget(
        runtime: _string(json['runtime']),
        steamIntegration: _string(json['steamIntegration']),
        supported: _bool(json['supported']),
        workshopHint: _string(json['workshopHint']),
      );

  Map<String, dynamic> toJson() => {
        'runtime': runtime,
        'steamIntegration': steamIntegration,
        'supported': supported,
        'workshopHint': workshopHint,
      };
}

class TerrariaWorkshopIssue {
  const TerrariaWorkshopIssue({
    this.appId = 0,
    this.itemId = 0,
    this.path = null,
    this.reason = '',
  });
  final int appId;
  final int itemId;
  final String? path;
  final String reason;

  factory TerrariaWorkshopIssue.fromJson(Map<String, dynamic> json) =>
      TerrariaWorkshopIssue(
        appId: _int(json['appId']),
        itemId: _int(json['itemId']),
        path: _stringOrNull(json['path']),
        reason: _string(json['reason']),
      );

  Map<String, dynamic> toJson() => {
        'appId': appId,
        'itemId': itemId,
        'path': path,
        'reason': reason,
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
