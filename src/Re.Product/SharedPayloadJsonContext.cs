using System.Text.Json.Serialization;

namespace Re.Product;

/// <summary>Source-generated JSON metadata for the shared product payload records that game and
/// module commands return. It supplements the CLI-specific contexts by covering the shared
/// <c>Launcher*</c> and library surface records those module commands return directly, so a
/// module does not have to register first-party contract types on the host's behalf. Registered
/// automatically as the first built-in payload metadata context.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(LauncherInstallPlanView))]
[JsonSerializable(typeof(LauncherInstallResult))]
[JsonSerializable(typeof(LauncherInstanceList))]
[JsonSerializable(typeof(LauncherInstanceView))]
[JsonSerializable(typeof(LauncherLaunchResult))]
[JsonSerializable(typeof(LauncherLoaderVersionList))]
[JsonSerializable(typeof(LauncherLoaderVersionView))]
[JsonSerializable(typeof(LauncherModList))]
[JsonSerializable(typeof(LauncherModSearchResult))]
[JsonSerializable(typeof(LauncherPlayView))]
[JsonSerializable(typeof(LauncherVersionList))]
[JsonSerializable(typeof(LauncherVersionView))]
[JsonSerializable(typeof(LauncherJavaInstallView))]
[JsonSerializable(typeof(LauncherJavaRuntimeList))]
[JsonSerializable(typeof(LauncherJavaRuntimeView))]
[JsonSerializable(typeof(LauncherPackExportView))]
[JsonSerializable(typeof(LauncherPackImportView))]
[JsonSerializable(typeof(LauncherPackView))]
[JsonSerializable(typeof(LauncherSaveSnapshotList))]
[JsonSerializable(typeof(LauncherSnapshotDeleteView))]
[JsonSerializable(typeof(LauncherSnapshotList))]
[JsonSerializable(typeof(LauncherSnapshotRestoreView))]
[JsonSerializable(typeof(LauncherSnapshotView))]
[JsonSerializable(typeof(LauncherStoreCollectionView))]
[JsonSerializable(typeof(LibraryExport))]
[JsonSerializable(typeof(LibraryImportEntry))]
[JsonSerializable(typeof(LibraryImportResult))]
[JsonSerializable(typeof(LocalGameActionResult))]
[JsonSerializable(typeof(LocalGameStatus))]
[JsonSerializable(typeof(PrefixToolResult))]
internal sealed partial class SharedPayloadJsonContext : JsonSerializerContext;
