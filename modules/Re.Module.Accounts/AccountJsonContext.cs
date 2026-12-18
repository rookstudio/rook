using System.Text.Json.Serialization;
using Re.Product;

namespace Re.Module.Accounts;

/// <summary>Source-generated JSON metadata for the machine payloads this assembly
/// returns. Registered once with <see cref="PayloadMetadata"/> when the assembly loads.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AccountListEntry))]
[JsonSerializable(typeof(AccountListPayload))]
[JsonSerializable(typeof(AccountDetailPayload))]
[JsonSerializable(typeof(AccountLogoutPayload))]
[JsonSerializable(typeof(AccountHealthPayload))]
[JsonSerializable(typeof(LauncherAccountList))]
[JsonSerializable(typeof(LauncherAccountSelection))]
[JsonSerializable(typeof(LauncherAccountBindingsView))]
[JsonSerializable(typeof(LauncherAccountView))]
internal sealed partial class AccountJsonContext : JsonSerializerContext;
