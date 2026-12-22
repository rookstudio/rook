using Re.Abi;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>The durable product settings record. One row per installation keeps the schema small;
/// settings are a flat string map so adding a key does not need a migration.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record ProductSettingsRecord
{
    public const string ComponentId = "re.product/settings";
    public const int SchemaVersion = 1;

    public Dictionary<string, string> Values { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>One known setting: its key, default, closed set, environment override and description.
/// A definition is the single place the CLI, GUI and startup bridge agree on a setting's meaning.</summary>
internal sealed record ProductSettingDefinition(
    string Key,
    string Default,
    string EnvironmentVariable,
    string Description,
    IReadOnlyList<string> Allowed,
    bool IsHttpsUrl = false,
    bool Internal = false);

/// <summary>Reads and writes product settings through the component store. Environment variables
/// win over stored values, and stored values win over defaults; the reported source makes that
/// precedence visible instead of silently flattening it.</summary>
internal sealed class ProductSettingsService(IStore store, ProductPaths? paths = null) : ISettingsService, IContentUpdatePolicySettings
{
    private static EntityRef Ref() => new(ProductSettingsRecord.ComponentId, "product");

    internal static readonly IReadOnlyList<ProductSettingDefinition> Definitions =
    [
        new(
            ProductSettingKeys.TrustMode,
            "permissive",
            "RL_MODULE_TRUST_MODE",
            "Module trust policy applied at startup.",
            ["permissive", "pinned"]),
        new(
            ProductSettingKeys.ModulePlacement,
            ModulePlacementPolicyText.OfficialGuest,
            "RL_MODULE_PLACEMENT",
            "Host-owned placement policy for all modules. official-guest (default) places any "
            + "module with sandbox.grants.json in the guest when the guest runtime is available "
            + "and all others in-process; on platforms without a guest runtime, granted modules "
            + "run in-process too. official-in-process runs official add-ons in-process even with "
            + "grants while third-party modules keep the grant/no-grant ladder. in-process is the "
            + "compatibility escape hatch: the guest sandbox is disabled and every admitted module "
            + "runs in-process, ignoring grants for placement. force-guest requires signed grants "
            + "for every module and refuses missing grants, missing guest controls or unsandboxed "
            + "grants with no in-process fallback. Protected host release members are always "
            + "in-process. Changes apply on startup or the next daemon generation, never per "
            + "invocation.",
            ModulePlacementPolicyText.Allowed),
        new(
            ProductSettingKeys.RegistryUrl,
            string.Empty,
            "RL_REGISTRY",
            "Registry index URL; empty uses the official primary and mirror.",
            [],
            IsHttpsUrl: true),
        new(
            ProductSettingKeys.UpdateChannel,
            "stable",
            "RL_UPDATE_CHANNEL",
            "Launcher update channel.",
            ["stable", "beta"]),
        new(
            ProductSettingKeys.UpdateManifest,
            OfficialTrust.UpdateManifestUrl,
            "RL_UPDATE_MANIFEST",
            "Signed launcher update manifest URL or local path; empty disables checks.",
            []),
        new(
            ProductSettingKeys.LaunchConsent,
            "required",
            "RL_LAUNCH_CONSENT",
            "Whether launching a game asks for explicit consent.",
            ["required", "off"]),
        new(
            ProductSettingKeys.UpdatePolicy,
            "{}",
            "RL_UPDATE_POLICIES",
            "Per-game update policies as a JSON object keyed by game id.",
            []),
        new(
            ProductSettingKeys.UpdateMaxConcurrency,
            "1",
            "RL_UPDATE_MAX_CONCURRENCY",
            "Maximum games one update run may update at once (1-4).",
            ["1", "2", "3", "4"]),
        new(
            ContentUpdateSettingKeys.CheckCache,
            "{}",
            string.Empty,
            "Durable content-update check results.",
            [],
            Internal: true),
        new(
            GameUpdateSettingKeys.Strict,
            "false",
            string.Empty,
            "Whether a failed mandatory update check blocks launch.",
            ["true", "false"],
            Internal: true),
    ];

    public async Task<LauncherSettingsList> ListAsync(CancellationToken ct)
    {
        var values = await ReadAsync(ct).ConfigureAwait(false);
        return new LauncherSettingsList(
            Definitions
                .Where(definition => !definition.Internal)
                .Select(definition => Resolve(definition, values))
                .ToArray());
    }

    public async Task<LauncherSettingView> GetAsync(string key, CancellationToken ct)
    {
        var definition = Definition(key);
        var values = await ReadAsync(ct).ConfigureAwait(false);
        return Resolve(definition, values);
    }

    public async Task<LauncherSettingView> SetAsync(
        string key, string value, CancellationToken ct)
    {
        var definition = Definition(key);
        var normalized = value.Trim();
        Validate(definition, normalized);
        var record = await store.GetAsync<ProductSettingsRecord>(Ref(), ct)
            .ConfigureAwait(false) ?? new ProductSettingsRecord();
        var values = new Dictionary<string, string>(record.Values, StringComparer.Ordinal)
        {
            [definition.Key] = normalized,
        };
        await store.SetAsync(
            Ref(),
            new ProductSettingsRecord { Values = values },
            ct).ConfigureAwait(false);
        if (string.Equals(definition.Key, ProductSettingKeys.TrustMode, StringComparison.Ordinal))
        {
            // Trust mode changes which modules are admitted, so it changes the command catalog
            // without touching a module directory. The snapshot marker turns that into a miss.
            ProductCatalogRevision.Bump(paths);
            if (paths is not null)
                StaticReadModelStore.WriteTrustMode(paths, normalized);
        }
        return Resolve(definition, values);
    }

    internal async Task<string?> ReadStoredTrustModeAsync(CancellationToken ct = default)
    {
        var values = await ReadAsync(ct).ConfigureAwait(false);
        return values.TryGetValue(ProductSettingKeys.TrustMode, out var value) ? value : null;
    }

    /// <summary>Reads and parses the host-owned official add-on placement policy. Composition
    /// reads this at startup or generation preparation; it is never consulted per invocation.</summary>
    internal async Task<ModulePlacementPolicy> ReadModulePlacementAsync(
        CancellationToken ct = default)
    {
        var setting = await GetAsync(ProductSettingKeys.ModulePlacement, ct).ConfigureAwait(false);
        return ModulePlacementPolicyText.Parse(setting.Value);
    }

    async Task<string> IContentUpdatePolicySettings.ReadAsync(
        string key, CancellationToken ct) =>
        (await GetAsync(key, ct).ConfigureAwait(false)).Value;

    async Task IContentUpdatePolicySettings.WriteAsync(
        string key, string value, CancellationToken ct) =>
        await SetAsync(key, value, ct).ConfigureAwait(false);

    private static ProductSettingDefinition Definition(string key)
    {
        var definition = Definitions.FirstOrDefault(
            candidate => string.Equals(candidate.Key, key, StringComparison.Ordinal));
        return definition ?? throw new ProductSettingException(
            "SETTINGS_UNKNOWN_KEY",
            $"'{key}' is not a product setting. Known keys: "
            + string.Join(", ", Definitions.Select(item => item.Key)));
    }

    private static void Validate(ProductSettingDefinition definition, string value)
    {
        if (definition.Allowed.Count > 0 && !definition.Allowed.Contains(value, StringComparer.Ordinal))
        {
            throw new ProductSettingException(
                "SETTINGS_INVALID_VALUE",
                $"'{value}' is not valid for {definition.Key}. Expected one of: "
                + string.Join(", ", definition.Allowed) + ".");
        }
        if (definition.IsHttpsUrl && value.Length > 0
            && (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ProductSettingException(
                "SETTINGS_INVALID_VALUE",
                $"{definition.Key} must be an https URL or empty.");
        }
    }

    private static LauncherSettingView Resolve(
        ProductSettingDefinition definition, IReadOnlyDictionary<string, string> stored)
    {
        var environment = definition.EnvironmentVariable.Length == 0
            ? null
            : Environment.GetEnvironmentVariable(definition.EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environment))
        {
            return new LauncherSettingView(
                definition.Key,
                environment.Trim(),
                "environment",
                definition.Default,
                definition.Description,
                definition.Allowed);
        }
        if (stored.TryGetValue(definition.Key, out var storedValue))
        {
            return new LauncherSettingView(
                definition.Key,
                storedValue,
                "store",
                definition.Default,
                definition.Description,
                definition.Allowed);
        }
        return new LauncherSettingView(
            definition.Key,
            definition.Default,
            "default",
            definition.Default,
            definition.Description,
            definition.Allowed);
    }

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken ct)
    {
        var record = await store.GetAsync<ProductSettingsRecord>(Ref(), ct).ConfigureAwait(false);
        return record is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(record.Values, StringComparer.Ordinal);
    }
}
