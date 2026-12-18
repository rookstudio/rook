using System.Text.Json.Serialization;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>Source-generated JSON metadata for the machine payloads this assembly
/// returns. Registered once with <see cref="PayloadMetadata"/> when the assembly loads.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(LibraryEntryList))]
[JsonSerializable(typeof(LibraryEntryDetail))]
[JsonSerializable(typeof(CompletionCacheStatus))]
internal sealed partial class LauncherHostJsonContext : JsonSerializerContext;
