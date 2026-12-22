using System.Text.Json.Serialization;

namespace Re.Product;

/// <summary>The stable product settings a GUI edits without hardcoding a storage path. Values are
/// strings on the wire so a new setting does not change the command schema; each definition names
/// its default, allowed values and the environment variable that takes precedence.</summary>
public static class ProductSettingKeys
{
    /// <summary>Module trust policy at startup: <c>permissive</c> or <c>pinned</c>.</summary>
    public const string TrustMode = "modules.trust-mode";

    /// <summary>Host-owned placement policy for all modules: <c>official-guest</c> (default:
    /// grants-bearing modules run in the guest when available, ungranted modules run in-process),
    /// <c>official-in-process</c>, <c>in-process</c> (guest sandbox disabled for every module) or
    /// <c>force-guest</c> (strict: every module needs signed grants and the guest runtime).
    /// Protected host release members always stay in-process. Policy changes apply at startup or
    /// the next daemon generation, never per invocation.</summary>
    public const string ModulePlacement = "modules.placement";

    /// <summary>Registry index URL; empty means the official primary and mirror.</summary>
    public const string RegistryUrl = "registry.url";

    /// <summary>Launcher update channel: <c>stable</c> or <c>beta</c>.</summary>
    public const string UpdateChannel = "updates.channel";

    /// <summary>Signed launcher update manifest URL or local path; empty disables checks.</summary>
    public const string UpdateManifest = "updates.manifest";

    /// <summary>Whether a launch asks for explicit consent: <c>required</c> or <c>off</c>.</summary>
    public const string LaunchConsent = "launch.consent";

    /// <summary>Per-game update policies as a JSON object keyed by game id.</summary>
    public const string UpdatePolicy = ContentUpdateSettingKeys.Policies;

    /// <summary>Maximum games one update run may update at once, 1–4.</summary>
    public const string UpdateMaxConcurrency = ContentUpdateSettingKeys.MaxConcurrency;
}

/// <summary>One resolved setting: the effective value, where it came from, and the closed set a
/// form may offer. <see cref="Source"/> is <c>environment</c>, <c>store</c> or <c>default</c>.</summary>
public sealed record LauncherSettingView(
    string Key,
    string Value,
    string Source,
    string Default,
    string? Description,
    IReadOnlyList<string> Allowed);

/// <summary>Every product setting, stable order.</summary>
public sealed record LauncherSettingsList(IReadOnlyList<LauncherSettingView> Settings);

/// <summary>The result of checking the signed launcher update manifest. A check is successful even
/// when no update is available or no source is configured; <see cref="Available"/> is the answer.</summary>
public sealed record LauncherUpdateView(
    string Channel,
    string CurrentVersion,
    string LatestVersion,
    bool Available,
    bool Verified,
    string Source,
    string? Notes)
{
    /// <summary>The desktop bundle path for a desktop check, or null for a CLI update check.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Path { get; init; }
}

/// <summary>A verified update staged into the CLI root. The running process keeps its old image;
/// the next launch (and the GUI) must restart to use the new tree.</summary>
public sealed record LauncherUpdateApplyView(
    string Version,
    string Path,
    string Archive,
    bool RestartRequired)
{
    /// <summary>What happened to a running daemon during the update, or null when none was
    /// checked.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Daemon { get; init; }
}

/// <summary>Reads and writes the durable product settings. Environment variables keep precedence,
/// so an operator can override a stored value without editing the database.</summary>
public interface ISettingsService
{
    /// <summary>Every setting with its effective value and source.</summary>
    Task<LauncherSettingsList> ListAsync(CancellationToken ct);

    /// <summary>One setting by key.</summary>
    Task<LauncherSettingView> GetAsync(string key, CancellationToken ct);

    /// <summary>Stores one value after validating its key and closed set.</summary>
    Task<LauncherSettingView> SetAsync(string key, string value, CancellationToken ct);
}

/// <summary>A settings refusal with a stable code and an actionable message.</summary>
public sealed class ProductSettingException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code.</summary>
    public string Code { get; } = code;
}
