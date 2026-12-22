using System.Text.Json.Serialization;
using Re.Product;

namespace Re.Modules.Management;

/// <summary>Source-generated JSON metadata for the machine payloads this assembly
/// returns. Registered once with <see cref="PayloadMetadata"/> when the assembly loads.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AssetPackageView))]
[JsonSerializable(typeof(AssetListView))]
[JsonSerializable(typeof(AssetRemoveView))]
[JsonSerializable(typeof(AssetCurrentView))]
[JsonSerializable(typeof(ModuleListView))]
[JsonSerializable(typeof(ModuleShowView))]
[JsonSerializable(typeof(ModuleAuditView))]
[JsonSerializable(typeof(ModuleNewView))]
[JsonSerializable(typeof(ModuleSchemaView))]
[JsonSerializable(typeof(ModuleGrantsView))]
[JsonSerializable(typeof(ModuleInstallView))]
[JsonSerializable(typeof(ModuleRollbackView))]
[JsonSerializable(typeof(ModuleVerifyView))]
[JsonSerializable(typeof(ModuleCheckView))]
[JsonSerializable(typeof(ModulePackView))]
[JsonSerializable(typeof(ModuleIndexView))]
[JsonSerializable(typeof(ModuleIndexInstallView))]
[JsonSerializable(typeof(ModuleRegistryView))]
[JsonSerializable(typeof(ModuleRegistryInstallView))]
[JsonSerializable(typeof(ModuleRegistryUpdateView))]
[JsonSerializable(typeof(ModuleRegistryCheckView))]
[JsonSerializable(typeof(ModuleCleanupView))]
[JsonSerializable(typeof(ModuleCleanupItem))]
[JsonSerializable(typeof(ModuleRemoveView))]
[JsonSerializable(typeof(ModuleCachePruneView))]
[JsonSerializable(typeof(ModuleLockView))]
[JsonSerializable(typeof(ModuleTrustAcceptView))]
[JsonSerializable(typeof(ModuleUnsandboxedMutationView))]
[JsonSerializable(typeof(Re.Product.Api.ModuleUnsandboxedPlanView))]
[JsonSerializable(typeof(ModuleListEntry))]
[JsonSerializable(typeof(ModuleHealthView))]
[JsonSerializable(typeof(ModuleConflictView))]
[JsonSerializable(typeof(ModuleAuditEntry))]
[JsonSerializable(typeof(ModuleRegistryEntryView))]
[JsonSerializable(typeof(ModuleRegistrySourceView))]
[JsonSerializable(typeof(ModuleRegistryInstalledView))]
[JsonSerializable(typeof(ModuleRegistryUpdateRow))]
[JsonSerializable(typeof(ModuleRegistryCheckEntryView))]
[JsonSerializable(typeof(ModuleIndexPackageView))]
internal sealed partial class ModulesJsonContext : JsonSerializerContext;
