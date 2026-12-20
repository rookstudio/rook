using System.Text.Json.Serialization;

namespace Re.Sandbox.GamesWorker;

/// <summary>Source-generated JSON metadata for every worker report and staged document. Using
/// generated metadata avoids runtime Reflection.Emit assemblies, keeping the confined worker
/// comfortably inside the profile's 64-descriptor limit as well as bounded in work.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = false)]
[JsonSerializable(typeof(StagedOutput))]
[JsonSerializable(typeof(ComponentInfo))]
[JsonSerializable(typeof(MinecraftInstanceInfo))]
[JsonSerializable(typeof(MinecraftJavaInfo))]
[JsonSerializable(typeof(MinecraftLoaderInfo))]
[JsonSerializable(typeof(MinecraftModsInfo))]
[JsonSerializable(typeof(MinecraftAuditReport))]
[JsonSerializable(typeof(ModRecord))]
[JsonSerializable(typeof(MinecraftInventory))]
[JsonSerializable(typeof(TerrariaEnabledInfo))]
[JsonSerializable(typeof(TerrariaAppManifest))]
[JsonSerializable(typeof(TerrariaLoaderInfo))]
[JsonSerializable(typeof(TerrariaWorkshopInfo))]
[JsonSerializable(typeof(TerrariaAuditReport))]
[JsonSerializable(typeof(TerrariaModRecord))]
[JsonSerializable(typeof(TerrariaModPlan))]
[JsonSerializable(typeof(ProbeResult))]
[JsonSerializable(typeof(PentestSummary))]
[JsonSerializable(typeof(PentestReport))]
internal sealed partial class GamesJsonContext : JsonSerializerContext;
