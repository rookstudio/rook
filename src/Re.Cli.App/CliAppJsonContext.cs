using System.Text.Json.Serialization;
using Re.GameKit;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Source-generated JSON metadata for the machine payloads this assembly
/// returns. Registered once with <see cref="PayloadMetadata"/> when the assembly loads.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(BackupCreateView))]
[JsonSerializable(typeof(BackupListPayload))]
[JsonSerializable(typeof(BackupRestoreView))]
[JsonSerializable(typeof(BackupRestoreOutcome))]
[JsonSerializable(typeof(StorageRelocationPreview))]
[JsonSerializable(typeof(TrustRotationPayload))]
[JsonSerializable(typeof(PlayStatsSharePayload))]
[JsonSerializable(typeof(PlayStatsRepairPayload))]
[JsonSerializable(typeof(ProfileImportPayload))]
[JsonSerializable(typeof(LauncherUpdateRollbackView))]
[JsonSerializable(typeof(DesktopUpdateView))]
[JsonSerializable(typeof(DesktopUpdateApplyView))]
[JsonSerializable(typeof(DesktopUpdateRollbackView))]
[JsonSerializable(typeof(LauncherContentPackGenerationList))]
[JsonSerializable(typeof(PackFeedInstall))]
[JsonSerializable(typeof(ContentDownloadList))]
[JsonSerializable(typeof(ContentDownloadItem))]
[JsonSerializable(typeof(ContentFomodPlan))]
internal sealed partial class CliAppJsonContext : JsonSerializerContext;
